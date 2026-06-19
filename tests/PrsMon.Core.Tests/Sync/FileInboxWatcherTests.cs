using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using PrsMon.Core.Measurements;
using PrsMon.Infrastructure.Storage;
using PrsMon.Infrastructure.Sync;
using Xunit;

namespace PrsMon.Core.Tests.Sync;

public sealed class FileInboxWatcherTests : IDisposable
{
    private readonly string _tempInbox;
    private readonly string _tempArchive;
    private readonly FakeMeasurementRepository _repository;

    public FileInboxWatcherTests()
    {
        var runId = Guid.NewGuid().ToString("N");
        _tempInbox = Path.Combine(Path.GetTempPath(), $"PrsMonTest_Inbox_{runId}");
        _tempArchive = Path.Combine(Path.GetTempPath(), $"PrsMonTest_Archive_{runId}");

        Directory.CreateDirectory(_tempInbox);
        Directory.CreateDirectory(_tempArchive);

        _repository = new FakeMeasurementRepository();
    }

    [Fact]
    public async Task Watcher_DetectsNewJson_ImportsReadingAndArchivesPhoto()
    {
        // Arrange
        using var watcher = new FileInboxWatcher(_tempInbox, _tempArchive, _repository);
        var pendingTcs = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var tcs = new TaskCompletionSource<PressureReading>(TaskCreationOptions.RunContinuationsAsynchronously);

        watcher.PendingReadingsDetected += (sender, args) =>
        {
            pendingTcs.TrySetResult(args.Count);
        };

        watcher.ReadingImported += (sender, args) =>
        {
            tcs.TrySetResult(args.Reading);
        };

        watcher.Start();

        // Write a dummy photo file
        var photoFileName = "source_photo.jpg";
        var inboxPhotoPath = Path.Combine(_tempInbox, photoFileName);
        await File.WriteAllTextAsync(inboxPhotoPath, "fake image data");

        // Write the JSON metadata file
        var jsonFileName = "reading_sync.json";
        var inboxJsonPath = Path.Combine(_tempInbox, jsonFileName);
        var syncData = new
        {
            id = Guid.NewGuid(),
            systolic = 122,
            diastolic = 81,
            pulse = 72,
            measuredAt = DateTimeOffset.Parse("2026-06-14T08:30:00+03:00"),
            period = "Morning",
            confidence = 0.94,
            photoFileName = photoFileName
        };

        // Act - Write JSON to trigger FileSystemWatcher
        var jsonContent = JsonSerializer.Serialize(syncData);
        await File.WriteAllTextAsync(inboxJsonPath, jsonContent);

        var pendingTask = await Task.WhenAny(pendingTcs.Task, Task.Delay(5000));
        Assert.Same(pendingTcs.Task, pendingTask);
        Assert.Equal(1, await pendingTcs.Task);

        await watcher.ImportPendingAsync();

        // Assert - Wait with a 5 second timeout for asynchronous import to process
        var completedTask = await Task.WhenAny(tcs.Task, Task.Delay(5000));
        Assert.Same(tcs.Task, completedTask); // Ensure we didn't time out

        var importedReading = await tcs.Task;

        // Verify repository contents
        Assert.Single(_repository.Readings);
        var stored = _repository.Readings[0];
        Assert.Equal(122, stored.Systolic);
        Assert.Equal(81, stored.Diastolic);
        Assert.Equal(72, stored.Pulse);
        Assert.Equal(syncData.measuredAt, stored.MeasuredAt);
        Assert.Equal(MeasurementPeriod.Morning, stored.Period);
        Assert.Equal(0.94, stored.Confidence);
        Assert.NotNull(stored.SourcePhotoId);

        // Verify photo file was archived under the generated SourcePhotoId
        var archivedPhotoPath = Path.Combine(_tempArchive, stored.SourcePhotoId);
        Assert.True(File.Exists(archivedPhotoPath));
        Assert.Equal("fake image data", await File.ReadAllTextAsync(archivedPhotoPath));

        // Verify inbox files were cleaned up
        Assert.False(File.Exists(inboxJsonPath));
        Assert.False(File.Exists(inboxPhotoPath));
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempInbox))
            {
                Directory.Delete(_tempInbox, recursive: true);
            }
            if (Directory.Exists(_tempArchive))
            {
                Directory.Delete(_tempArchive, recursive: true);
            }
        }
        catch
        {
            // Ignore cleanup failures in test teardown
        }
    }
}

public sealed class FakeMeasurementRepository : IMeasurementRepository
{
    public List<PressureReading> Readings { get; } = new();

    public Task SaveAsync(PressureReading reading, CancellationToken cancellationToken)
    {
        Readings.Add(reading);
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<PressureReading>> GetRangeAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken)
    {
        var result = new List<PressureReading>();
        foreach (var reading in Readings)
        {
            if (reading.MeasuredAt >= from && reading.MeasuredAt <= to)
            {
                result.Add(reading);
            }
        }
        return Task.FromResult<IReadOnlyList<PressureReading>>(result);
    }
}
