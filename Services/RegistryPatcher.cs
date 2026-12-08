using System.IO;
using Microsoft.Win32;
using AppMover.Models;

namespace AppMover.Services;

/// <summary>
/// Scans the registry for all values that reference <c>oldPath</c> and
/// rewrites them to reference <c>newPath</c>.
///
/// Safety rules:
///  - Only touches REG_SZ, REG_EXPAND_SZ, REG_MULTI_SZ values.
///  - Never modifies protected hive roots (SECURITY, SAM, HARDWARE).
///  - Skips Windows-internal keys that should never be patched.
///  - Every change is recorded in the returned list for undo.
/// </summary>
public sealed class RegistryPatcher
{
    public event Action<string>? LogLine;

    // ── Hive roots to scan ────────────────────────────────────────────────
    // Each tuple: (hive, sub-key path, registry view)
    private static readonly (RegistryHive Hive, string SubKey, RegistryView View)[] ScanRoots =
    [
        // Uninstall entries — highest priority, always contains the install path
        (RegistryHive.LocalMachine,
         @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
         RegistryView.Registry64),

        (RegistryHive.LocalMachine,
         @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
         RegistryView.Registry32),

        (RegistryHive.CurrentUser,
         @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
         RegistryView.Registry64),

        // App Paths (used by ShellExecute / "Open With")
        (RegistryHive.LocalMachine,
         @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths",
         RegistryView.Registry64),

        (RegistryHive.LocalMachine,
         @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths",
         RegistryView.Registry32),

        // Startup entries
        (RegistryHive.LocalMachine,
         @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run",
         RegistryView.Registry64),

        (RegistryHive.CurrentUser,
         @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run",
         RegistryView.Registry64),

        (RegistryHive.LocalMachine,
         @"SOFTWARE\Microsoft\Windows\CurrentVersion\RunOnce",
         RegistryView.Registry64),

        // Services image paths
        (RegistryHive.LocalMachine,
         @"SYSTEM\CurrentControlSet\Services",
         RegistryView.Registry64),

        // Broad software scan — 64-bit
        (RegistryHive.LocalMachine,
         @"SOFTWARE",
         RegistryView.Registry64),

        // Broad software scan — 32-bit WOW node
        (RegistryHive.LocalMachine,
         @"SOFTWARE",
         RegistryView.Registry32),

        // Per-user software
        (RegistryHive.CurrentUser,
         @"SOFTWARE",
         RegistryView.Registry64),
    ];

