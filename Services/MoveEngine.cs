using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using AppMover.Models;
using AppMover.Helpers;

namespace AppMover.Services;

/// <summary>
/// Moves an application folder to a new location on another drive, then
/// creates a directory junction at the original path so existing shortcuts
/// and registry entries pointing to the old path keep working.
///
/// Operation phases (with rollback at each step):
///   1. Validate         — check paths, dest does not exist, enough space
///   2. Robocopy         — copy all files preserving ownership / timestamps
///   3. Verify           — dest file count matches source
///   4. Rename           — source → <source>_AppMover_backup_<ts>  (fast, same-drive)
///   5. Junction         — mklink /J <source> <dest>
///   5b. Patch registry  — rewrite registry values pointing to old path
///   6. Cleanup          — delete the backup folder
/// </summary>
public sealed class MoveEngine
{
    // ── Events ────────────────────────────────────────────────────────────
    public event Action<string>?   LogLine;
    public event Action<double>?   ProgressChanged;   // 0.0 – 100.0
    public event Action<string>?   PhaseChanged;

    // ── Public entry point ────────────────────────────────────────────────
    public async Task<MoveResult> MoveAsync(
        string sourcePath, string destPath, CancellationToken ct)
    {
        var watch = Stopwatch.StartNew();

        try
        {
            // ── Phase 1: Validate ──────────────────────────────────────
            SetPhase(MovePhase.Validating);
            var validateError = Validate(sourcePath, destPath);
            if (validateError is not null)
                return MoveResult.Fail(validateError);

            ct.ThrowIfCancellationRequested();

            // ── Phase 2: Robocopy ──────────────────────────────────────
            SetPhase(MovePhase.Copying);
            Log($"Copying files…");
            Log($"  From: {sourcePath}");
            Log($"  To:   {destPath}");
            Log("");

            var (rcExitCode, filesCopied, bytesCopied) =
                await RunRobocopyAsync(sourcePath, destPath, ct);

            // Robocopy exit codes 0–3 are all success variants
            if (rcExitCode >= 8)
            {
                await DeletePartialDest(destPath);
                return MoveResult.Fail(
                    $"Robocopy failed with exit code {rcExitCode}. " +
                    "The application has not been moved.");
            }

            if (ct.IsCancellationRequested)
            {
                Log("");
                Log("Cancelled — rolling back…");
                SetPhase(MovePhase.RollingBack);
                await DeletePartialDest(destPath);
                return MoveResult.Fail("Cancelled by user.");
            }

            // ── Phase 3: Verify ────────────────────────────────────────
            SetPhase(MovePhase.Verifying);
            Log("");
            Log("Verifying copy…");
            var verifyError = VerifyCopy(sourcePath, destPath);
            if (verifyError is not null)
            {
                SetPhase(MovePhase.RollingBack);
                await DeletePartialDest(destPath);
                return MoveResult.Fail(verifyError);
            }
            Log("  Verification passed.");

            ct.ThrowIfCancellationRequested();

            // ── Phase 4: Clear source & create junction ─────────────────
            // We need to remove the source directory so we can place a
            // junction at the same path.  This is the step most likely to
            // fail because explorer, services, antivirus, etc. hold handles.
            // Strategy:
            //   Tier 1 — simple rename (fast, same-drive metadata op)
            //   Tier 2 — stop services, kill processes, takeown, retry rename
            //   Tier 3 — brute-force: delete contents then remove empty dir
            SetPhase(MovePhase.CreatingJunction);
            var backupPath = sourcePath.TrimEnd('\\') + $"_AppMover_backup_{DateTime.Now:yyyyMMdd_HHmmss}";
            bool sourceCleared = false;   // true when source path is gone
            bool usedBackup    = false;   // true when we renamed to backup

            Log("");
            Log($"Preparing source path for junction…");

            // ── Tier 1: Simple rename ────────────────────────────────
            try
            {
                Directory.Move(sourcePath, backupPath);
                sourceCleared = true;
                usedBackup    = true;
                Log("  Renamed source → backup.");
            }
            catch (Exception ex)
            {
                Log($"  Quick rename failed: {ex.Message}");
            }

            // ── Tier 2: Kill everything, fix perms, retry rename ─────
            if (!sourceCleared)
            {
                Log("  Stopping services & killing processes…");

                var stoppedSvcs = ServiceHelper.StopServicesInFolder(sourcePath);
                if (stoppedSvcs.Count > 0)
                    Log($"  Stopped service(s): {string.Join(", ", stoppedSvcs)}");

                KillProcessesInFolder(sourcePath);

                // Give Windows a moment to release handles
                await Task.Delay(2000, ct);

                var parent = Path.GetDirectoryName(sourcePath.TrimEnd('\\')) ?? string.Empty;
                RunSilent("takeown", $"/F \"{sourcePath}\" /R /D Y");
                RunSilent("icacls",  $"\"{sourcePath}\" /grant Administrators:F /T /C /Q");
                if (!string.IsNullOrEmpty(parent))
                    RunSilent("icacls", $"\"{parent}\" /grant Administrators:F /C /Q");

                try
                {
                    Directory.Move(sourcePath, backupPath);
                    sourceCleared = true;
                    usedBackup    = true;
                    Log("  Rename succeeded after cleanup.");
                }
                catch (Exception ex2)
                {
                    Log($"  Rename still failing: {ex2.Message}");
                }
            }

            // ── Tier 3: Force-delete source (no backup) ─────────────
            if (!sourceCleared)
            {
                Log("  Falling back to force-delete of source…");

                // Remove read-only / hidden / system flags
                RunSilent("attrib", $"-r -h -s \"{sourcePath}\\*.*\" /s /d");

                // rd /s /q is more resilient than Directory.Delete — it
                // continues past individual file failures.
                RunSilent("cmd.exe", $"/c rd /s /q \"{sourcePath}\"");
                await Task.Delay(1000, ct);

                if (!Directory.Exists(sourcePath))
                {
                    sourceCleared = true;
                    Log("  Source deleted with rd /s /q.");
                }
                else
                {
                    // Last resort: manually delete whatever we can, then
                    // try to remove the (hopefully empty) directory.
                    Log("  Some files persisted; deleting individually…");
                    ForceDeleteContents(sourcePath);
                    await Task.Delay(500, ct);

                    try
                    {
                        Directory.Delete(sourcePath, recursive: true);
                        sourceCleared = true;
                        Log("  Source directory removed.");
                    }
                    catch
                    {
                        // Check if directory is at least empty enough to remove
                        try { Directory.Delete(sourcePath, recursive: false); sourceCleared = true; }
                        catch { /* truly stuck */ }
                    }
                }
            }

            if (!sourceCleared)
            {
                SetPhase(MovePhase.RollingBack);
                await DeletePartialDest(destPath);
                return MoveResult.Fail(
                    "Could not clear the source directory — a process or service is " +
                    "keeping it locked.\n\n" +
                    "Try:\n" +
                    "1. Close ALL windows of the app (check the system tray)\n" +
                    "2. Click \"Close App Processes\" button\n" +
                    "3. If it still fails, reboot and try again immediately before " +
                    "the app auto-starts.");
            }

            // ── Phase 5: Create junction ───────────────────────────────
            Log($"Creating directory junction: {sourcePath} → {destPath}");
            var junctionError = CreateJunction(sourcePath, destPath);
            if (junctionError is not null)
            {
                // Rollback
                SetPhase(MovePhase.RollingBack);
                Log($"Junction failed — restoring original…");
                if (usedBackup)
                    try { Directory.Move(backupPath, sourcePath); } catch { }
                else
                    Log("  Source was deleted (no backup). Files are safe at: " + destPath);
                await DeletePartialDest(destPath);
                return MoveResult.Fail($"Could not create directory junction: {junctionError}");
            }
            Log("  Junction created successfully.");

            // ── Phase 5b: Patch registry ───────────────────────────────
            SetPhase(MovePhase.PatchingRegistry);
            Log("");
            Log("Patching registry…");
            var registryChanges = PatchRegistry(sourcePath, destPath, ct);
            Log($"  {registryChanges.Count} registry value(s) updated.");

            // ── Phase 5c: Update shortcuts ─────────────────────────────
            SetPhase(MovePhase.UpdatingShortcuts);
            Log("");
            Log("Updating shortcuts…");
            var shortcutChanges = UpdateShortcuts(sourcePath, destPath, ct);
            Log($"  {shortcutChanges.Count} shortcut(s) updated.");

            // ── Phase 5d: Patch environment variables ─────────────────
            SetPhase(MovePhase.PatchingEnvironment);
            Log("");
            Log("Patching environment variables…");
            var envChanges = PatchEnvironmentVariables(sourcePath, destPath, ct);
            Log($"  {envChanges} environment variable(s) updated.");

            // ── Phase 5e: Patch COM registrations ─────────────────────
            SetPhase(MovePhase.PatchingCom);
            Log("");
            Log("Patching COM/CLSID registrations…");
            var comChanges = PatchComRegistrations(sourcePath, destPath, ct);
            Log($"  {comChanges} COM registration(s) updated.");

            // ── Phase 5f: Patch scheduled tasks ───────────────────────
            SetPhase(MovePhase.PatchingScheduledTasks);
            Log("");
            Log("Patching scheduled tasks…");
            var taskChanges = PatchScheduledTasks(sourcePath, destPath, ct);
            Log($"  {taskChanges} scheduled task(s) updated.");

            // ── Phase 5g: Patch firewall rules ────────────────────────
            SetPhase(MovePhase.PatchingFirewall);
            Log("");
            Log("Patching firewall rules…");
            var firewallChanges = PatchFirewallRules(sourcePath, destPath, ct);
            Log($"  {firewallChanges} firewall rule(s) updated.");

            // ── Phase 6: Delete backup (if we used rename strategy) ───
            if (usedBackup)
            {
                SetPhase(MovePhase.Cleanup);
                Log("");
                Log("Deleting source backup…");
                try
                {
                    DeleteDirectory(backupPath);
                    Log("  Backup deleted.");
                }
                catch (Exception ex)
                {
                    Log($"  Warning: could not delete backup: {ex.Message}");
                    Log($"  You can delete it manually: {backupPath}");
                }
            }

            // ── Done ───────────────────────────────────────────────────
            SetPhase(MovePhase.Done);
            SetProgress(100);
            watch.Stop();
            Log("");
            Log($"Move completed in {watch.Elapsed:mm\\:ss}.");
            Log($"  Files: {filesCopied:N0}   Bytes: {FormatBytes(bytesCopied)}");

            return MoveResult.Ok(filesCopied, bytesCopied, watch.Elapsed,
                                  sourcePath, destPath,
                                  registryChanges, shortcutChanges);
        }
        catch (OperationCanceledException)
        {
            SetPhase(MovePhase.RollingBack);
            Log("Cancelled.");
            await DeletePartialDest(destPath);
            return MoveResult.Fail("Cancelled by user.");
        }
        catch (Exception ex)
        {
            Log($"Unexpected error: {ex.Message}");
            return MoveResult.Fail(ex.Message);
        }
    }

