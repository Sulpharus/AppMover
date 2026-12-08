using Microsoft.Win32;

namespace AppMover.Services;

/// <summary>
/// Patches COM/CLSID registrations that reference the old install path.
/// Scans HKCR\CLSID, HKCR\TypeLib, HKLM\SOFTWARE\Classes\CLSID, and the
/// WOW6432Node equivalents.
/// </summary>
public sealed class ComRegistrationPatcher
{
    private const int MaxDepth = 8;

    public event Action<string>? LogLine;

    public int Patch(string oldPath, string newPath, CancellationToken ct)
    {
        oldPath = oldPath.TrimEnd('\\', '/');
        newPath = newPath.TrimEnd('\\', '/');

        int changes = 0;

        var roots = new (RegistryKey root, string subKey)[]
        {
            (Registry.ClassesRoot,  @"CLSID"),
            (Registry.ClassesRoot,  @"TypeLib"),
            (Registry.ClassesRoot,  @"AppID"),
            (Registry.LocalMachine, @"SOFTWARE\Classes\CLSID"),
            (Registry.LocalMachine, @"SOFTWARE\Classes\TypeLib"),
            (Registry.LocalMachine, @"SOFTWARE\Classes\AppID"),
            (Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Classes\CLSID"),
            (Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Classes\TypeLib"),
            (Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Classes\AppID"),
            (Registry.CurrentUser,  @"SOFTWARE\Classes\CLSID"),
            (Registry.CurrentUser,  @"SOFTWARE\Classes\TypeLib"),
        };

        foreach (var (root, subKey) in roots)
        {
            ct.ThrowIfCancellationRequested();
            changes += ScanKey(root, subKey, oldPath, newPath, 0, ct);
        }

        return changes;
    }

    private int ScanKey(
        RegistryKey root, string path,
        string oldPath, string newPath,
        int depth, CancellationToken ct)
    {
        if (depth > MaxDepth) return 0;
        int changes = 0;

        try
        {
            using var key = root.OpenSubKey(path, writable: true);
            if (key is null) return 0;

            // Patch values in this key
            foreach (var valueName in key.GetValueNames())
            {
                ct.ThrowIfCancellationRequested();
                if (TryPatchValue(key, valueName, oldPath, newPath, path))
                    changes++;
            }

            // Recurse into subkeys
            foreach (var subName in key.GetSubKeyNames())
            {
                ct.ThrowIfCancellationRequested();
                changes += ScanKey(root, $@"{path}\{subName}", oldPath, newPath, depth + 1, ct);
            }
        }
        catch (OperationCanceledException) { throw; }
        catch { }

        return changes;
    }

    private bool TryPatchValue(
        RegistryKey key, string valueName,
        string oldPath, string newPath, string keyPath)
    {
        try
        {
            var kind = key.GetValueKind(valueName);

            switch (kind)
            {
                case RegistryValueKind.String:
                case RegistryValueKind.ExpandString:
                {
                    var raw = key.GetValue(valueName, "", RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
                    if (string.IsNullOrEmpty(raw)) return false;
                    if (!raw.Contains(oldPath, StringComparison.OrdinalIgnoreCase)) return false;

                    var updated = ReplacePathInString(raw, oldPath, newPath);
                    if (updated == raw) return false;

                    key.SetValue(valueName, updated, kind);
                    Log($"Patched: {keyPath}\\{(valueName == "" ? "(Default)" : valueName)}");
                    return true;
                }
                case RegistryValueKind.MultiString:
                {
                    var arr = key.GetValue(valueName) as string[];
                    if (arr is null || arr.Length == 0) return false;

                    bool any = false;
                    for (int i = 0; i < arr.Length; i++)
                    {
                        if (arr[i].Contains(oldPath, StringComparison.OrdinalIgnoreCase))
                        {
                            arr[i] = ReplacePathInString(arr[i], oldPath, newPath);
                            any = true;
                        }
                    }
                    if (!any) return false;

                    key.SetValue(valueName, arr, RegistryValueKind.MultiString);
                    Log($"Patched: {keyPath}\\{(valueName == "" ? "(Default)" : valueName)}");
                    return true;
                }
                default:
                    return false;
            }
        }
        catch { return false; }
    }

    private static string ReplacePathInString(string value, string oldPath, string newPath)
    {
        // Case-insensitive replacement with path-boundary awareness
        var result = value;
        int idx = 0;

        while (true)
        {
            idx = result.IndexOf(oldPath, idx, StringComparison.OrdinalIgnoreCase);
            if (idx < 0) break;

            // Check boundary: next char after match should be \, /, ", space, end, or nothing
            int afterIdx = idx + oldPath.Length;
            if (afterIdx < result.Length)
            {
                char after = result[afterIdx];
                if (after != '\\' && after != '/' && after != '"' &&
                    after != ' ' && after != ';' && after != '\0')
                {
                    idx = afterIdx;
                    continue;
                }
            }

            result = result[..idx] + newPath + result[afterIdx..];
            idx += newPath.Length;
        }

        return result;
    }

    private void Log(string msg) => LogLine?.Invoke(msg);
}
