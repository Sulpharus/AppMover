using Microsoft.Win32;

namespace AppMover.Models;

/// <summary>Records a single registry value that was rewritten during a move.</summary>
public sealed class RegistryChange
{
    /// <summary>Full registry key path, e.g. "HKEY_LOCAL_MACHINE\SOFTWARE\..."</summary>
    public string KeyPath    { get; init; } = string.Empty;

    /// <summary>Value name inside the key. Empty string = default value.</summary>
    public string ValueName  { get; init; } = string.Empty;

    public RegistryValueKind ValueKind { get; init; }

    /// <summary>Original value (before patching).</summary>
    public object OldData    { get; init; } = string.Empty;

    /// <summary>New value (after patching).</summary>
    public object NewData    { get; init; } = string.Empty;

    /// <summary>Human-readable summary for the log / undo UI.</summary>
    public string Summary =>
        $"{KeyPath}\\{ValueName}  [{ValueKind}]\n" +
        $"  Was: {FormatData(OldData)}\n" +
        $"  Now: {FormatData(NewData)}";

    private static string FormatData(object data) => data switch
    {
        string[] arr => string.Join(" | ", arr),
        _            => data?.ToString() ?? "(null)",
    };
}
