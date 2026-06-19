using PrsMon.Core.Measurements;

namespace PrsMon.Mobile.Services;

public sealed class MobileSyncService
{
    private readonly SyncOutboxWriter _outbox;
    private readonly MobileMeasurementStore _store;
    private readonly MobileWifiSyncClient _wifiSync;

    public MobileSyncService()
        : this(new SyncOutboxWriter(), new MobileMeasurementStore(), new MobileWifiSyncClient())
    {
    }

    private MobileSyncService(SyncOutboxWriter outbox, MobileMeasurementStore store, MobileWifiSyncClient wifiSync)
    {
        _outbox = outbox;
        _store = store;
        _wifiSync = wifiSync;
    }

    public async Task<MobileSyncResult> SyncOrQueueAsync(
        PressureReading reading,
        string sourcePhotoPath,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(reading);
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePhotoPath);

        var stored = await _store.SavePendingAsync(reading, sourcePhotoPath, cancellationToken);
        await _outbox.SaveStoredAsync(stored, cancellationToken);
        var drained = await TryDrainPendingAsync(cancellationToken);
        var currentStatus = await _store.GetStatusAsync(stored.Id, cancellationToken);
        if (currentStatus == MobileSyncStatus.Confirmed)
        {
            return new MobileSyncResult(true, false, drained, "Saved locally and confirmed by desktop.");
        }

        return new MobileSyncResult(
            false,
            true,
            drained,
            "Saved to phone. Desktop unavailable or not confirmed yet.");
    }

    public async Task<int> TryDrainPendingAsync(CancellationToken cancellationToken = default)
    {
        if (!_wifiSync.IsConfigured && !await _wifiSync.TryRefreshTrustedEndpointAsync(cancellationToken))
        {
            return 0;
        }

        if (_wifiSync.IsConfigured)
        {
            _ = await _wifiSync.TryRefreshTrustedEndpointAsync(cancellationToken);
        }

        var sent = 0;
        var storedItems = await _store.ListPendingAsync(cancellationToken);
        foreach (var item in storedItems)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var response = await _wifiSync.SendStoredAsync(item, cancellationToken);
            if (!response.Accepted || !response.Saved)
            {
                await _store.MarkFailedAsync(item.Id, response.Message, cancellationToken);
                return sent;
            }

            await _store.MarkConfirmedAsync(item.Id, cancellationToken);
            sent++;
        }

        var pendingItems = await _outbox.ListPendingAsync(cancellationToken);
        foreach (var item in pendingItems)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var response = await _wifiSync.SendPendingAsync(item, cancellationToken);
            if (!response.Accepted || !response.Saved)
            {
                break;
            }

            _outbox.DeletePending(item);
            sent++;
        }

        return sent;
    }

    public async Task<int> ExportPendingToUsbOutboxAsync(CancellationToken cancellationToken = default)
    {
        var exported = 0;
        var storedItems = await _store.ListPendingAsync(cancellationToken);
        foreach (var item in storedItems)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await _outbox.SaveStoredAsync(item, cancellationToken);
            exported++;
        }

        return exported;
    }

    public int CountPending() =>
        _store.CountPending() + _outbox.CountPendingFiles();

}

public sealed record MobileSyncResult(
    bool SentToDesktop,
    bool QueuedLocally,
    int DrainedPending,
    string Message);
