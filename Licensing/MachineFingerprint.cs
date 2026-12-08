using System.Management;
using System.Security.Cryptography;
using System.Text;

namespace AppMover.Licensing;

internal static class MachineFingerprint
{
    private static string? _cached;

    public static string Get()
    {
        if (_cached is not null) return _cached;

        var raw = string.Join("|",
            GetWmiValue("Win32_Processor", "ProcessorId"),
            GetWmiValue("Win32_BaseBoard", "SerialNumber"),
            GetWindowsProductId());

        _cached = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(raw)))[..32];
        return _cached;
    }

    private static string GetWmiValue(string wmiClass, string property)
    {
        try
        {
            using var searcher = new ManagementObjectSearcher($"SELECT {property} FROM {wmiClass}");
            foreach (var obj in searcher.Get())
            {
                var val = obj[property]?.ToString();
                if (!string.IsNullOrWhiteSpace(val)) return val;
            }
        }
        catch { }
        return "UNKNOWN";
    }

    private static string GetWindowsProductId()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(
                @"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
            return key?.GetValue("ProductId")?.ToString() ?? "UNKNOWN";
        }
        catch { return "UNKNOWN"; }
    }
}