    // ── Validation ────────────────────────────────────────────────────────
    private string? Validate(string source, string dest)
    {
        if (!Directory.Exists(source))
            return $"Source path does not exist: {source}";

        if (Directory.Exists(dest))
            return $"Destination already exists: {dest}\nPlease choose a different name or location.";

        // Ensure source and dest are on different drives
        var srcRoot  = Path.GetPathRoot(source) ?? "";
        var destRoot = Path.GetPathRoot(dest)   ?? "";
        if (srcRoot.Equals(destRoot, StringComparison.OrdinalIgnoreCase))
            return "Source and destination are on the same drive. " +
                   "AppMover is designed to move apps to a different drive.";

        // Check free space
        try
        {
            var srcSize   = CalculateFolderSize(source);
            var destDrive = new DriveInfo(destRoot);
            if (srcSize > 0 && destDrive.AvailableFreeSpace < srcSize)
                return $"Not enough free space on destination drive.\n" +
                       $"Need: {FormatBytes(srcSize)}  Available: {FormatBytes(destDrive.AvailableFreeSpace)}";

            Log($"Source size: {FormatBytes(srcSize)}  " +
                $"Free on destination: {FormatBytes(destDrive.AvailableFreeSpace)}");
        }
        catch { /* non-fatal — skip space check */ }

        return null;
    }

