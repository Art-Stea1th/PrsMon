using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using PrsMon.Core.Measurements;
using PrsMon.Infrastructure.Storage;

namespace PrsMon.Infrastructure.Sync;

public sealed class ReadingImportedEventArgs : EventArgs
{
    public PressureReading Reading { get; }

    public ReadingImportedEventArgs(PressureReading reading)
    {
        Reading = reading;
    }
}

public sealed class PendingReadingsDetectedEventArgs : EventArgs
{
    public int Count { get; }

    public PendingReadingsDetectedEventArgs(int count)
    {
        Count = count;
    }
}

public sealed class FileInboxWatcher : IDisposable
{
    private readonly string _inboxPath;
    private readonly string _archivePath;
    private readonly IMeasurementRepository _repository;
    private readonly FileSystemWatcher _watcher;
    private readonly SynchronizationContext? _syncContext;

    public event EventHandler<ReadingImportedEventArgs>? ReadingImported;
    public event EventHandler<PendingReadingsDetectedEventArgs>? PendingReadingsDetected;

    public FileInboxWatcher(
        string inboxPath,
        string archivePath,
        IMeasurementRepository repository)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(inboxPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(archivePath);
        ArgumentNullException.ThrowIfNull(repository);

        _inboxPath = inboxPath;
        _archivePath = archivePath;
        _repository = repository;
        _syncContext = SynchronizationContext.Current;

        // Ensure directories exist
        Directory.CreateDirectory(_inboxPath);
        Directory.CreateDirectory(_archivePath);

        _watcher = new FileSystemWatcher(_inboxPath, "*.json")
        {
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite,
            EnableRaisingEvents = false
        };

        _watcher.Created += OnFileCreated;
    }

    public void Start()
    {
        _watcher.EnableRaisingEvents = true;
        NotifyIfPendingReadingsExist();
    }

    public void Stop()
    {
        _watcher.EnableRaisingEvents = false;
    }

