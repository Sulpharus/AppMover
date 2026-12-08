namespace AppMover.Models;

/// <summary>Records a single .lnk file that was updated during a move.</summary>
public sealed class ShortcutChange
{
    /// <summary>Full path to the .lnk file.</summary>
    public string LnkPath { get; init; } = string.Empty;

    // Target (what the shortcut launches)
    public string OldTargetPath { get; init; } = string.Empty;
    public string NewTargetPath { get; init; } = string.Empty;

    // Working directory (optional — empty = unchanged)
    public string OldWorkingDir { get; init; } = string.Empty;
    public string NewWorkingDir { get; init; } = string.Empty;

    // Icon location (optional — empty = unchanged)
    public string OldIconPath { get; init; } = string.Empty;
    public string NewIconPath { get; init; } = string.Empty;

    public string Summary =>
        $"{LnkPath}\n" +
        $"  Target:  {OldTargetPath}\n" +
        $"        → {NewTargetPath}" +
        (string.IsNullOrEmpty(NewWorkingDir) ? "" :
        $"\n  WorkDir: {OldWorkingDir}\n        → {NewWorkingDir}");
}
