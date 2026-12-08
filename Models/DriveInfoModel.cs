using System.IO;

namespace AppMover.Models;

/// <summary>Represents one available drive for use in the destination picker.</summary>
public sealed class DriveInfoModel
{
    public string Root       { get; init; } = string.Empty;   // e.g. "D:\"
    public string Letter     { get; init; } = string.Empty;   // e.g. "D:"
    public string Label      { get; init; } = string.Empty;   // volume label
    public long   TotalBytes { get; init; }
    public long   FreeBytes  { get; init; }
    public bool   IsCurrent  { get; set;  }   // true = app already lives here

    public string TotalDisplay => FormatBytes(TotalBytes);
    public string FreeDisplay  => FormatBytes(FreeBytes);

    /// <summary>Fraction 0–1 of space that is USED (for the progress bar).</summary>
    public double UsedFraction => TotalBytes > 0
        ? Math.Clamp(1.0 - (double)FreeBytes / TotalBytes, 0, 1)
        : 0;

    /// <summary>Display name shown on the card, e.g. "D:  (Games)  —  120 GB free"</summary>
    public string DisplayTitle => string.IsNullOrWhiteSpace(Label)
        ? $"{Letter}  —  {FreeDisplay} free of {TotalDisplay}"
        : $"{Letter}  ({Label})  —  {FreeDisplay} free of {TotalDisplay}";

    private static string FormatBytes(long bytes) => bytes switch
    {
        >= 1_073_741_824L => $"{bytes / 1_073_741_824.0:F1} GB",
        >= 1_048_576L     => $"{bytes / 1_048_576.0:F0} MB",
        _                 => $"{bytes / 1_024.0:F0} KB",
    };

    /// <summary>
    /// Returns all fixed drives that are ready, sorted by drive letter.
    /// </summary>
    public static List<DriveInfoModel> GetAll()
    {
        return DriveInfo.GetDrives()
            .Where(d => d.DriveType == DriveType.Fixed && d.IsReady)
            .OrderBy(d => d.Name)
            .Select(d => new DriveInfoModel
            {
                Root       = d.RootDirectory.FullName,
                Letter     = d.Name.TrimEnd('\\'),
                Label      = d.VolumeLabel,
                TotalBytes = d.TotalSize,
                FreeBytes  = d.AvailableFreeSpace,
            })
            .ToList();
    }
}
