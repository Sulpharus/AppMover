namespace AppMover.Models;

/// <summary>
/// Persisted record of one completed move operation.
/// Stored in %APPDATA%\AppMover\history.json.
/// </summary>
public sealed class MoveRecord
{
    public Guid     Id           { get; init; } = Guid.NewGuid();
    public DateTime Timestamp    { get; init; } = DateTime.Now;

    public string   AppName      { get; init; } = string.Empty;

    /// <summary>Original install path (now a directory junction).</summary>
    public string   OriginalPath { get; init; } = string.Empty;

    /// <summary>New location where the files actually live.</summary>
    public string   NewPath      { get; init; } = string.Empty;

    public long     FilesCopied  { get; init; }
    public long     BytesCopied  { get; init; }
    public int      RegistryPatched  { get; init; }
    public int      ShortcutsUpdated { get; init; }

    /// <summary>True after the move has been successfully undone.</summary>
    public bool     IsUndone     { get; set; }

    // ── Display helpers ───────────────────────────────────────────────────
    public string TimestampDisplay => Timestamp.ToString("yyyy-MM-dd  HH:mm");

    public string SizeDisplay => BytesCopied switch
    {
        >= 1_073_741_824L => $"{BytesCopied / 1_073_741_824.0:F2} GB",
        >= 1_048_576L     => $"{BytesCopied / 1_048_576.0:F1} MB",
        >= 1_024L         => $"{BytesCopied / 1_024.0:F0} KB",
        _                 => $"{BytesCopied} B",
    };

    public string StatusDisplay  => IsUndone ? "Undone" : "Active";
}
