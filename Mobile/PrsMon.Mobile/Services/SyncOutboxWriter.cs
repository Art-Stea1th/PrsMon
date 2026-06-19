using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using PrsMon.Core.Measurements;
using PrsMon.Infrastructure.Sync;

namespace PrsMon.Mobile.Services;

public sealed class SyncOutboxWriter
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public async Task<string> SaveAsync(PressureReading reading, string sourcePhotoPath, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(reading);
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePhotoPath);

        var outboxDir = OutboxPaths.GetOutboxDirectory();
        Directory.CreateDirectory(outboxDir);

        var readingId = Guid.NewGuid();
        await SavePayloadAsync(readingId, reading, sourcePhotoPath, outboxDir, cancellationToken);

        return outboxDir;
    }

    public async Task<IReadOnlyList<PendingSyncItem>> ListPendingAsync(CancellationToken cancellationToken = default)
    {
        var outboxDir = OutboxPaths.GetOutboxDirectory();
        if (!Directory.Exists(outboxDir))
        {
            return [];
        }

        var pending = new List<PendingSyncItem>();
        foreach (var jsonPath in Directory.GetFiles(outboxDir, "reading_*.json").OrderBy(File.GetCreationTimeUtc))
        {
            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                await using var stream = File.OpenRead(jsonPath);
                var payload = await JsonSerializer.DeserializeAsync<ReadingSyncPayload>(stream, JsonOptions, cancellationToken);
                if (payload is null)
                {
                    continue;
                }

                var photoPath = string.IsNullOrWhiteSpace(payload.PhotoFileName)
                    ? null
                    : Path.Combine(outboxDir, payload.PhotoFileName);
                pending.Add(new PendingSyncItem(payload, jsonPath, photoPath));
            }
            catch
            {
                // Leave malformed files in place for manual inspection.
            }
        }

        return pending;
    }

    public void DeletePending(PendingSyncItem item)
    {
        ArgumentNullException.ThrowIfNull(item);

        if (File.Exists(item.JsonPath))
        {
            File.Delete(item.JsonPath);
        }

        if (!string.IsNullOrWhiteSpace(item.PhotoPath) && File.Exists(item.PhotoPath))
        {
            File.Delete(item.PhotoPath);
        }
    }

    public async Task<PendingSyncItem> SaveAndGetPendingAsync(
        PressureReading reading,
        string sourcePhotoPath,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(reading);
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePhotoPath);

        var outboxDir = OutboxPaths.GetOutboxDirectory();
        Directory.CreateDirectory(outboxDir);

        var readingId = Guid.NewGuid();
        var payload = await SavePayloadAsync(readingId, reading, sourcePhotoPath, outboxDir, cancellationToken);
        return new PendingSyncItem(
            payload,
            Path.Combine(outboxDir, $"reading_{readingId:N}.json"),
            Path.Combine(outboxDir, payload.PhotoFileName!));
    }

    public async Task SaveStoredAsync(MobileStoredMeasurement storedMeasurement, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(storedMeasurement);

        var outboxDir = OutboxPaths.GetOutboxDirectory();
        Directory.CreateDirectory(outboxDir);

        var jsonPath = Path.Combine(outboxDir, $"reading_{storedMeasurement.Id:N}.json");
        var photoFileName = $"photo_{storedMeasurement.Id:N}{Path.GetExtension(storedMeasurement.PhotoPath)}";
        if (string.IsNullOrWhiteSpace(Path.GetExtension(photoFileName)))
        {
            photoFileName = $"photo_{storedMeasurement.Id:N}.jpg";
        }

        var targetPhotoPath = Path.Combine(outboxDir, photoFileName);
        if (!File.Exists(targetPhotoPath))
        {
            await CopyPhotoAsync(storedMeasurement.PhotoPath, targetPhotoPath, cancellationToken);
        }

        if (File.Exists(jsonPath))
        {
            return;
        }

        var payload = new ReadingSyncPayload(
            storedMeasurement.Id,
            storedMeasurement.Reading.Systolic,
            storedMeasurement.Reading.Diastolic,
            storedMeasurement.Reading.Pulse,
            storedMeasurement.Reading.MeasuredAt,
            storedMeasurement.Reading.Period,
            storedMeasurement.Reading.Confidence,
            photoFileName,
            storedMeasurement.PhotoSha256,
            PhotoBase64: null,
            OutboxPaths.GetDeviceId());

        await using var jsonStream = File.Create(jsonPath);
        await JsonSerializer.SerializeAsync(jsonStream, payload, JsonOptions, cancellationToken);
    }

    private static async Task<ReadingSyncPayload> SavePayloadAsync(
        Guid readingId,
        PressureReading reading,
        string sourcePhotoPath,
        string outboxDir,
        CancellationToken cancellationToken)
    {
        var photoFileName = $"photo_{readingId:N}.jpg";
        var jsonFileName = $"reading_{readingId:N}.json";
        var targetPhotoPath = Path.Combine(outboxDir, photoFileName);

        await CopyPhotoAsync(sourcePhotoPath, targetPhotoPath, cancellationToken);
        var sha256 = ComputeSha256(targetPhotoPath);

        var payload = new ReadingSyncPayload(
            readingId,
            reading.Systolic,
            reading.Diastolic,
            reading.Pulse,
            reading.MeasuredAt,
            reading.Period,
            reading.Confidence,
            photoFileName,
            sha256,
            PhotoBase64: null,
            OutboxPaths.GetDeviceId());

        var jsonPath = Path.Combine(outboxDir, jsonFileName);
        await using var jsonStream = File.Create(jsonPath);
        await JsonSerializer.SerializeAsync(jsonStream, payload, JsonOptions, cancellationToken);

        return payload;
    }

    public int CountPendingFiles()
    {
        var outboxDir = OutboxPaths.GetOutboxDirectory();
        if (!Directory.Exists(outboxDir))
        {
            return 0;
        }

        return Directory.GetFiles(outboxDir, "reading_*.json").Length;
    }

    private static async Task CopyPhotoAsync(string sourcePath, string targetPath, CancellationToken cancellationToken)
    {
        await using var source = File.OpenRead(sourcePath);
        await using var target = File.Create(targetPath);
        await source.CopyToAsync(target, cancellationToken);
    }

    public static string ComputeSha256(string filePath)
    {
        using var stream = File.OpenRead(filePath);
        var hash = SHA256.HashData(stream);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }
}

public sealed record PendingSyncItem(
    ReadingSyncPayload Payload,
    string JsonPath,
    string? PhotoPath);