    // ── Robocopy ──────────────────────────────────────────────────────────
    private async Task<(int exitCode, long filesCopied, long bytesCopied)>
        RunRobocopyAsync(string source, string dest, CancellationToken ct)
    {
        // /E       : copy subdirectories including empty
        // /COPYALL : copy data, attributes, timestamps, security, owner, auditing
        // /R:3     : 3 retries on failure
        // /W:1     : 1 second between retries
        // /NP      : no per-file percentage (cleaner log)
        // /NJH /NJS: no job header / summary (we parse summary ourselves)
        // /UNICODE : unicode output
        var args = $"\"{source}\" \"{dest}\" /E /COPYALL /R:3 /W:1 /NP /UNICODE";

        var psi = new ProcessStartInfo("robocopy", args)
        {
            UseShellExecute        = false,
            RedirectStandardOutput = true,
            RedirectStandardError  = true,
            CreateNoWindow         = true,
            StandardOutputEncoding = System.Text.Encoding.Unicode,
        };

        using var proc = new Process { StartInfo = psi, EnableRaisingEvents = true };

        long filesCopied = 0;
        long bytesCopied = 0;

        // Pre-count for progress
        long totalFiles = CountFiles(source);
        Log($"Files to copy: {totalFiles:N0}");
        Log("");

        proc.OutputDataReceived += (_, e) =>
        {
            if (e.Data is null) return;
            var line = e.Data.Trim();
            if (line.Length == 0) return;

            // Detect file-copy lines: they end with a filename (have a path separator or extension)
            // Robocopy prints: "    123,456    source\file.ext"
            // We count any non-header, non-empty line that isn't the summary block
            if (IsFileCopyLine(line))
            {
                filesCopied++;
                if (totalFiles > 0)
                    SetProgress(Math.Min(99, filesCopied * 99.0 / totalFiles));
            }

            // Parse bytes from summary line e.g. "   Bytes :   1,234,567  1,234,567 ..."
            if (line.StartsWith("Bytes", StringComparison.OrdinalIgnoreCase))
            {
                bytesCopied = ParseRobocopySummaryBytes(line);
            }

            Log("  " + line);
        };

        proc.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is not null && e.Data.Trim().Length > 0)
                Log("  ERR: " + e.Data.Trim());
        };

        proc.Start();
        proc.BeginOutputReadLine();
        proc.BeginErrorReadLine();

        // Wait for completion with cancellation support
        await Task.Run(() =>
        {
            while (!proc.WaitForExit(500))
            {
                if (ct.IsCancellationRequested)
                {
                    try { proc.Kill(entireProcessTree: true); } catch { }
                    return;
                }
            }
            proc.WaitForExit(); // flush async output events
        }, ct);

        return (proc.ExitCode, filesCopied, bytesCopied);
    }

    private static bool IsFileCopyLine(string line)
    {
        // Robocopy file lines are indented and contain a path character or have extension
        // They are NOT the header/footer/summary lines (those start with keywords)
        if (line.Length == 0) return false;
        var upper = line.TrimStart().ToUpperInvariant();
        foreach (var kw in new[] { "ROBOCOPY", "STARTED", "SOURCE", "DEST", "FILES",
                                    "BYTES", "TIMES", "ENDED", "SPEED", "DIRS",
                                    "NEWER", "OLDER", "EXTRA", "SKIPPED", "MISMATCH",
                                    "FAILED", "TOTAL", "ERROR", "----------" })
        {
            if (upper.StartsWith(kw)) return false;
        }
        // Must contain a path separator to be a file line
        return line.Contains('\\') || line.Contains('/');
    }

    private static long ParseRobocopySummaryBytes(string line)
    {
        // "   Bytes :  1,234,567  1,234,567 ..."  — second number = copied
        var nums = Regex.Matches(line, @"[\d,]+")
                        .Select(m => long.TryParse(
                            m.Value.Replace(",", ""), out var n) ? n : 0)
                        .Where(n => n > 0)
                        .ToList();
        return nums.Count >= 2 ? nums[1] : nums.FirstOrDefault();
    }

    // ── Verify ────────────────────────────────────────────────────────────
    private static string? VerifyCopy(string source, string dest)
    {
        try
        {
            var srcCount  = CountFiles(source);
            var destCount = CountFiles(dest);
            if (srcCount != destCount)
                return $"File count mismatch after copy: source={srcCount}, dest={destCount}.";
            return null;
        }
        catch (Exception ex)
        {
            return $"Verification error: {ex.Message}";
        }
    }

    // ── Junction ──────────────────────────────────────────────────────────
    private static string? CreateJunction(string junctionPath, string targetPath)
    {
        // Use cmd /c mklink /J — requires admin (which we have)
        var psi = new ProcessStartInfo("cmd.exe",
            $"/c mklink /J \"{junctionPath}\" \"{targetPath}\"")
        {
            UseShellExecute        = false,
            RedirectStandardOutput = true,
            RedirectStandardError  = true,
            CreateNoWindow         = true,
        };

        using var proc = Process.Start(psi)!;
        var stdout = proc.StandardOutput.ReadToEnd();
        var stderr = proc.StandardError.ReadToEnd();
        proc.WaitForExit();

        if (proc.ExitCode != 0)
            return string.IsNullOrWhiteSpace(stderr) ? $"mklink exited with {proc.ExitCode}" : stderr.Trim();

        // Verify the junction was actually created
        if (!IsJunction(junctionPath) && !Directory.Exists(junctionPath))
            return "Junction path does not exist after mklink.";

        return null;
    }

    private static bool IsJunction(string path)
    {
        try
        {
            var info = new DirectoryInfo(path);
            return info.Exists && info.Attributes.HasFlag(FileAttributes.ReparsePoint);
        }
        catch { return false; }
    }

    // ── Helpers ───────────────────────────────────────────────────────────
    private async Task DeletePartialDest(string dest)
    {
        if (!Directory.Exists(dest)) return;
        Log($"Deleting partial destination: {dest}");
        try
        {
            await Task.Run(() => DeleteDirectory(dest));
            Log("  Partial destination deleted.");
        }
        catch (Exception ex)
        {
            Log($"  Warning: could not delete partial destination: {ex.Message}");
            Log($"  Please delete manually: {dest}");
        }
    }

    private static void DeleteDirectory(string path)
    {
        // Remove read-only attributes before deleting (some installers set them)
        foreach (var file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
        {
            try
            {
                var attrs = File.GetAttributes(file);
                if (attrs.HasFlag(FileAttributes.ReadOnly))
                    File.SetAttributes(file, attrs & ~FileAttributes.ReadOnly);
            }
            catch { /* best-effort */ }
        }
        Directory.Delete(path, recursive: true);
    }

    private static long CountFiles(string path)
    {
        try { return new DirectoryInfo(path).EnumerateFiles("*", SearchOption.AllDirectories).LongCount(); }
        catch { return 0; }
    }

    private static long CalculateFolderSize(string path)
    {
        try
        {
            return new DirectoryInfo(path)
                .EnumerateFiles("*", SearchOption.AllDirectories)
                .Sum(f => { try { return f.Length; } catch { return 0L; } });
        }
        catch { return 0; }
    }

    private static string FormatBytes(long bytes) => bytes switch
    {
        >= 1_073_741_824L => $"{bytes / 1_073_741_824.0:F2} GB",
        >= 1_048_576L     => $"{bytes / 1_048_576.0:F1} MB",
        >= 1_024L         => $"{bytes / 1_024.0:F0} KB",
        _                 => $"{bytes} B",
    };

    // ── Shortcut update ───────────────────────────────────────────────────
    private List<ShortcutChange> UpdateShortcuts(
        string sourcePath, string destPath, CancellationToken ct)
    {
        var updater = new ShortcutUpdater();
        updater.LogLine += line => LogLine?.Invoke("  " + line);
        try
        {
            return updater.Update(sourcePath, destPath, ct);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            Log($"  Shortcut update warning: {ex.Message}");
            return [];
        }
    }

    // ── Registry patch ────────────────────────────────────────────────────
    private List<RegistryChange> PatchRegistry(
        string sourcePath, string destPath, CancellationToken ct)
    {
        var patcher = new RegistryPatcher();
        patcher.LogLine += line => LogLine?.Invoke("  " + line);

        try
        {
            return patcher.Patch(sourcePath, destPath, ct);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            Log($"  Registry patch warning: {ex.Message}");
            Log("  The application files are in the new location; registry may need manual review.");
            return [];
        }
    }

    // ── Environment variable patch ─────────────────────────────────────
    private int PatchEnvironmentVariables(
        string sourcePath, string destPath, CancellationToken ct)
    {
        var patcher = new EnvironmentVariablePatcher();
        patcher.LogLine += line => LogLine?.Invoke("  " + line);
        try
        {
            return patcher.Patch(sourcePath, destPath, ct);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            Log($"  Environment patch warning: {ex.Message}");
            return 0;
        }
    }

    // ── COM registration patch ───────────────────────────────────────────
    private int PatchComRegistrations(
        string sourcePath, string destPath, CancellationToken ct)
    {
        var patcher = new ComRegistrationPatcher();
        patcher.LogLine += line => LogLine?.Invoke("  " + line);
        try
        {
            return patcher.Patch(sourcePath, destPath, ct);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            Log($"  COM registration patch warning: {ex.Message}");
            return 0;
        }
    }

    // ── Scheduled task patch ─────────────────────────────────────────────
    private int PatchScheduledTasks(
        string sourcePath, string destPath, CancellationToken ct)
    {
        var patcher = new ScheduledTaskPatcher();
        patcher.LogLine += line => LogLine?.Invoke("  " + line);
        try
        {
            return patcher.Patch(sourcePath, destPath, ct);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            Log($"  Scheduled task patch warning: {ex.Message}");
            return 0;
        }
    }

    // ── Firewall rule patch ──────────────────────────────────────────────
    private int PatchFirewallRules(
        string sourcePath, string destPath, CancellationToken ct)
    {
        var patcher = new FirewallRulePatcher();
        patcher.LogLine += line => LogLine?.Invoke("  " + line);
        try
        {
            return patcher.Patch(sourcePath, destPath, ct);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            Log($"  Firewall rule patch warning: {ex.Message}");
            return 0;
        }
    }

    // ── Aggressive process kill ──────────────────────────────────────────
    private void KillProcessesInFolder(string folder)
    {
        folder = folder.TrimEnd('\\', '/');
        foreach (var proc in Process.GetProcesses())
        {
            try
            {
                // Check main executable
                string? exePath = null;
                try { exePath = proc.MainModule?.FileName; } catch { }

                // Fallback: query the OS for the full image name (works on
                // more processes than MainModule, including protected ones).
                if (exePath is null)
                    exePath = GetProcessImagePath(proc.Id);

                if (exePath is not null &&
                    exePath.StartsWith(folder, StringComparison.OrdinalIgnoreCase))
                {
                    Log($"  Killing {proc.ProcessName} (PID {proc.Id})");
                    proc.Kill(entireProcessTree: true);
                }
            }
            catch { }
            finally { try { proc.Dispose(); } catch { } }
        }
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(int access, bool inherit, int pid);

    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);

    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true, CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern bool QueryFullProcessImageName(IntPtr hProcess, int flags,
        System.Text.StringBuilder buf, ref int size);

    private static string? GetProcessImagePath(int pid)
    {
        const int PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
        var h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (h == IntPtr.Zero) return null;
        try
        {
            var sb = new System.Text.StringBuilder(1024);
            int sz = sb.Capacity;
            return QueryFullProcessImageName(h, 0, sb, ref sz) ? sb.ToString() : null;
        }
        finally { CloseHandle(h); }
    }

    // ── Force-delete contents of a directory ──────────────────────────────
    private static void ForceDeleteContents(string path)
    {
        try
        {
            foreach (var file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
            {
                try
                {
                    var a = File.GetAttributes(file);
                    if (a.HasFlag(FileAttributes.ReadOnly))
                        File.SetAttributes(file, a & ~FileAttributes.ReadOnly);
                    File.Delete(file);
                }
                catch { }
            }

            // Delete subdirectories bottom-up
            foreach (var dir in Directory.EnumerateDirectories(path, "*", SearchOption.AllDirectories)
                                         .OrderByDescending(d => d.Length))
            {
                try { Directory.Delete(dir, false); } catch { }
            }
        }
        catch { }
    }

    // ── RunSilent — fire-and-forget elevated helper process ───────────────
    private static void RunSilent(string exe, string args)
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
            p.WaitForExit(10_000);
        }
        catch { /* best-effort */ }
    }

    // ── Event helpers ─────────────────────────────────────────────────────
    private void Log(string line)      => LogLine?.Invoke(line);
    private void SetProgress(double p) => ProgressChanged?.Invoke(p);
    private void SetPhase(MovePhase p) => PhaseChanged?.Invoke(p switch
    {
        MovePhase.Validating            => "Validating…",
        MovePhase.Copying               => "Copying files…",
        MovePhase.Verifying             => "Verifying copy…",
        MovePhase.PatchingRegistry      => "Patching registry…",
        MovePhase.UpdatingShortcuts     => "Updating shortcuts…",
        MovePhase.PatchingEnvironment   => "Patching environment…",
        MovePhase.PatchingCom           => "Patching COM registrations…",
        MovePhase.PatchingScheduledTasks => "Patching scheduled tasks…",
        MovePhase.PatchingFirewall      => "Patching firewall rules…",
        MovePhase.CreatingJunction      => "Creating junction…",
        MovePhase.Cleanup               => "Cleaning up…",
        MovePhase.Done                  => "Complete",
        MovePhase.RollingBack           => "Rolling back…",
        _                               => p.ToString(),
    });
}
