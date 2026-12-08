using AppMover.Models;

namespace AppMover.Services;

public enum MovePhase
{
    Validating,
    Copying,
    Verifying,
    CreatingJunction,
    PatchingRegistry,
    UpdatingShortcuts,
    PatchingEnvironment,
    PatchingCom,
    PatchingScheduledTasks,
    PatchingFirewall,
    Cleanup,
    Done,
    RollingBack,
}

public sealed class MoveResult
{
    public bool     Succeeded    { get; init; }
    public string   ErrorMessage { get; init; } = string.Empty;

    // File stats
    public long     FilesCopied      { get; init; }
    public long     BytesCopied      { get; init; }
    public TimeSpan Duration         { get; init; }

    // Changes recorded for undo (Step 7)
    public List<RegistryChange>  RegistryChanges  { get; init; } = [];
    public List<ShortcutChange>  ShortcutChanges  { get; init; } = [];

    // Paths recorded for undo
    public string SourcePath { get; init; } = string.Empty;
    public string DestPath   { get; init; } = string.Empty;

    public static MoveResult Ok(
        long files, long bytes, TimeSpan duration,
        string sourcePath, string destPath,
        List<RegistryChange> registryChanges,
        List<ShortcutChange> shortcutChanges) => new()
    {
        Succeeded       = true,
        FilesCopied     = files,
        BytesCopied     = bytes,
        Duration        = duration,
        SourcePath      = sourcePath,
        DestPath        = destPath,
        RegistryChanges = registryChanges,
        ShortcutChanges = shortcutChanges,
    };

    public static MoveResult Fail(string reason) => new()
    {
        Succeeded    = false,
        ErrorMessage = reason,
    };
}
