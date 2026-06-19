using System.Text.Json.Serialization;
using PrsMon.Core.Measurements;

namespace PrsMon.Infrastructure.Sync;

public sealed record SyncEnvelope(
    string DeviceId,
    PressureReading Reading,
    string? PhotoSha256,
    DateTimeOffset CreatedAt);

public sealed record ReadingSyncPayload(
    Guid Id,
    int Systolic,
    int Diastolic,
    int? Pulse,
    DateTimeOffset MeasuredAt,
    MeasurementPeriod Period,
    double Confidence,
    string? PhotoFileName,
    string? PhotoSha256,
    string? PhotoBase64,
    string DeviceId)
{
    public PressureReading ToReading(string? sourcePhotoId = null) =>
        new(
            Systolic,
            Diastolic,
            Pulse,
            MeasuredAt,
            Period,
            sourcePhotoId ?? PhotoFileName,
            Confidence);
}

public sealed record WifiSyncRequest(
    string Key,
    ReadingSyncPayload Payload);

public sealed record WifiSyncResponse(
    bool Accepted,
    bool Saved,
    string Message);

public sealed record WifiPairingRequest(
    string Key,
    string DeviceId,
    string DeviceName);

public sealed record WifiPairingResponse(
    bool Accepted,
    string Message,
    string? SyncKey = null);

public sealed record WifiStatusRequest(
    string? Key,
    string? DeviceId);

public sealed record WifiStatusResponse(
    bool Available,
    bool Paired,
    string DeviceName,
    string Message,
    string? SyncEndpoint = null);

[JsonSerializable(typeof(ReadingSyncPayload))]
[JsonSerializable(typeof(WifiSyncRequest))]
[JsonSerializable(typeof(WifiSyncResponse))]
[JsonSerializable(typeof(WifiPairingRequest))]
[JsonSerializable(typeof(WifiPairingResponse))]
[JsonSerializable(typeof(WifiStatusRequest))]
[JsonSerializable(typeof(WifiStatusResponse))]
public sealed partial class SyncJsonContext : JsonSerializerContext;
