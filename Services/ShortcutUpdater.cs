using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using AppMover.Models;

namespace AppMover.Services;

/// <summary>
/// Scans all standard Windows shortcut locations for .lnk files whose
/// target path or working directory references the old install path, then
/// rewrites them to point to the new location.
///
/// Uses IShellLinkW COM interop — no NuGet packages required.
/// Locations scanned:
///   • User desktop / All-users desktop
///   • User Start Menu / All-users Start Menu  (recursive)
///   • User Startup / All-users Startup
///   • Quick Launch
///   • Taskbar pinned items
///   • SendTo
/// </summary>
public sealed class ShortcutUpdater
{
    public event Action<string>? LogLine;

    // ── Standard locations ────────────────────────────────────────────────
    private static IEnumerable<string> ShortcutSearchRoots()
    {
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);

        yield return Environment.GetFolderPath(Environment.SpecialFolder.Desktop);
        yield return Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory);
        yield return Environment.GetFolderPath(Environment.SpecialFolder.StartMenu);
        yield return Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu);
        yield return Environment.GetFolderPath(Environment.SpecialFolder.Startup);
        yield return Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup);
        yield return Environment.GetFolderPath(Environment.SpecialFolder.SendTo);

        // Quick Launch + Taskbar pinned
        yield return Path.Combine(appData,
            @"Microsoft\Internet Explorer\Quick Launch");
        yield return Path.Combine(appData,
            @"Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar");
        yield return Path.Combine(appData,
            @"Microsoft\Internet Explorer\Quick Launch\User Pinned\ImplicitAppShortcuts");
    }

    // ── Public API ────────────────────────────────────────────────────────

    /// <summary>
    /// Finds and updates all .lnk files referencing <paramref name="oldPath"/>.
    /// Returns one <see cref="ShortcutChange"/> per updated shortcut.
    /// </summary>
    public List<ShortcutChange> Update(
        string oldPath, string newPath, CancellationToken ct)
    {
        oldPath = NormalisePath(oldPath);
        newPath = NormalisePath(newPath);

        Log($"Scanning shortcuts for references to: {oldPath}");

        var changes = new List<ShortcutChange>();

        foreach (var root in ShortcutSearchRoots())
        {
            ct.ThrowIfCancellationRequested();
            if (!Directory.Exists(root)) continue;

            foreach (var lnk in EnumerateLnkFiles(root, ct))
            {
                ct.ThrowIfCancellationRequested();
                var change = TryUpdateShortcut(lnk, oldPath, newPath);
                if (change is not null)
                {
                    changes.Add(change);
                    Log($"  Updated: {lnk}");
                    Log($"    Target: {change.OldTargetPath}");
                    Log($"         → {change.NewTargetPath}");
                    if (!string.IsNullOrEmpty(change.NewWorkingDir))
                    {
                        Log($"    WorkDir: {change.OldWorkingDir}");
                        Log($"          → {change.NewWorkingDir}");
                    }
                }
            }
        }

        Log($"Shortcut update complete — {changes.Count} shortcut(s) updated.");
        return changes;
    }

    // ── Core shortcut read/write ──────────────────────────────────────────
    private static ShortcutChange? TryUpdateShortcut(
        string lnkPath, string oldPath, string newPath)
    {
        try
        {
            var link = (IShellLinkW)new ShellLinkCoClass();
            var file = (IPersistFile)link;

            file.Load(lnkPath, STGM_READ);

            // Resolve the link without UI (returns fast; we handle missing targets)
            try { link.Resolve(IntPtr.Zero, SLR_NO_UI | SLR_NOSEARCH); }
            catch { /* target may not exist yet — that's OK */ }

            // Read current values
            var sbTarget  = new StringBuilder(MAX_PATH);
            var sbWorkDir = new StringBuilder(MAX_PATH);
            var sbIcon    = new StringBuilder(MAX_PATH);

            link.GetPath(sbTarget, MAX_PATH, IntPtr.Zero, SLGP_RAWPATH);
            link.GetWorkingDirectory(sbWorkDir, MAX_PATH);
            link.GetIconLocation(sbIcon, MAX_PATH, out var iconIndex);

            var oldTarget  = sbTarget.ToString();
            var oldWorkDir = sbWorkDir.ToString();
            var oldIcon    = sbIcon.ToString();

            // Patch each field
            var newTarget  = ReplacePath(oldTarget,  oldPath, newPath);
            var newWorkDir = ReplacePath(oldWorkDir, oldPath, newPath);
            var newIcon    = ReplacePath(oldIcon,    oldPath, newPath);

            bool anyChange = newTarget  != oldTarget
                          || newWorkDir != oldWorkDir
                          || newIcon    != oldIcon;

            if (!anyChange) return null;

            // Write updated fields
            if (newTarget  != oldTarget)  link.SetPath(newTarget);
            if (newWorkDir != oldWorkDir) link.SetWorkingDirectory(newWorkDir);
            if (newIcon    != oldIcon)    link.SetIconLocation(newIcon, iconIndex);

            // Save (overwrite the original .lnk)
            file.Save(lnkPath, fRemember: true);

            return new ShortcutChange
            {
                LnkPath       = lnkPath,
                OldTargetPath = oldTarget,
                NewTargetPath = newTarget,
                OldWorkingDir = oldWorkDir,
                NewWorkingDir = newWorkDir != oldWorkDir ? newWorkDir : string.Empty,
                OldIconPath   = oldIcon,
                NewIconPath   = newIcon    != oldIcon    ? newIcon    : string.Empty,
            };
        }
        catch
        {
            // Skip unreadable / locked .lnk files silently
            return null;
        }
    }

    // ── Helpers ───────────────────────────────────────────────────────────
    private static IEnumerable<string> EnumerateLnkFiles(
        string root, CancellationToken ct)
    {
        IEnumerable<string> files;
        try
        {
            files = Directory.EnumerateFiles(root, "*.lnk",
                        SearchOption.AllDirectories);
        }
        catch { yield break; }

        foreach (var f in files)
        {
            ct.ThrowIfCancellationRequested();
            yield return f;
        }
    }

    /// <summary>
    /// Case-insensitive path replacement that only matches at path boundaries.
    /// </summary>
    private static string ReplacePath(string input, string oldPath, string newPath)
    {
        if (string.IsNullOrEmpty(input)) return input;

        // Try with and without trailing backslash
        foreach (var variant in new[] { oldPath + "\\", oldPath })
        {
            var idx = input.IndexOf(variant, StringComparison.OrdinalIgnoreCase);
            if (idx < 0) continue;

            // Boundary check: character before the match (if any) must be a quote or start
            if (idx > 0)
            {
                var before = input[idx - 1];
                if (before != '"' && before != '\'' && before != ' ') continue;
            }

            var replacement = variant.EndsWith('\\')
                ? newPath + "\\"
                : newPath;

            return input[..idx] + replacement + input[(idx + variant.Length)..];
        }

        return input;
    }

    private static string NormalisePath(string path)
        => path.TrimEnd('\\', '/').Replace('/', '\\');

    private void Log(string line) => LogLine?.Invoke(line);

    // ── COM constants ─────────────────────────────────────────────────────
    private const int    MAX_PATH    = 260;
    private const uint   STGM_READ   = 0;
    private const uint   SLR_NO_UI   = 0x0001;
    private const uint   SLR_NOSEARCH = 0x0010;
    private const uint   SLGP_RAWPATH = 0x0004;

    // ── COM interfaces ────────────────────────────────────────────────────

    [ComImport]
    [Guid("00021401-0000-0000-C000-000000000046")]
    private class ShellLinkCoClass { }

    [ComImport]
    [Guid("000214F9-0000-0000-C000-000000000046")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellLinkW
    {
        void GetPath(
            [Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile,
            int cch, IntPtr pfd, uint fFlags);
        void GetIDList(out IntPtr ppidl);
        void SetIDList(IntPtr pidl);
        void GetDescription(
            [Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, int cch);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        void GetWorkingDirectory(
            [Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszDir, int cch);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
        void GetArguments(
            [Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszArgs, int cch);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
        void GetHotkey(out short pwHotkey);
        void SetHotkey(short wHotkey);
        void GetShowCmd(out int piShowCmd);
        void SetShowCmd(int iShowCmd);
        void GetIconLocation(
            [Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszIconPath,
            int cch, out int piIcon);
        void SetIconLocation(
            [MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
        void SetRelativePath(
            [MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, uint dwReserved);
        void Resolve(IntPtr hwnd, uint fFlags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
    }

    [ComImport]
    [Guid("0000010b-0000-0000-C000-000000000046")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPersistFile
    {
        void GetClassID(out Guid pClassID);
        [PreserveSig] int IsDirty();
        void Load([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, uint dwMode);
        void Save([MarshalAs(UnmanagedType.LPWStr)] string? pszFileName,
                  [MarshalAs(UnmanagedType.Bool)] bool fRemember);
        void SaveCompleted([MarshalAs(UnmanagedType.LPWStr)] string pszFileName);
        void GetCurFile([MarshalAs(UnmanagedType.LPWStr)] out string ppszFileName);
    }
}