    // ── Sub-keys under SOFTWARE that we never touch ───────────────────────
    private static readonly HashSet<string> SkippedSubKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        // Windows internals — patching these would destabilise the OS
        @"Microsoft\Windows NT",
        @"Microsoft\Windows\CurrentVersion\Component Based Servicing",
        @"Microsoft\Windows\CurrentVersion\SideBySide",
        @"Microsoft\Windows\CurrentVersion\Installer",
        @"Microsoft\Windows\CurrentVersion\Setup",
        @"Microsoft\Windows\CurrentVersion\Group Policy",
        @"Microsoft\Windows\CurrentVersion\Policies",
        @"Microsoft\Windows NT\CurrentVersion\Image File Execution Options",
        @"Microsoft\Windows NT\CurrentVersion\Winlogon",
        @"Microsoft\Windows NT\CurrentVersion\Windows",
        @"Classes",          // COM registrations — left for a dedicated COM step
        @"Wow6432Node",      // handled by Registry32 view scan above
    };

    // Maximum recursion depth for the broad SOFTWARE scan
    // (avoid going too deep into noisy sub-trees)
    private const int MaxDepth = 6;

    // ── Public API ────────────────────────────────────────────────────────

    /// <summary>
    /// Rewrites all registry values that reference <paramref name="oldPath"/>
    /// to reference <paramref name="newPath"/> instead.
    /// Returns the list of changes made (empty if nothing found).
    /// </summary>
    public List<RegistryChange> Patch(
        string oldPath, string newPath, CancellationToken ct)
    {
        // Normalise paths: no trailing slash, consistent separators
        oldPath = NormalisePath(oldPath);
        newPath = NormalisePath(newPath);

        Log($"Registry scan: looking for  \"{oldPath}\"");
        Log($"               replacing with \"{newPath}\"");
        Log("");

        var changes = new List<RegistryChange>();
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var (hive, subKey, view) in ScanRoots)
        {
            ct.ThrowIfCancellationRequested();
            ScanKey(hive, subKey, view, oldPath, newPath,
                    changes, visited, depth: 0, ct);
        }

        Log($"Registry patch complete — {changes.Count} value(s) updated.");
        return changes;
    }

    // ── Recursive scan ────────────────────────────────────────────────────
    private void ScanKey(
        RegistryHive hive, string subKeyPath, RegistryView view,
        string oldPath, string newPath,
        List<RegistryChange> changes, HashSet<string> visited,
        int depth, CancellationToken ct)
    {
        if (depth > MaxDepth) return;
        ct.ThrowIfCancellationRequested();

        // Deduplicate across the HKLM 64/32 scans
        var dedupKey = $"{hive}\\{subKeyPath}\\{view}";
        if (!visited.Add(dedupKey)) return;

        // Skip protected sub-trees
        if (depth == 0 && IsSkippedRoot(subKeyPath)) return;

        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(hive, view);
            using var key     = baseKey.OpenSubKey(subKeyPath, writable: true);
            if (key is null) return;

            // Patch values in this key
            PatchValues(key, hive, subKeyPath, oldPath, newPath, changes);

            // Recurse into child keys (respecting skip list at depth == 0)
            foreach (var childName in key.GetSubKeyNames())
            {
                ct.ThrowIfCancellationRequested();

                var childPath = $@"{subKeyPath}\{childName}";

                // At depth 0 (directly under SOFTWARE), check the skip list
                if (depth == 0 && IsSkippedSubKey(childName)) continue;

                ScanKey(hive, childPath, view,
                        oldPath, newPath,
                        changes, visited, depth + 1, ct);
            }
        }
        catch (System.Security.SecurityException) { /* access denied — skip */ }
        catch (UnauthorizedAccessException)       { /* access denied — skip */ }
        catch (Exception ex)
        {
            Log($"  Warning: could not access {hive}\\{subKeyPath}: {ex.Message}");
        }
    }

    // ── Value patching ────────────────────────────────────────────────────
    private void PatchValues(
        RegistryKey key, RegistryHive hive, string subKeyPath,
        string oldPath, string newPath,
        List<RegistryChange> changes)
    {
        foreach (var valueName in key.GetValueNames())
        {
            try
            {
                var kind = key.GetValueKind(valueName);

                switch (kind)
                {
                    case RegistryValueKind.String:
                    case RegistryValueKind.ExpandString:
                        PatchStringValue(key, hive, subKeyPath, valueName,
                                         kind, oldPath, newPath, changes);
                        break;

                    case RegistryValueKind.MultiString:
                        PatchMultiStringValue(key, hive, subKeyPath, valueName,
                                              oldPath, newPath, changes);
                        break;

                    // Binary / DWord / QWord — never contain file paths
                    default:
                        break;
                }
            }
            catch (Exception ex)
            {
                Log($"  Warning: could not read value '{valueName}' in {subKeyPath}: {ex.Message}");
            }
        }
    }

    private void PatchStringValue(
        RegistryKey key, RegistryHive hive, string subKeyPath,
        string valueName, RegistryValueKind kind,
        string oldPath, string newPath,
        List<RegistryChange> changes)
    {
        var raw = key.GetValue(valueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        if (raw is not string original) return;

        var patched = ReplacePathInString(original, oldPath, newPath);
        if (patched == original) return;  // no change

        // Write back
        key.SetValue(valueName, patched, kind);

        var change = new RegistryChange
        {
            KeyPath   = $@"{HiveName(hive)}\{subKeyPath}",
            ValueName = valueName,
            ValueKind = kind,
            OldData   = original,
            NewData   = patched,
        };
        changes.Add(change);
        Log($"  Patched: {change.KeyPath}  [{valueName}]");
        Log($"    {original}");
        Log($"    → {patched}");
    }

    private void PatchMultiStringValue(
        RegistryKey key, RegistryHive hive, string subKeyPath,
        string valueName,
        string oldPath, string newPath,
        List<RegistryChange> changes)
    {
        if (key.GetValue(valueName) is not string[] original) return;

        var patched = original.Select(s => ReplacePathInString(s, oldPath, newPath)).ToArray();
        if (patched.SequenceEqual(original)) return;

        key.SetValue(valueName, patched, RegistryValueKind.MultiString);

        var change = new RegistryChange
        {
            KeyPath   = $@"{HiveName(hive)}\{subKeyPath}",
            ValueName = valueName,
            ValueKind = RegistryValueKind.MultiString,
            OldData   = original,
            NewData   = patched,
        };
        changes.Add(change);
        Log($"  Patched (multi): {change.KeyPath}  [{valueName}]");
    }

    // ── String replacement ────────────────────────────────────────────────

    /// <summary>
    /// Case-insensitive replacement of <paramref name="oldPath"/> within
    /// <paramref name="input"/>. Also handles the path with a trailing slash.
    /// </summary>
    private static string ReplacePathInString(string input, string oldPath, string newPath)
    {
        if (string.IsNullOrEmpty(input)) return input;

        var result = input;

        // Try the normalised path and normalised + backslash variant
        foreach (var variant in PathVariants(oldPath))
        {
            var idx = result.IndexOf(variant, StringComparison.OrdinalIgnoreCase);
            while (idx >= 0)
            {
                // Check the character after the match — must be end-of-string,
                // a path separator, a quote, or a space (to avoid partial-name matches)
                var afterIdx = idx + variant.Length;
                var charAfter = afterIdx < result.Length ? result[afterIdx] : '\0';
                if (charAfter == '\0' || charAfter == '\\' || charAfter == '/'
                    || charAfter == '"' || charAfter == ' ' || charAfter == ';')
                {
                    // Replace preserving the rest of the string
                    var replacement = variant.EndsWith('\\') ? newPath + "\\" : newPath;
                    result = result[..idx] + replacement + result[afterIdx..];
                    // Advance past the replacement
                    idx = result.IndexOf(variant, idx + replacement.Length,
                                          StringComparison.OrdinalIgnoreCase);
                }
                else
                {
                    idx = result.IndexOf(variant, afterIdx, StringComparison.OrdinalIgnoreCase);
                }
            }
        }

        return result;
    }

    private static IEnumerable<string> PathVariants(string path)
    {
        yield return path;
        yield return path + "\\";
        // Forward-slash variant (some installers use it)
        var fwd = path.Replace('\\', '/');
        yield return fwd;
        yield return fwd + "/";
    }

    // ── Helpers ───────────────────────────────────────────────────────────
    private static bool IsSkippedRoot(string subKeyPath)
    {
        var upper = subKeyPath.ToUpperInvariant();
        return upper.StartsWith(@"SYSTEM\HARDWARE") ||
               upper.StartsWith(@"SYSTEM\SECURITY") ||
               upper.StartsWith(@"SYSTEM\SAM");
    }

    private static bool IsSkippedSubKey(string childName)
    {
        // Check if childName or SOFTWARE\childName is in the skip set
        foreach (var skip in SkippedSubKeys)
        {
            var top = skip.Split('\\')[0];
            if (childName.Equals(top, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static string NormalisePath(string path)
        => path.TrimEnd('\\', '/').Replace('/', '\\');

    private static string HiveName(RegistryHive hive) => hive switch
    {
        RegistryHive.LocalMachine => "HKEY_LOCAL_MACHINE",
        RegistryHive.CurrentUser  => "HKEY_CURRENT_USER",
        RegistryHive.ClassesRoot  => "HKEY_CLASSES_ROOT",
        RegistryHive.Users        => "HKEY_USERS",
        _                         => hive.ToString(),
    };

    private void Log(string line) => LogLine?.Invoke(line);
}
