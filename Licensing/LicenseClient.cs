using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AppMover.Licensing;

internal sealed class LicenseClient
{
    private const string BaseUrl = "https://api.lemonsqueezy.com/v1/licenses";

    private static readonly HttpClient Http = new()
    {
        Timeout = TimeSpan.FromSeconds(15)
    };

    public async Task<ActivationResult> ActivateAsync(string licenseKey, string instanceName)
    {
        var payload = new { license_key = licenseKey, instance_name = instanceName };
        var body = await PostAsync("/activate", payload);

        if (body == null)
            return new ActivationResult { Success = false, Error = "OFFLINE" };

        if (body.Activated)
        {
            return new ActivationResult
            {
                Success = true,
                InstanceId = body.Instance?.Id,
                ActivatedMachines = body.LicenseKey?.ActivationsCount ?? 0,
                MaxMachines = body.LicenseKey?.ActivationLimit ?? 3
            };
        }

        return new ActivationResult { Success = false, Error = body.Error ?? "Activation failed." };
    }

    public async Task<ActivationResult> ValidateAsync(string licenseKey, string instanceId)
    {
        var payload = new { license_key = licenseKey, instance_id = instanceId };
        var body = await PostAsync("/validate", payload);

        if (body == null)
            return new ActivationResult { Success = false, Error = "OFFLINE" };

        if (body.Valid)
            return new ActivationResult { Success = true };

        return new ActivationResult { Success = false, Error = body.Error ?? "License invalid." };
    }

    public async Task<ActivationResult> DeactivateAsync(string licenseKey, string instanceId)
    {
        var payload = new { license_key = licenseKey, instance_id = instanceId };
        var body = await PostAsync("/deactivate", payload);

        if (body == null)
            return new ActivationResult { Success = false, Error = "OFFLINE" };

        if (body.Deactivated)
            return new ActivationResult { Success = true };

        return new ActivationResult { Success = false, Error = body.Error ?? "Deactivation failed." };
    }

    private async Task<LemonSqueezyResponse?> PostAsync(string endpoint, object payload)
    {
        try
        {
            var json = JsonSerializer.Serialize(payload);
            using var request = new HttpRequestMessage(HttpMethod.Post, BaseUrl + endpoint)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            };
            request.Headers.Add("Accept", "application/json");

            using var response = await Http.SendAsync(request);
            var responseBody = await response.Content.ReadAsStringAsync();

            return JsonSerializer.Deserialize<LemonSqueezyResponse>(responseBody);
        }
        catch (HttpRequestException)
        {
            return null;
        }
        catch (TaskCanceledException)
        {
            return null;
        }
    }
}

internal sealed class ActivationResult
{
    public bool Success { get; set; }
    public string? Error { get; set; }
    public string? InstanceId { get; set; }
    public int ActivatedMachines { get; set; }
    public int MaxMachines { get; set; }
}

internal sealed class LemonSqueezyResponse
{
    [JsonPropertyName("activated")]
    public bool Activated { get; set; }

    [JsonPropertyName("deactivated")]
    public bool Deactivated { get; set; }

    [JsonPropertyName("valid")]
    public bool Valid { get; set; }

    [JsonPropertyName("error")]
    public string? Error { get; set; }

    [JsonPropertyName("instance")]
    public LsInstance? Instance { get; set; }

    [JsonPropertyName("license_key")]
    public LsLicenseKey? LicenseKey { get; set; }
}

internal sealed class LsInstance
{
    [JsonPropertyName("id")]
    public string? Id { get; set; }
}

internal sealed class LsLicenseKey
{
    [JsonPropertyName("activation_limit")]
    public int ActivationLimit { get; set; }

    [JsonPropertyName("activations_count")]
    public int ActivationsCount { get; set; }

    [JsonPropertyName("status")]
    public string? Status { get; set; }
}
