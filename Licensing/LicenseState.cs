using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace AppMover.Licensing;

internal sealed class LicenseState
{
    private static readonly string StatePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "AppMover", "license.dat");

    public string? LicenseKey { get; set; }
    public string? MachineId { get; set; }
    public string? InstanceId { get; set; }
    public int TrialMovesRemaining { get; set; } = 3;
    public bool IsActivated { get; set; }
    public DateTime? LastValidation { get; set; }
    public DateTime? ActivationDate { get; set; }

    public bool IsTrialExpired => !IsActivated && TrialMovesRemaining <= 0;

    public bool IsOfflineGracePeriodValid =>
        IsActivated && LastValidation.HasValue &&
        (DateTime.UtcNow - LastValidation.Value).TotalDays <= 14;

    public void DecrementTrial()
    {
        if (!IsActivated && TrialMovesRemaining > 0)
            TrialMovesRemaining--;
    }

    public void Save()
    {
        var dir = Path.GetDirectoryName(StatePath)!;
        Directory.CreateDirectory(dir);

        var json = JsonSerializer.Serialize(this);
        var plainBytes = Encoding.UTF8.GetBytes(json);
        var encrypted = ProtectedData.Protect(plainBytes, GetEntropy(), DataProtectionScope.CurrentUser);
        File.WriteAllBytes(StatePath, encrypted);
    }

    public static LicenseState Load()
    {
        if (!File.Exists(StatePath))
            return new LicenseState { MachineId = MachineFingerprint.Get() };

        try
        {
            var encrypted = File.ReadAllBytes(StatePath);
            var plainBytes = ProtectedData.Unprotect(encrypted, GetEntropy(), DataProtectionScope.CurrentUser);
            var json = Encoding.UTF8.GetString(plainBytes);
            var state = JsonSerializer.Deserialize<LicenseState>(json) ?? new LicenseState();
            state.MachineId = MachineFingerprint.Get();
            return state;
        }
        catch
        {
            return new LicenseState { MachineId = MachineFingerprint.Get() };
        }
    }

    private static byte[] GetEntropy()
    {
        return Encoding.UTF8.GetBytes("AppMover_v1_" + Environment.MachineName);
    }
}
