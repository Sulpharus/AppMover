using System.Diagnostics;
using System.IO;
using AppMover.Models;

namespace AppMover.Services;

/// <summary>
/// Reverses a completed move:
///   1. Validate — junction still exists at OriginalPath, files at NewPath
///   2. Robocopy  NewPath → OriginalPath_restore (temp name, avoids junction conflict)
///   3. Verify    file counts match
///   4. Remove junction at OriginalPath
///   5. Rename    restore temp → OriginalPath
///   5b. Re-patch registry  (swap src/dest)
///   5c. Re-update shortcuts (swap src/dest)
///   6. Delete NewPath
///   7. Mark record as undone in history
/// </summary>
public sealed class UndoEngine
{
    public event Action<string>? LogLine;
    public event Action<double>? ProgressChanged;
    public event Action<string>? PhaseChanged;

    public async Task<bool> UndoAsync(MoveRecord record, CancellationToken ct)
    {
        var originalPath = record.OriginalPath;
        var newPath      = record.NewPath;
        var restoreTmp   = originalPath + "_AppMover_restore_" +
                           DateTime.Now.ToString("yyyyMMdd_HHmmss");

        Log($"Undoing move of: {record.AppName}");
        Log($"  Junction:  {originalPath}");
        Log($"  Files at:  {newPath}");
        Log("");

        try
        {
            // ── 1. Validate ────────────────────────────────────────────
            SetPhase("Validating…");
            if (!Directory.Exists(newPath))
                return Fail($"New path no longer exists: {newPath}");

            if (!IsJunction(originalPath) && !Directory.Exists(originalPath))
                return Fail($"Original path does not exist: {originalPath}");

            var srcRoot  = Path.GetPathRoot(originalPath) ?? "";
            var destRoot = Path.GetPathRoot(newPath)      ?? "";
            var srcDrive = new DriveInfo(srcRoot);

            // Estimate space needed
            long needed = EstimateSize(newPath);
            if (needed > 0 && srcDrive.AvailableFreeSpace < needed)
                return Fail($"Not enough space on original drive to restore. " +
                            $"Need ~{FormatBytes(needed)}, " +
                            $"have {FormatBytes(srcDrive.AvailableFreeSpace)}.");

            ct.ThrowIfCancellationRequested();

            // ── 2. Robocopy NewPath → restoreTmp ──────────────────────
            SetPhase("Copying files back…");
            Log("Copying files back to original drive…");
            var (rcExit, filesCopied) = await RunRobocopyAsync(newPath, restoreTmp, ct);

            if (rcExit >= 8)
            {
                await TryDelete(restoreTmp);
                return Fail($"Robocopy failed (exit {rcExit}).");
            }

            if (ct.IsCancellationRequested)
            {
                await TryDelete(restoreTmp);
                return Fail("Cancelled.");
            }

            // ── 3. Verify ──────────────────────────────────────────────
            SetPhase("Verifying…");
            var srcCount  = CountFiles(newPath);
            var destCount = CountFiles(restoreTmp);
            if (srcCount != destCount)
            {
                await TryDelete(restoreTmp);
                return Fail($"File count mismatch (src={srcCount}, dest={destCount}).");
            }

            // ── 4. Remove junction ─────────────────────────────────────
            SetPhase("Removing junction…");
            Log($"Removing junction: {originalPath}");
            if (IsJunction(originalPath))
            {
                try { Directory.Delete(originalPath, false); }
                catch (Exception ex)
                {
                    await TryDelete(restoreTmp);
                    return Fail($"Could not remove junction: {ex.Message}");
                }
            }

            // ── 5. Rename restoreTmp → originalPath ────────────────────
            SetPhase("Restoring original path…");
            Log($"Restoring: {restoreTmp}  →  {originalPath}");
            try { Directory.Move(restoreTmp, originalPath); }
            catch (Exception ex)
            {
                // Attempt to put the junction back so app still works
                TryCreateJunction(originalPath, newPath);
                await TryDelete(restoreTmp);
                return Fail($"Could not rename restore folder: {ex.Message}");
            }

            SetProgress(70);

            // ── 5b. Re-patch registry (reverse direction) ──────────────
            SetPhase("Restoring registry…");
            Log("");
            Log("Restoring registry entries…");
            try
            {
                var patcher = new RegistryPatcher();
                patcher.LogLine += l => Log("  " + l);
                var changes = patcher.Patch(newPath, originalPath, ct);
                Log($"  {changes.Count} registry value(s) restored.");
            }
            catch (Exception ex) { Log($"  Registry restore warning: {ex.Message}"); }

            // ── 5c. Re-update shortcuts (reverse direction) ────────────
            SetPhase("Restoring shortcuts…");
            Log("");
            Log("Restoring shortcuts…");
            try
            {
                var su = new ShortcutUpdater();
                su.LogLine += l => Log("  " + l);
                var sc = su.Update(newPath, originalPath, ct);
                Log($"  {sc.Count} shortcut(s) restored.");
            }
            catch (Exception ex) { Log($"  Shortcut restore warning: {ex.Message}"); }

            SetProgress(90);

            // ── 6. Delete NewPath ──────────────────────────────────────
            SetPhase("Cleaning up…");
            Log("");
            Log($"Deleting moved location: {newPath}");
            try
            {
                await TryDelete(newPath);
                Log("  Done.");
            }
            catch (Exception ex)
            {
                Log($"  Warning: could not fully delete {newPath}: {ex.Message}");
                Log("  You can delete it manually.");
            }

            // ── 7. Mark undone ─────────────────────────────────────────
            record.IsUndone = true;
            var history = HistoryService.Load();
            var existing = history.FirstOrDefault(r => r.Id == record.Id);
            if (existing is not null) existing.IsUndone = true;
            HistoryService.Save(history);

            SetProgress(100);
            SetPhase("Undo complete");
            Log("");
            Log($"✓  Undo complete. {record.AppName} is back at {originalPath}");
            return true;
        }
        catch (OperationCanceledException)
        {
            Log("Cancelled.");
            await TryDelete(restoreTmp);
            return false;
        }
        catch (Exception ex)
        {
            Log($"Unexpected error: {ex.Message}");
            return false;
        }
    }

