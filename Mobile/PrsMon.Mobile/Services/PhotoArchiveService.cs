using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using PrsMon.Core.Measurements;

namespace PrsMon.Mobile.Services;

public sealed class PhotoArchiveService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public string ArchiveDirectory => Path.Combine(FileSystem.AppDataDirectory, "PrsMonCaptures");

    public async Task<ArchivedCapture> SaveAsync(
        string sourcePhotoPath,
        PressureReading? reading,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePhotoPath);
        Directory.CreateDirectory(ArchiveDirectory);

        var captureId = Guid.NewGuid();
        var capturedAt = DateTimeOffset.UtcNow;
        var archiveDir = ArchiveDirectory;
        Directory.CreateDirectory(archiveDir);

        string targetPhotoPath;
        string photoFileName;

        if (string.Equals(Path.GetDirectoryName(Path.GetFullPath(sourcePhotoPath)), Path.GetFullPath(archiveDir), StringComparison.OrdinalIgnoreCase))
        {
            targetPhotoPath = sourcePhotoPath;
            photoFileName = Path.GetFileName(sourcePhotoPath);
        }
        else
        {
            photoFileName = $"{captureId:N}.jpg";
            targetPhotoPath = Path.Combine(archiveDir, photoFileName);
            await CopyPhotoAsync(sourcePhotoPath, targetPhotoPath, cancellationToken);
        }

        var metaFileName = $"{captureId:N}.json";

        var metadata = new ArchivedCaptureMetadata
        {
            Id = captureId,
            PhotoFileName = photoFileName,
            CapturedAt = capturedAt,
            Systolic = reading?.Systolic,
            Diastolic = reading?.Diastolic,
            Pulse = reading?.Pulse,
            Confidence = reading?.Confidence
        };

        var metaPath = Path.Combine(ArchiveDirectory, metaFileName);
        await using var metaStream = File.Create(metaPath);
        await JsonSerializer.SerializeAsync(metaStream, metadata, JsonOptions, cancellationToken);

        return ToArchivedCapture(metadata, targetPhotoPath);
    }

    public IReadOnlyList<ArchivedCapture> ListCaptures()
    {
        if (!Directory.Exists(ArchiveDirectory))
        {
            return [];
        }

        return Directory.GetFiles(ArchiveDirectory, "*.json")
            .Select(ReadMetadata)
            .Where(metadata => metadata is not null)
            .Select(metadata => ToArchivedCapture(metadata!, Path.Combine(ArchiveDirectory, metadata!.PhotoFileName)))
            .Where(capture => File.Exists(capture.PhotoPath))
            .OrderByDescending(capture => capture.CapturedAt)
            .ToArray();
    }

    public bool Delete(Guid captureId)
    {
        var metadataPath = Path.Combine(ArchiveDirectory, $"{captureId:N}.json");
        if (!File.Exists(metadataPath))
        {
            return false;
        }

        var metadata = ReadMetadata(metadataPath);
        if (metadata is not null)
        {
            var photoPath = Path.Combine(ArchiveDirectory, metadata.PhotoFileName);
            if (File.Exists(photoPath))
            {
                File.Delete(photoPath);
            }
        }

        File.Delete(metadataPath);
        return true;
    }

    private static ArchivedCaptureMetadata? ReadMetadata(string metadataPath)
    {
        try
        {
            var json = File.ReadAllText(metadataPath);
            return JsonSerializer.Deserialize<ArchivedCaptureMetadata>(json, JsonOptions);
        }
        catch
        {
            return null;
        }
    }

    private static ArchivedCapture ToArchivedCapture(ArchivedCaptureMetadata metadata, string photoPath) =>
        new(
            metadata.Id,
            photoPath,
            metadata.CapturedAt,
            metadata.Systolic,
            metadata.Diastolic,
            metadata.Pulse,
            metadata.Confidence);

    private static async Task CopyPhotoAsync(string sourcePath, string targetPath, CancellationToken cancellationToken)
    {
        await using var source = File.OpenRead(sourcePath);
        await using var target = File.Create(targetPath);
        await source.CopyToAsync(target, cancellationToken);
    }

    private sealed class ArchivedCaptureMetadata
    {
        public Guid Id { get; set; }
        public string PhotoFileName { get; set; } = string.Empty;
        public DateTimeOffset CapturedAt { get; set; }
        public int? Systolic { get; set; }
        public int? Diastolic { get; set; }
        public int? Pulse { get; set; }
        public double? Confidence { get; set; }
    }
}

public sealed record ArchivedCapture(
    Guid Id,
    string PhotoPath,
    DateTimeOffset CapturedAt,
    int? Systolic,
    int? Diastolic,
    int? Pulse,
    double? Confidence,
    string? SyncStatusText = null)
{
    public string Title =>
        Systolic is not null && Diastolic is not null
            ? $"{Systolic}/{Diastolic}{(Pulse is not null ? $", {Pulse}" : string.Empty)}"
            : AppLanguageService.Text("No reading yet", "Измерения ещё нет");

    public string DisplaySyncStatusText =>
        SyncStatusText ?? AppLanguageService.Text("Archived on phone", "Архивировано на телефоне");

    public string Subtitle =>
        CapturedAt.ToLocalTime().ToString("dd MMM yyyy HH:mm", CultureInfo.CurrentCulture);
};
