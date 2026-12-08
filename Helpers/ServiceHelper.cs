using System.Diagnostics;
using Microsoft.Win32;

namespace AppMover.Helpers;

/// <summary>
/// Finds and stops Windows services whose executable lives inside a given folder.
/// Uses sc.exe and reg queries only — no ServiceController NuGet required.
/// </summary>
public static class ServiceHelper
{
    /// <summary>
    /// Stops every running service whose ImagePath is inside <paramref name="folder"/>.
    /// Returns the list of service names that were stopped.
    /// </summary>
    public static List<string> StopServicesInFolder(string folder)
    {
        var stopped = new List<string>();
        folder = folder.TrimEnd('\\', '/');

        try
        {
            using var servicesKey = Registry.LocalMachine.OpenSubKey(
                @"SYSTEM\CurrentControlSet\Services", writable: false);
            if (servicesKey is null) return stopped;

            foreach (var name in servicesKey.GetSubKeyNames())
            {
                try
                {
                    using var svcKey = servicesKey.OpenSubKey(name);
                    var raw = svcKey?.GetValue("ImagePath") as string ?? string.Empty;

                    var exePath = ResolveImagePath(raw);
                    if (string.IsNullOrEmpty(exePath)) continue;

                    // Skip kernel/driver paths (start with \ but no drive letter)
                    if (exePath.StartsWith(@"\", StringComparison.Ordinal) &&
                        (exePath.Length < 2 || exePath[1] != ':')) continue;

                    if (!exePath.StartsWith(folder, StringComparison.OrdinalIgnoreCase)) continue;

                    // Check service state via sc.exe query
                    if (!IsServiceRunning(name)) continue;

                    // Stop with sc.exe
                    RunAndWait("sc.exe", $"stop \"{name}\"", 20_000);

                    stopped.Add(name);
                }
                catch { /* service may be protected */ }
            }
        }
        catch { }

        return stopped;
    }

    // ── Helpers ───────────────────────────────────────────────────────────

    private static bool IsServiceRunning(string name)
    {
        try
        {
            var psi = new ProcessStartInfo("sc.exe", $"query \"{name}\"")
            {
                UseShellExecute        = false,
                CreateNoWindow         = true,
                RedirectStandardOutput = true,
            };
            using var p = Process.Start(psi)!;
            var output = p.StandardOutput.ReadToEnd();
            p.WaitForExit(5_000);
            return output.Contains("RUNNING", StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    private static void RunAndWait(string exe, string args, int timeoutMs)
    {
        try
        {
            var psi = new ProcessStartInfo(exe, args)
            {
                UseShellExecute        = false,
                CreateNoWindow         = true,
                RedirectStandardOutput = true,
                RedirectStandardError  = true,
            };
            using var p = Process.Start(psi)!;
            p.WaitForExit(timeoutMs);
        }
        catch { }
    }

    private static string ResolveImagePath(string raw)
    {
        raw = raw.Trim();
        if (raw.Length == 0) return string.Empty;

        string path;

        if (raw.StartsWith("\""))
        {
            // Quoted: "C:\path\svc.exe" -args
            var end = raw.IndexOf('"', 1);
            path = end > 0 ? raw[1..end] : raw.Trim('"');
        }
        else
        {
            // Unquoted: cut at first .exe boundary
            var idx = raw.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
            path = idx >= 0 ? raw[..(idx + 4)] : raw.Split(' ')[0];
        }

        return Environment.ExpandEnvironmentVariables(path);
    }
}
