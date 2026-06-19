using System;
using System.Text.Json;
using System.Text.Json.Serialization;
using PrsMon.Core.Measurements;
using PrsMon.Infrastructure.Sync;
using Xunit;

namespace PrsMon.Core.Tests.Sync;

public sealed class WifiSyncPayloadTests
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() }
    };

    [Fact]
    public void ReadingSyncPayload_RoundTrips_WithCamelCaseJson()
    {
        var measuredAt = DateTimeOffset.Parse("2026-06-15T07:30:00+03:00");
        var payload = new ReadingSyncPayload(
            Guid.Parse("2f6cf3a3-5668-4c11-9473-d35d067b07ab"),
            124,
            82,
            68,
            measuredAt,
            MeasurementPeriod.Morning,
            0.91,
            "photo.jpg",
            "abc123",
            "ZmFrZS1qcGc=",
            "phone-1");

        var json = JsonSerializer.Serialize(payload, JsonOptions);
        var roundTrip = JsonSerializer.Deserialize<ReadingSyncPayload>(json, JsonOptions);

        Assert.Contains("\"systolic\":124", json, StringComparison.Ordinal);
        Assert.Contains("\"period\":\"Morning\"", json, StringComparison.Ordinal);
        Assert.Equal(payload, roundTrip);
    }

    [Fact]
    public void ReadingSyncPayload_ToReading_UsesArchivedPhotoIdWhenProvided()
    {
        var payload = new ReadingSyncPayload(
            Guid.NewGuid(),
            130,
            84,
            null,
            DateTimeOffset.Parse("2026-06-15T20:15:00+03:00"),
            MeasurementPeriod.Evening,
            0.82,
            "mobile-photo.jpg",
            null,
            null,
            "phone-1");

        var reading = payload.ToReading("desktop-photo.jpg");

        Assert.Equal(130, reading.Systolic);
        Assert.Equal(84, reading.Diastolic);
        Assert.Null(reading.Pulse);
        Assert.Equal(MeasurementPeriod.Evening, reading.Period);
        Assert.Equal("desktop-photo.jpg", reading.SourcePhotoId);
        Assert.Equal(0.82, reading.Confidence);
    }

    [Fact]
    public void PairingRequest_RoundTrips()
    {
        var request = new WifiPairingRequest("secret-key", "android-id", "Pixel");

        var json = JsonSerializer.Serialize(request, JsonOptions);
        var roundTrip = JsonSerializer.Deserialize<WifiPairingRequest>(json, JsonOptions);

        Assert.Contains("\"deviceName\":\"Pixel\"", json, StringComparison.Ordinal);
        Assert.Equal(request, roundTrip);
    }

    [Fact]
    public void PairingResponse_RoundTrips_WithHiddenDeviceToken()
    {
        var response = new WifiPairingResponse(true, "Accepted", "hidden-device-token");

        var json = JsonSerializer.Serialize(response, JsonOptions);
        var roundTrip = JsonSerializer.Deserialize<WifiPairingResponse>(json, JsonOptions);

        Assert.Contains("\"syncKey\":\"hidden-device-token\"", json, StringComparison.Ordinal);
        Assert.Equal(response, roundTrip);
    }

    [Fact]
    public void WifiSyncRequest_RoundTrips_WithTokenAndDevicePayload()
    {
        var payload = new ReadingSyncPayload(
            Guid.Parse("c7af45ad-99bc-4777-9fc1-b979da13a9bb"),
            133,
            93,
            88,
            DateTimeOffset.Parse("2026-06-18T21:55:00+03:00"),
            MeasurementPeriod.Evening,
            0.9,
            "photo.jpg",
            "sha",
            "ZmFrZQ==",
            "android-id");
        var request = new WifiSyncRequest("hidden-device-token", payload);

        var json = JsonSerializer.Serialize(request, JsonOptions);
        var roundTrip = JsonSerializer.Deserialize<WifiSyncRequest>(json, JsonOptions);

        Assert.Contains("\"key\":\"hidden-device-token\"", json, StringComparison.Ordinal);
        Assert.Contains("\"deviceId\":\"android-id\"", json, StringComparison.Ordinal);
        Assert.Equal(request, roundTrip);
    }

    [Fact]
    public void WifiStatusRequest_RoundTrips_WithOptionalTrustedToken()
    {
        var request = new WifiStatusRequest("hidden-device-token", "android-id");

        var json = JsonSerializer.Serialize(request, JsonOptions);
        var roundTrip = JsonSerializer.Deserialize<WifiStatusRequest>(json, JsonOptions);

        Assert.Contains("\"key\":\"hidden-device-token\"", json, StringComparison.Ordinal);
        Assert.Contains("\"deviceId\":\"android-id\"", json, StringComparison.Ordinal);
        Assert.Equal(request, roundTrip);
    }

    [Fact]
    public void WifiStatusResponse_RoundTrips_WithPairingStateAndEndpoint()
    {
        var response = new WifiStatusResponse(
            Available: true,
            Paired: true,
            DeviceName: "Home-PC",
            Message: "Trusted desktop is ready.",
            SyncEndpoint: "http://192.168.1.12:53981/sync");

        var json = JsonSerializer.Serialize(response, JsonOptions);
        var roundTrip = JsonSerializer.Deserialize<WifiStatusResponse>(json, JsonOptions);

        Assert.Contains("\"available\":true", json, StringComparison.Ordinal);
        Assert.Contains("\"paired\":true", json, StringComparison.Ordinal);
        Assert.Contains("\"syncEndpoint\":\"http://192.168.1.12:53981/sync\"", json, StringComparison.Ordinal);
        Assert.Equal(response, roundTrip);
    }
}
