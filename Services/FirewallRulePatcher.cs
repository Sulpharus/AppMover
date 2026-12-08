using System.Diagnostics;

namespace AppMover.Services;

/// <summary>
/// Patches Windows Firewall rules whose program path references the old install path.
/// Uses netsh advfirewall to query and update rules.
/// </summary>
public sealed class FirewallRulePatcher
{
    public event Action<string>? LogLine;

    public int Patch(string oldPath, string newPath, CancellationToken ct)
    {
        oldPath = oldPath.TrimEnd('\\', '/');
        newPath = newPath.TrimEnd('\\', '/');

        int changes = 0;

        var rules = GetRulesReferencingPath(oldPath);
        if (rules.Count == 0) return 0;

        foreach (var (ruleName, programPath) in rules)
        {
            ct.ThrowIfCancellationRequested();

            var updatedProgram = ReplacePath(programPath, oldPath, newPath);
            if (updatedProgram == programPath) continue;

            if (UpdateRuleProgram(ruleName, updatedProgram))
            {
                changes++;
                Log($"Patched rule: {ruleName}");
            }
            else
            {
                Log($"Warning: failed to update rule: {ruleName}");
            }
        }

        return changes;
    }

    private List<(string ruleName, string program)> GetRulesReferencingPath(string oldPath)
    {
        var results = new List<(string, string)>();

        try
        {
            // Query all firewall rules with their program paths
            var output = RunNetsh("advfirewall firewall show rule name=all verbose");
            if (string.IsNullOrEmpty(output)) return results;

            string? currentRuleName = null;
            string? currentProgram = null;

            foreach (var line in output.Split('\n'))
            {
                var trimmed = line.Trim();

                if (trimmed.StartsWith("Rule Name:", StringComparison.OrdinalIgnoreCase))
                {
                    // Save previous rule if it matched
                    if (currentRuleName is not null && currentProgram is not null &&
                        currentProgram.Contains(oldPath, StringComparison.OrdinalIgnoreCase))
                    {
                        results.Add((currentRuleName, currentProgram));
                    }

                    currentRuleName = trimmed["Rule Name:".Length..].Trim();
                    currentProgram = null;
                }
                else if (trimmed.StartsWith("Program:", StringComparison.OrdinalIgnoreCase))
                {
                    currentProgram = trimmed["Program:".Length..].Trim();
                }
                // Handle German locale ("Regelname:" and "Programm:")
                else if (trimmed.StartsWith("Regelname:", StringComparison.OrdinalIgnoreCase))
                {
                    if (currentRuleName is not null && currentProgram is not null &&
                        currentProgram.Contains(oldPath, StringComparison.OrdinalIgnoreCase))
                    {
                        results.Add((currentRuleName, currentProgram));
                    }

                    currentRuleName = trimmed["Regelname:".Length..].Trim();
                    currentProgram = null;
                }
                else if (trimmed.StartsWith("Programm:", StringComparison.OrdinalIgnoreCase))
                {
                    currentProgram = trimmed["Programm:".Length..].Trim();
                }
            }

            // Don't forget the last rule
            if (currentRuleName is not null && currentProgram is not null &&
                currentProgram.Contains(oldPath, StringComparison.OrdinalIgnoreCase))
            {
                results.Add((currentRuleName, currentProgram));
            }
        }
        catch (Exception ex)
        {
            Log($"Warning: could not query firewall rules: {ex.Message}");
        }

        return results;
    }

    private bool UpdateRuleProgram(string ruleName, string newProgram)
    {
        try
        {
            var output = RunNetsh($"advfirewall firewall set rule name=\"{ruleName}\" new program=\"{newProgram}\"");
            return output is not null && !output.Contains("No rules match", StringComparison.OrdinalIgnoreCase)
                                      && !output.Contains("Keine Regeln", StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    private static string? RunNetsh(string args)
    {
        try
        {
            var psi = new ProcessStartInfo("netsh", args)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            using var p = Process.Start(psi)!;
            var output = p.StandardOutput.ReadToEnd();
            p.WaitForExit(30_000);
            return output;
        }
        catch { return null; }
    }

    private static string ReplacePath(string value, string oldPath, string newPath)
    {
        int idx = value.IndexOf(oldPath, StringComparison.OrdinalIgnoreCase);
        if (idx < 0) return value;
        return value[..idx] + newPath + value[(idx + oldPath.Length)..];
    }

    private void Log(string msg) => LogLine?.Invoke(msg);
}
