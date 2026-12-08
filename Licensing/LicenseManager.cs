namespace AppMover.Licensing;

internal sealed class LicenseManager
{
    private static LicenseManager? _instance;
    public static LicenseManager Instance => _instance ??= new LicenseManager();

    private readonly LicenseClient _client = new();
    public LicenseState State { get; private set; } = null!;

    private LicenseManager() { }

    public void Initialize()
    {
        State = LicenseState.Load();
    }

    public bool CanMove()
    {
        if (State.IsActivated)
            return true;
        return State.TrialMovesRemaining > 0;
    }

    public void RecordMove()
    {
        if (!State.IsActivated)
        {
            State.DecrementTrial();
            State.Save();
        }
    }

    public async Task<(bool Success, string? Error)> ActivateAsync(string licenseKey)
    {
        var machineId = MachineFingerprint.Get();
        var result = await _client.ActivateAsync(licenseKey, machineId);

        if (result.Success)
        {
            State.LicenseKey = licenseKey;
            State.InstanceId = result.InstanceId;
            State.IsActivated = true;
            State.ActivationDate = DateTime.UtcNow;
            State.LastValidation = DateTime.UtcNow;
            State.Save();
            return (true, null);
        }

        if (result.Error == "OFFLINE")
            return (false, "Cannot reach the license server. Please check your internet connection.");

        return (false, result.Error ?? "Activation failed.");
    }

    public async Task<bool> ValidateOnlineAsync()
    {
        if (!State.IsActivated || string.IsNullOrEmpty(State.LicenseKey) || string.IsNullOrEmpty(State.InstanceId))
            return false;

        var result = await _client.ValidateAsync(State.LicenseKey, State.InstanceId);

        if (result.Success)
        {
            State.LastValidation = DateTime.UtcNow;
            State.Save();
            return true;
        }

        if (result.Error == "OFFLINE")
            return State.IsOfflineGracePeriodValid;

        State.IsActivated = false;
        State.Save();
        return false;
    }

    public async Task<bool> DeactivateAsync()
    {
        if (!State.IsActivated || string.IsNullOrEmpty(State.LicenseKey) || string.IsNullOrEmpty(State.InstanceId))
            return false;

        var result = await _client.DeactivateAsync(State.LicenseKey, State.InstanceId);

        if (result.Success || result.Error == "OFFLINE")
        {
            State.IsActivated = false;
            State.LicenseKey = null;
            State.LastValidation = null;
            State.ActivationDate = null;
            State.Save();
            return true;
        }

        return false;
    }

    public LicenseStatus GetStatus()
    {
        if (State.IsActivated)
        {
            if (State.IsOfflineGracePeriodValid || State.LastValidation == null)
                return LicenseStatus.Active;
            return LicenseStatus.Expired;
        }

        if (State.TrialMovesRemaining > 0)
            return LicenseStatus.Trial;

        return LicenseStatus.TrialExpired;
    }
}

internal enum LicenseStatus
{
    Trial,
    TrialExpired,
    Active,
    Expired
}
