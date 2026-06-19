using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using PrsMon.Core.Measurements;
using PrsMon.Infrastructure.Sync;

namespace PrsMon.Mobile.Services;

public sealed class MobileWifiSyncClient
{
    public const int DefaultSyncPort = 53981;

    private const string EndpointPreferenceKey = "desktop_sync_endpoint";
    private const string KnownEndpointsPreferenceKey = "desktop_sync_known_endpoints";
    private const string SyncKeyPreferenceKey = "desktop_sync_key";
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(4);
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly HttpClient _httpClient;

    public MobileWifiSyncClient()
        : this(new HttpClient { Timeout = RequestTimeout })
    {
    }

    private MobileWifiSyncClient(HttpClient httpClient)
    {
        _httpClient = httpClient;
    }

    public bool IsConfigured =>
        TryNormalizeEndpoint(GetEndpoint(), out _)
        && !string.IsNullOrWhiteSpace(GetSyncKey());

    public static string GetEndpoint() =>
        Preferences.Default.Get(EndpointPreferenceKey, string.Empty);

    public static string GetSyncKey() =>
        Preferences.Default.Get(SyncKeyPreferenceKey, string.Empty);

    public static void SaveSettings(string endpoint, string syncKey)
    {
        var normalized = NormalizeEndpoint(endpoint);
        Preferences.Default.Set(EndpointPreferenceKey, normalized);
        Preferences.Default.Set(SyncKeyPreferenceKey, syncKey.Trim());
        RememberEndpoint(normalized);
    }

    public static IReadOnlyList<string> GetKnownEndpoints()
    {
        var values = Preferences.Default.Get(KnownEndpointsPreferenceKey, string.Empty)
            .Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(endpoint => TryNormalizeEndpoint(endpoint, out _))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        return values;
    }

    public static void RememberEndpoint(string endpoint)
    {
        if (!TryNormalizeEndpoint(endpoint, out var normalized))
        {
            return;
        }

        var endpoints = new[] { normalized }
            .Concat(GetKnownEndpoints())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(8);
        Preferences.Default.Set(KnownEndpointsPreferenceKey, string.Join('|', endpoints));
    }

    public static string NormalizeEndpoint(string endpoint)
    {
        if (TryNormalizeEndpoint(endpoint, out var normalized))
        {
            return normalized;
        }

        throw new ArgumentException("Enter a desktop IP or endpoint, for example 192.168.1.12 or http://192.168.1.12:53981/sync.", nameof(endpoint));
    }

