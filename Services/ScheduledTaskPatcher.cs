using System.Diagnostics;
using System.IO;
using System.Xml.Linq;

namespace AppMover.Services;

/// <summary>
/// Patches Windows Scheduled Tasks whose actions reference the old install path.
/// Uses schtasks.exe /Query /XML to read and /Create /XML to rewrite tasks.
/// </summary>
public sealed class ScheduledTaskPatcher
{
    public event Action<string>? LogLine;

    public int Patch(string oldPath, string newPath, CancellationToken ct)
    {
        oldPath = oldPath.TrimEnd('\\', '/');
        newPath = newPath.TrimEnd('\\', '/');

        int changes = 0;

        // Get all task names
        var taskNames = GetAllTaskNames();
        if (taskNames.Count == 0) return 0;

        foreach (var taskName in taskNames)
        {
            ct.ThrowIfCancellationRequested();

            var xml = ExportTaskXml(taskName);
            if (string.IsNullOrEmpty(xml)) continue;
            if (!xml.Contains(oldPath, StringComparison.OrdinalIgnoreCase)) continue;

            var updatedXml = PatchTaskXml(xml, oldPath, newPath);
            if (updatedXml == xml) continue;

            if (ReimportTask(taskName, updatedXml))
            {
                changes++;
                Log($"Patched task: {taskName}");
            }
            else
            {
                Log($"Warning: failed to update task: {taskName}");
            }
        }

        return changes;
    }

    private List<string> GetAllTaskNames()
    {
        var names = new List<string>();
        try
        {
            var psi = new ProcessStartInfo("schtasks.exe", "/Query /FO CSV /NH")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                StandardOutputEncoding = System.Text.Encoding.UTF8,
            };
            using var p = Process.Start(psi)!;
            var output = p.StandardOutput.ReadToEnd();
            p.WaitForExit(30_000);

            foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                var trimmed = line.Trim();
                if (trimmed.Length == 0) continue;

                // CSV format: "TaskName","Next Run Time","Status"
                var firstQuote = trimmed.IndexOf('"');
                if (firstQuote < 0) continue;
                var secondQuote = trimmed.IndexOf('"', firstQuote + 1);
                if (secondQuote < 0) continue;

                var name = trimmed[(firstQuote + 1)..secondQuote];
                if (!string.IsNullOrWhiteSpace(name) && name != "TaskName")
                    names.Add(name);
            }
        }
        catch (Exception ex)
        {
            Log($"Warning: could not list scheduled tasks: {ex.Message}");
        }

        return names;
    }

    private static string? ExportTaskXml(string taskName)
    {
        try
        {
            var psi = new ProcessStartInfo("schtasks.exe", $"/Query /TN \"{taskName}\" /XML ONE")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = System.Text.Encoding.Unicode,
            };
            using var p = Process.Start(psi)!;
            var output = p.StandardOutput.ReadToEnd();
            p.WaitForExit(10_000);

            if (p.ExitCode != 0) return null;

            // schtasks may include a header line before the XML
            var xmlStart = output.IndexOf("<?xml", StringComparison.OrdinalIgnoreCase);
            if (xmlStart < 0)
                xmlStart = output.IndexOf("<Task", StringComparison.OrdinalIgnoreCase);
            if (xmlStart < 0) return null;

            return output[xmlStart..];
        }
        catch { return null; }
    }

    private static string PatchTaskXml(string xml, string oldPath, string newPath)
    {
        try
        {
            var doc = XDocument.Parse(xml);
            bool changed = false;

            // Patch all elements that may contain paths:
            // <Command>, <Arguments>, <WorkingDirectory>
            foreach (var el in doc.Descendants())
            {
                var name = el.Name.LocalName;
                if (name is "Command" or "Arguments" or "WorkingDirectory")
                {
                    if (el.Value.Contains(oldPath, StringComparison.OrdinalIgnoreCase))
                    {
                        el.Value = ReplacePath(el.Value, oldPath, newPath);
                        changed = true;
                    }
                }
            }

            return changed ? doc.ToString() : xml;
        }
        catch
        {
            // Fallback: plain string replacement
            return ReplacePath(xml, oldPath, newPath);
        }
    }

    private bool ReimportTask(string taskName, string xml)
    {
        try
        {
            // Write XML to a temp file
            var tempFile = Path.Combine(Path.GetTempPath(), $"appmover_task_{Guid.NewGuid():N}.xml");
            File.WriteAllText(tempFile, xml, System.Text.Encoding.Unicode);

            try
            {
                var psi = new ProcessStartInfo("schtasks.exe",
                    $"/Create /TN \"{taskName}\" /XML \"{tempFile}\" /F")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                };
                using var p = Process.Start(psi)!;
                p.WaitForExit(15_000);
                return p.ExitCode == 0;
            }
            finally
            {
                try { File.Delete(tempFile); } catch { }
            }
        }
        catch { return false; }
    }

    private static string ReplacePath(string value, string oldPath, string newPath)
    {
        int idx = 0;
        var result = value;

        while (true)
        {
            idx = result.IndexOf(oldPath, idx, StringComparison.OrdinalIgnoreCase);
            if (idx < 0) break;

            result = result[..idx] + newPath + result[(idx + oldPath.Length)..];
            idx += newPath.Length;
        }

        return result;
    }

    private void Log(string msg) => LogLine?.Invoke(msg);
}
