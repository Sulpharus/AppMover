using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using AppMover.Models;

namespace AppMover.Services;

/// <summary>
/// Discovers installed Win32 applications by scanning the standard Uninstall
/// registry keys (HKLM 64-bit, HKLM 32-bit WOW node, and HKCU).
/// Uses pure Windows Shell P/Invoke for icon loading — no NuGet packages required.
/// </summary>
public static class AppDiscoveryService
{
    private static readonly (RegistryHive Hive, string Path, RegistryView View)[] ScanTargets =
    [
        (RegistryHive.LocalMachine,
         @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
         RegistryView.Registry64),

        (RegistryHive.LocalMachine,
         @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
         RegistryView.Registry32),

        (RegistryHive.CurrentUser,
         @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
         RegistryView.Registry64),
    ];

    /// <summary>
    /// Returns all discovered apps, sorted by display name.
    /// Long-running — call from a background thread.
    /// </summary>
    public static List<InstalledApp> Discover()
    {
        var seen = new Dictionary<string, InstalledApp>(StringComparer.OrdinalIgnoreCase);

        foreach (var (hive, path, view) in ScanTargets)
        {
            using var baseKey = RegistryKey.OpenBaseKey(hive, view);
            using var uninstallKey = baseKey.OpenSubKey(path, writable: false);
            if (uninstallKey is null) continue;

            foreach (var subName in uninstallKey.GetSubKeyNames())
            {
                using var sub = uninstallKey.OpenSubKey(subName, writable: false);
                if (sub is null) continue;

                var app = TryParseEntry(sub, subName);
                if (app is null) continue;

                var key = app.InstallPath.TrimEnd('\\', '/').ToUpperInvariant();
                if (!seen.ContainsKey(key))
                    seen[key] = app;
            }
        }

        var list = seen.Values.ToList();
        list.Sort((a, b) => string.Compare(a.DisplayName, b.DisplayName, StringComparison.OrdinalIgnoreCase));
        return list;
    }

    private static InstalledApp? TryParseEntry(RegistryKey key, string subKeyName)
    {
        var name = key.GetValue("DisplayName") as string;
        if (string.IsNullOrWhiteSpace(name)) return null;

        var installPath = (key.GetValue("InstallLocation") as string ?? string.Empty).Trim().TrimEnd('\\');
        if (string.IsNullOrWhiteSpace(installPath)) return null;
        if (!Directory.Exists(installPath)) return null;

        var isSystemComponent = key.GetValue("SystemComponent") is int sc && sc == 1;
        if (isSystemComponent) return null;

        var publisher = key.GetValue("Publisher")      as string ?? string.Empty;
        var version   = key.GetValue("DisplayVersion") as string ?? string.Empty;
        var iconStr   = key.GetValue("DisplayIcon")    as string ?? string.Empty;

        long sizeBytes = 0;
        if (key.GetValue("EstimatedSize") is int estimatedKib && estimatedKib > 0)
            sizeBytes = (long)estimatedKib * 1024;

        var app = new InstalledApp
        {
            DisplayName  = name.Trim(),
            Publisher    = publisher.Trim(),
            InstallPath  = installPath,
            Version      = version.Trim(),
            UninstallKey = subKeyName,
            SizeBytes    = sizeBytes,
            // Icons are loaded on the UI thread via Dispatcher in the view model
            // after construction, so we store the raw icon string.
            IconString   = iconStr,
        };

        return app;
    }

    // ──────────────────────────────────────────────────────────────────────
    // Icon loading — must be called on the UI thread (WPF imaging requirement)
    // ──────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Loads the icon for an app on the calling thread.
    /// Prefers DisplayIcon, falls back to first .exe in InstallPath.
    /// Returns null if no icon can be found.
    /// </summary>
    public static ImageSource? LoadIcon(InstalledApp app)
    {
        // 1. Try DisplayIcon registry value
        if (!string.IsNullOrWhiteSpace(app.IconString))
        {
            var src = IconFromString(app.IconString);
            if (src is not null) return src;
        }

        // 2. First .exe in the install directory
        try
        {
            var exe = Directory
                .EnumerateFiles(app.InstallPath, "*.exe", SearchOption.TopDirectoryOnly)
                .FirstOrDefault();
            if (exe is not null)
            {
                var src = IconFromShell(exe);
                if (src is not null) return src;
            }
        }
        catch { /* access denied — skip */ }

        return null;
    }

    private static ImageSource? IconFromString(string iconStr)
    {
        // Strip optional ",index" suffix
        var comma = iconStr.LastIndexOf(',');
        var filePath = (comma >= 0 ? iconStr[..comma] : iconStr).Trim('"', ' ');

        if (!File.Exists(filePath)) return null;

        var ext = Path.GetExtension(filePath).ToLowerInvariant();

        if (ext == ".ico")
            return LoadBitmapFile(filePath);

        if (ext is ".png" or ".bmp" or ".jpg" or ".jpeg")
            return LoadBitmapFile(filePath);

        if (ext is ".exe" or ".dll")
            return IconFromShell(filePath);

        return null;
    }

    private static ImageSource? LoadBitmapFile(string filePath)
    {
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.UriSource       = new Uri(filePath, UriKind.Absolute);
            bmp.CacheOption     = BitmapCacheOption.OnLoad;
            bmp.DecodePixelWidth = 32;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch { return null; }
    }

    /// <summary>Uses Shell32 SHGetFileInfo to extract an associated icon from any file.</summary>
    private static ImageSource? IconFromShell(string filePath)
    {
        var shfi = new SHFILEINFO();
        var flags = SHGFI_ICON | SHGFI_SMALLICON | SHGFI_USEFILEATTRIBUTES;

        try
        {
            var result = SHGetFileInfo(filePath, FILE_ATTRIBUTE_NORMAL, ref shfi,
                (uint)Marshal.SizeOf(shfi), flags);
            if (result == IntPtr.Zero || shfi.hIcon == IntPtr.Zero) return null;

            var src = Imaging.CreateBitmapSourceFromHIcon(
                shfi.hIcon,
                Int32Rect.Empty,
                BitmapSizeOptions.FromEmptyOptions());
            src.Freeze();
            return src;
        }
        catch { return null; }
        finally
        {
            if (shfi.hIcon != IntPtr.Zero)
                DestroyIcon(shfi.hIcon);
        }
    }

    // ──────────────────────────────────────────────────────────────────────
    /// <summary>Calculates the actual on-disk size of a directory tree.</summary>
    public static long CalculateFolderSize(string path)
    {
        try
        {
            return new DirectoryInfo(path)
                .EnumerateFiles("*", SearchOption.AllDirectories)
                .Sum(f => { try { return f.Length; } catch { return 0L; } });
        }
        catch { return 0; }
    }

    // ── P/Invoke ──────────────────────────────────────────────────────────
    private const uint SHGFI_ICON             = 0x000000100;
    private const uint SHGFI_SMALLICON        = 0x000000001;
    private const uint SHGFI_USEFILEATTRIBUTES = 0x000000010;
    private const uint FILE_ATTRIBUTE_NORMAL  = 0x00000080;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct SHFILEINFO
    {
        public IntPtr hIcon;
        public int    iIcon;
        public uint   dwAttributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szDisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)]
        public string szTypeName;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Auto)]
    private static extern IntPtr SHGetFileInfo(string pszPath, uint dwFileAttributes,
        ref SHFILEINFO psfi, uint cbSizeFileInfo, uint uFlags);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr hIcon);
}
