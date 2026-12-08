using System.Diagnostics;
using Microsoft.Win32;

namespace AppMover.Services;

/// <summary>
/// Patches system and user environment variables (mainly PATH) that reference
/// the old install path so they point to the new location after a move.
/// </summary>
public sealed class EnvironmentVariablePatcher
{
    public event Action<string>? LogLine;

    public int Patch(string oldPath, string newPath, CancellationToken ct)
    {
        oldPath = oldPath.TrimEnd('\\', '/');
        newPath = newPath.TrimEnd('\\', '/');

        int changes = 0;

        // System environment variables
        changes += PatchEnvironmentKey(
            Registry.LocalMachine,
            @"SYSTEM\CurrentControlSet\Control\Session Manager\Environment",
            oldPath, newPath, ct);

        // Current user environment variables
        changes += PatchEnvironmentKey(
            Registry.CurrentUser,
            @"Environment",
            oldPath, newPath, ct);

        // Broadcast WM_SETTINGCHANGE so running processes pick up the change
        if (changes > 0)
            BroadcastEnvironmentChange();

        return changes;
    }

    private int PatchEnvironmentKey(
        RegistryKey root, string subKeyPath,
        string oldPath, string newPath, CancellationToken ct)
    {
        int changes = 0;

        try
        {
            using var key = root.OpenSubKey(subKeyPath, writable: true);
            if (key is null) return 0;

            foreach (var valueName in key.GetValueNames())
            {
                ct.ThrowIfCancellationRequested();

                var kind = key.GetValueKind(valueName);
                if (kind is not (RegistryValueKind.String or RegistryValueKind.ExpandString))
                    continue;

                var raw = key.GetValue(valueName, "", RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
                if (string.IsNullOrEmpty(raw)) continue;
                if (!raw.Contains(oldPath, StringComparison.OrdinalIgnoreCase)) continue;

                var updated = ReplacePath(raw, oldPath, newPath);
                if (updated == raw) continue;

                key.SetValue(valueName, updated, kind);
                changes++;

                var rootName = root == Registry.LocalMachine ? "HKLM" : "HKCU";
                Log($"[{rootName}] {valueName}: patched");
            }
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            Log($"Warning: could not patch {subKeyPath}: {ex.Message}");
        }

        return changes;
    }

    private static string ReplacePath(string value, string oldPath, string newPath)
    {
        // PATH-style variables are semicolon-separated
        if (value.Contains(';'))
        {
            var parts = value.Split(';');
            for (int i = 0; i < parts.Length; i++)
            {
                var part = parts[i].Trim();
                if (part.StartsWith(oldPath, StringComparison.OrdinalIgnoreCase))
                    parts[i] = newPath + part[oldPath.Length..];
            }
            return string.Join(';', parts);
        }

        // Single value — replace if it starts with the old path
        if (value.StartsWith(oldPath, StringComparison.OrdinalIgnoreCase))
            return newPath + value[oldPath.Length..];

        return value;
    }

    private static void BroadcastEnvironmentChange()
    {
        try
        {
            var psi = new ProcessStartInfo("cmd.exe", "/c setx __APPMOVER_ENVREFRESH__ \"\" >nul 2>&1 & reg delete HKCU\\Environment /v __APPMOVER_ENVREFRESH__ /f >nul 2>&1")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            using var p = Process.Start(psi);
            p?.WaitForExit(5000);
        }
        catch { }

        // SendMessageTimeout WM_SETTINGCHANGE via PowerShell one-liner
        try
        {
            var psi = new ProcessStartInfo("powershell.exe",
                "-NoProfile -Command \"Add-Type -Namespace Win32 -Name NativeMethods -MemberDefinition '[DllImport(\\\"user32.dll\\\", SetLastError = true, CharSet = CharSet.Auto)] public static extern IntPtr SendMessageTimeout(IntPtr hWnd, uint Msg, UIntPtr wParam, string lParam, uint fuFlags, uint uTimeout, out UIntPtr lpdwResult);'; [Win32.NativeMethods]::SendMessageTimeout([IntPtr]0xffff, 0x1a, [UIntPtr]::Zero, 'Environment', 2, 5000, [ref][UIntPtr]::Zero)\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            using var p = Process.Start(psi);
            p?.WaitForExit(10_000);
        }
        catch { }
    }

    private void Log(string msg) => LogLine?.Invoke(msg);
}