    private void OnFileCreated(object sender, FileSystemEventArgs e)
    {
        if (!Path.GetFileName(e.FullPath).StartsWith("reading_", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        NotifyIfPendingReadingsExist();
    }

    public int CountPendingReadings()
    {
        if (!Directory.Exists(_inboxPath))
        {
            return 0;
        }

        return Directory.GetFiles(_inboxPath, "reading_*.json").Length;
    }

    public async Task<int> ImportPendingAsync(CancellationToken cancellationToken = default)
    {
        if (!Directory.Exists(_inboxPath))
        {
            return 0;
        }

        var files = Directory.GetFiles(_inboxPath, "reading_*.json")
            .OrderBy(File.GetCreationTimeUtc)
            .ToArray();

        var imported = 0;
        foreach (var jsonPath in files)
        {
            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                await ProcessInboxFileWithRetryAsync(jsonPath);
                imported++;
            }
            catch (FileNotFoundException)
            {
                // Sync tools may move/delete files while we are processing a batch.
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Error processing inbox file {jsonPath}: {ex.Message}");
            }
        }

        return imported;
    }

    private async Task ProcessInboxFileWithRetryAsync(string jsonPath)
    {
        const int maxRetries = 5;
        const int delayMs = 500;

        for (int i = 0; i < maxRetries; i++)
        {
            try
            {
                // Try to open the file to verify it's no longer locked by the sync tool
                using (var stream = File.Open(jsonPath, FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    // If we successfully opened it, process it and exit
                    await ProcessInboxFileStreamAsync(stream, jsonPath);
                    return;
                }
            }
            catch (IOException) when (i < maxRetries - 1)
            {
                // File is probably locked by the sync tool, wait and retry
                await Task.Delay(delayMs);
            }
        }

        throw new IOException($"Could not access file {jsonPath} after {maxRetries} retries. It might be locked by another process.");
    }

    private async Task ProcessInboxFileStreamAsync(FileStream stream, string jsonPath)
    {
        var dto = await JsonSerializer.DeserializeAsync<ReadingSyncDto>(stream);
        stream.Close(); // Close early to allow deletion later

        if (dto == null)
        {
            File.Delete(jsonPath);
            return;
        }

        string? archivedPhotoId = null;

        if (!string.IsNullOrWhiteSpace(dto.PhotoFileName))
        {
            var sourcePhotoPath = Path.Combine(_inboxPath, dto.PhotoFileName);
            if (File.Exists(sourcePhotoPath))
            {
                var extension = Path.GetExtension(dto.PhotoFileName);
                archivedPhotoId = $"{Guid.NewGuid():N}{extension}";
                var targetPhotoPath = Path.Combine(_archivePath, archivedPhotoId);

                // Wait slightly for the photo file to be unlocked if needed
                await WaitForFileUnlockAsync(sourcePhotoPath);

                // Archive the photo
                File.Copy(sourcePhotoPath, targetPhotoPath, overwrite: true);
                File.Delete(sourcePhotoPath);
            }
        }

        var reading = new PressureReading(
            dto.Systolic,
            dto.Diastolic,
            dto.Pulse,
            dto.MeasuredAt,
            dto.Period,
            archivedPhotoId,
            dto.Confidence);

        // Save reading to SQLite database
        await _repository.SaveAsync(reading, CancellationToken.None);

        // Delete the parsed JSON file from inbox
        if (File.Exists(jsonPath))
        {
            File.Delete(jsonPath);
        }

        // Notify subscribers (on the original SynchronizationContext if possible)
        RaiseReadingImported(reading);
    }

    private static async Task WaitForFileUnlockAsync(string filePath)
    {
        for (int i = 0; i < 5; i++)
        {
            try
            {
                using var fs = File.Open(filePath, FileMode.Open, FileAccess.Read, FileShare.None);
                return;
            }
            catch (IOException)
            {
                await Task.Delay(500);
            }
        }
    }

    private void RaiseReadingImported(PressureReading reading)
    {
        var handler = ReadingImported;
        if (handler == null) return;

        var args = new ReadingImportedEventArgs(reading);

        if (_syncContext != null)
        {
            _syncContext.Post(_ => handler(this, args), null);
        }
        else
        {
            handler(this, args);
        }
    }

    private void NotifyIfPendingReadingsExist()
    {
        var count = CountPendingReadings();
        if (count <= 0)
        {
            return;
        }

        RaisePendingReadingsDetected(count);
    }

    private void RaisePendingReadingsDetected(int count)
    {
        var handler = PendingReadingsDetected;
        if (handler == null) return;

        var args = new PendingReadingsDetectedEventArgs(count);

        if (_syncContext != null)
        {
            _syncContext.Post(_ => handler(this, args), null);
        }
        else
        {
            handler(this, args);
        }
    }

    public void Dispose()
    {
        _watcher.Created -= OnFileCreated;
        _watcher.Dispose();
    }

    // Helper DTO for deserialization
    private sealed class ReadingSyncDto
    {
        [JsonPropertyName("id")]
        public Guid Id { get; set; }

        [JsonPropertyName("systolic")]
        public int Systolic { get; set; }

        [JsonPropertyName("diastolic")]
        public int Diastolic { get; set; }

        [JsonPropertyName("pulse")]
        public int? Pulse { get; set; }

        [JsonPropertyName("measuredAt")]
        public DateTimeOffset MeasuredAt { get; set; }

        [JsonPropertyName("period")]
        [JsonConverter(typeof(JsonStringEnumConverter))]
        public MeasurementPeriod Period { get; set; }

        [JsonPropertyName("confidence")]
        public double Confidence { get; set; }

        [JsonPropertyName("photoFileName")]
        public string? PhotoFileName { get; set; }

        [JsonPropertyName("deviceId")]
        public string? DeviceId { get; set; }
    }
}