    // ── Robocopy ──────────────────────────────────────────────────────────
    private async Task<(int exitCode, long filesCopied)>
        RunRobocopyAsync(string src, string dest, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(
            "robocopy",
            $"\"{src}\" \"{dest}\" /E /COPYALL /R:3 /W:1 /NP /UNICODE")
        {
            UseShellExecute        = false,
            RedirectStandardOutput = true,
            RedirectStandardError  = true,
            CreateNoWindow         = true,
            StandardOutputEncoding = System.Text.Encoding.Unicode,
        };

        using var proc = new Process { StartInfo = psi };
        long total = CountFiles(src);
        long done  = 0;

        proc.Start();

        proc.OutputDataReceived += (_, e) =>
        {
            if (e.Data is null) return;
            var line = e.Data.Trim();
            if (line.Length == 0) return;
            if (line.Contains('\\'))
            {
                done++;
                if (total > 0)
                    SetProgress(Math.Min(65, done * 65.0 / total));
            }
            Log("  " + line);
        };

        proc.BeginOutputReadLine();
        proc.BeginErrorReadLine();

        await Task.Run(() =>
        {
            while (!proc.WaitForExit(500))
            {
                if (!ct.IsCancellationRequested) continue;
                try { proc.Kill(entireProcessTree: true); } catch { }
                return;
            }
            proc.WaitForExit();
        }, ct);

        return (proc.ExitCode, done);
    }

    // ── Helpers ───────────────────────────────────────────────────────────
    private static bool IsJunction(string path)
    {
        try
        {
            var info = new DirectoryInfo(path);
            return info.Exists && info.Attributes.HasFlag(FileAttributes.ReparsePoint);
        }
        catch { return false; }
    }

    private static void TryCreateJunction(string junctionPath, string targetPath)
    {
        try
        {
            var psi = new ProcessStartInfo("cmd.exe",
                $"/c mklink /J \"{junctionPath}\" \"{targetPath}\"")
            {
                UseShellExecute  = false,
                CreateNoWindow   = true,
                RedirectStandardOutput = true,
            };
            using var p = Process.Start(psi)!;
            p.WaitForExit();
        }
        catch { /* best-effort */ }
    }

    private static async Task TryDelete(string path)
    {
        if (!Directory.Exists(path)) return;
        await Task.Run(() =>
        {
            try
            {
                foreach (var f in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
                {
                    try { File.SetAttributes(f, FileAttributes.Normal); } catch { }
                }
                Directory.Delete(path, recursive: true);
            }
            catch { /* best-effort */ }
        });
    }

    private static long CountFiles(string path)
    {
        try { return new DirectoryInfo(path).EnumerateFiles("*", SearchOption.AllDirectories).LongCount(); }
        catch { return 0; }
    }

    private static long EstimateSize(string path)
    {
        try
        {
            return new DirectoryInfo(path)
                .EnumerateFiles("*", SearchOption.AllDirectories)
                .Sum(f => { try { return f.Length; } catch { return 0L; } });
        }
        catch { return 0; }
    }

    private static string FormatBytes(long b) => b switch
    {
        >= 1_073_741_824L => $"{b / 1_073_741_824.0:F1} GB",
        >= 1_048_576L     => $"{b / 1_048_576.0:F1} MB",
        _                 => $"{b / 1_024.0:F0} KB",
    };

    private bool Fail(string msg) { Log($"✗  {msg}"); return false; }

    private void Log(string l)      => LogLine?.Invoke(l);
    private void SetProgress(double p) => ProgressChanged?.Invoke(p);
    private void SetPhase(string p) => PhaseChanged?.Invoke(p);
}
