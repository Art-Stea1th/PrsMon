namespace PrsMon.Mobile.Services;

public static class MobileSyncCoordinator
{
    private const string UsbOutboxMigrationPreferenceKey = "usb_outbox_migration_20260618_done";
    private static readonly SemaphoreSlim Gate = new(1, 1);

    public static async Task<int> TryDrainPendingAsync(CancellationToken cancellationToken = default)
    {
        if (!await Gate.WaitAsync(0, cancellationToken))
        {
            return 0;
        }

        try
        {
            return await new MobileSyncService().TryDrainPendingAsync(cancellationToken);
        }
        finally
        {
            Gate.Release();
        }
    }

    public static async Task<int> ExportPendingToUsbOutboxAsync(CancellationToken cancellationToken = default)
    {
        if (!await Gate.WaitAsync(0, cancellationToken))
        {
            return 0;
        }

        try
        {
            return await new MobileSyncService().ExportPendingToUsbOutboxAsync(cancellationToken);
        }
        finally
        {
            Gate.Release();
        }
    }

    public static async Task<int> ExportPendingToUsbOutboxOnceAsync(CancellationToken cancellationToken = default)
    {
        if (Preferences.Default.Get(UsbOutboxMigrationPreferenceKey, false))
        {
            return 0;
        }

        var exported = await ExportPendingToUsbOutboxAsync(cancellationToken);
        Preferences.Default.Set(UsbOutboxMigrationPreferenceKey, true);
        return exported;
    }
}