    public static bool TryNormalizeEndpoint(string? endpoint, out string normalized)
    {
        normalized = string.Empty;
        if (string.IsNullOrWhiteSpace(endpoint))
        {
            return false;
        }

        var value = endpoint.Trim();
        if (!value.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            && !value.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            value = $"http://{value}";
        }

        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri)
            || string.IsNullOrWhiteSpace(uri.Host))
        {
            return false;
        }

        var builder = new UriBuilder(uri)
        {
            Scheme = uri.Scheme,
            Port = uri.IsDefaultPort ? DefaultSyncPort : uri.Port,
            Path = "/sync",
            Query = string.Empty,
            Fragment = string.Empty
        };
        normalized = builder.Uri.ToString();
        return true;
    }

    public async Task<WifiPairingResponse> PairAsync(
        string endpoint,
        string syncKey,
        CancellationToken cancellationToken = default)
    {
        if (!TryNormalizeEndpoint(endpoint, out var normalizedEndpoint))
        {
            return new WifiPairingResponse(false, "Bad desktop endpoint. Use the found desktop or enter an IP like 192.168.1.12.");
        }

        try
        {
            var request = new WifiPairingRequest(
                syncKey.Trim(),
                OutboxPaths.GetDeviceId(),
                DeviceInfo.Current.Name);
            using var response = await _httpClient.PostAsJsonAsync(
                GetPairingEndpoint(normalizedEndpoint),
                request,
                JsonOptions,
                cancellationToken);
            var pairingResponse = await response.Content.ReadFromJsonAsync<WifiPairingResponse>(JsonOptions, cancellationToken);
            if (pairingResponse?.Accepted == true)
            {
                RememberEndpoint(normalizedEndpoint);
            }

            return pairingResponse ?? new WifiPairingResponse(false, "Desktop returned an empty pairing response.");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or OperationCanceledException)
        {
            return new WifiPairingResponse(false, $"Connection failure: {ex.Message}");
        }
    }

    public async Task<WifiSyncResponse> SendReadingAsync(
        PressureReading reading,
        string sourcePhotoPath,
        CancellationToken cancellationToken = default)
    {
        var payload = await CreatePayloadAsync(Guid.NewGuid(), reading, sourcePhotoPath, cancellationToken);
        return await SendPayloadAsync(payload, cancellationToken);
    }

    public async Task<WifiStatusResponse> GetStatusAsync(string endpoint, CancellationToken cancellationToken = default)
    {
        if (!TryNormalizeEndpoint(endpoint, out var normalizedEndpoint))
        {
            return new WifiStatusResponse(false, false, string.Empty, "Bad desktop endpoint.");
        }

        try
        {
            var request = new WifiStatusRequest(GetSyncKey(), OutboxPaths.GetDeviceId());
            using var response = await _httpClient.PostAsJsonAsync(
                GetStatusEndpoint(normalizedEndpoint),
                request,
                JsonOptions,
                cancellationToken);
            var status = await response.Content.ReadFromJsonAsync<WifiStatusResponse>(JsonOptions, cancellationToken);
            if (status?.Available == true)
            {
                RememberEndpoint(normalizedEndpoint);
            }

            return status ?? new WifiStatusResponse(false, false, string.Empty, "Desktop returned an empty status response.");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or OperationCanceledException)
        {
            return new WifiStatusResponse(false, false, string.Empty, ex.Message);
        }
    }

    public async Task<bool> TryRefreshTrustedEndpointAsync(CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(GetSyncKey()))
        {
            return false;
        }

        var discovered = await new DesktopDiscoveryClient().DiscoverAsync(cancellationToken);
        var candidates = new[] { discovered?.Endpoint, GetEndpoint() }
            .Where(endpoint => !string.IsNullOrWhiteSpace(endpoint))
            .Concat(GetKnownEndpoints())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        foreach (var endpoint in candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var status = await GetStatusAsync(endpoint!, cancellationToken);
            if (status.Available && status.Paired && TryNormalizeEndpoint(endpoint, out var normalized))
            {
                SaveSettings(normalized, GetSyncKey());
                return true;
            }
        }

        return false;
    }

    public async Task<WifiSyncResponse> SendStoredAsync(
        MobileStoredMeasurement storedMeasurement,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(storedMeasurement);

        var payload = await CreatePayloadAsync(
            storedMeasurement.Id,
            storedMeasurement.Reading,
            storedMeasurement.PhotoPath,
            cancellationToken);
        return await SendPayloadAsync(payload, cancellationToken);
    }

    public async Task<WifiSyncResponse> SendPendingAsync(
        PendingSyncItem item,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(item);

        var payload = item.Payload;
        if (!string.IsNullOrWhiteSpace(item.PhotoPath) && File.Exists(item.PhotoPath))
        {
            var photoBytes = await File.ReadAllBytesAsync(item.PhotoPath, cancellationToken);
            payload = payload with
            {
                PhotoBase64 = Convert.ToBase64String(photoBytes),
                PhotoSha256 = ComputeSha256(photoBytes)
            };
        }

        return await SendPayloadAsync(payload, cancellationToken);
    }

    private async Task<WifiSyncResponse> SendPayloadAsync(
        ReadingSyncPayload payload,
        CancellationToken cancellationToken)
    {
        if (!IsConfigured)
        {
            return new WifiSyncResponse(false, false, "Desktop sync is not configured.");
        }

        try
        {
            var request = new WifiSyncRequest(GetSyncKey(), payload);
            using var response = await _httpClient.PostAsJsonAsync(
                NormalizeEndpoint(GetEndpoint()),
                request,
                JsonOptions,
                cancellationToken);
            var syncResponse = await response.Content.ReadFromJsonAsync<WifiSyncResponse>(JsonOptions, cancellationToken);
            return syncResponse ?? new WifiSyncResponse(false, false, "Desktop returned an empty response.");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or OperationCanceledException)
        {
            return new WifiSyncResponse(false, false, ex.Message);
        }
    }

    private static async Task<ReadingSyncPayload> CreatePayloadAsync(
        Guid id,
        PressureReading reading,
        string sourcePhotoPath,
        CancellationToken cancellationToken)
    {
        var photoBytes = await File.ReadAllBytesAsync(sourcePhotoPath, cancellationToken);
        return new ReadingSyncPayload(
            id,
            reading.Systolic,
            reading.Diastolic,
            reading.Pulse,
            reading.MeasuredAt,
            reading.Period,
            reading.Confidence,
            Path.GetFileName(sourcePhotoPath),
            ComputeSha256(photoBytes),
            Convert.ToBase64String(photoBytes),
            OutboxPaths.GetDeviceId());
    }

    private static string ComputeSha256(byte[] bytes)
    {
        var hash = SHA256.HashData(bytes);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static string GetPairingEndpoint(string endpoint)
    {
        var builder = new UriBuilder(endpoint.Trim());
        builder.Path = "/pair";
        builder.Query = string.Empty;
        builder.Fragment = string.Empty;
        return builder.Uri.ToString();
    }

    private static string GetStatusEndpoint(string endpoint)
    {
        var builder = new UriBuilder(endpoint.Trim());
        builder.Path = "/status";
        builder.Query = string.Empty;
        builder.Fragment = string.Empty;
        return builder.Uri.ToString();
    }
}
