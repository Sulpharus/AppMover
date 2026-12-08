using System.IO;
using System.Windows.Media;

namespace AppMover.Models;

/// <summary>Represents a discovered installed application.</summary>
public sealed class InstalledApp
{
    public string DisplayName   { get; init; } = string.Empty;
    public string Publisher     { get; init; } = string.Empty;
    public string InstallPath   { get; set;  } = string.Empty;  // mutable: updated after move
    public string Version       { get; init; } = string.Empty;
    public string UninstallKey  { get; init; } = string.Empty;  // subkey name under Uninstall
    public string IconString    { get; init; } = string.Empty;  // raw DisplayIcon registry value
    public long   SizeBytes     { get; set;  }

    public string DriveLetter => Path.GetPathRoot(InstallPath)?.TrimEnd('\\') ?? "";

    /// <summary>Human-readable size (e.g. "1.23 GB").</summary>
    public string SizeDisplay => SizeBytes switch
    {
        >= 1_073_741_824 => $"{SizeBytes / 1_073_741_824.0:F2} GB",
        >= 1_048_576     => $"{SizeBytes / 1_048_576.0:F1} MB",
        >= 1_024         => $"{SizeBytes / 1_024.0:F0} KB",
        _                => $"{SizeBytes} B"
    };

    /// <summary>Optional icon loaded from the install directory or registry.</summary>
    public ImageSource? IconSource { get; set; }
}
