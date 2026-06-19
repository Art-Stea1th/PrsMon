namespace PrsMon.Mobile;

public partial class App : Application
{
    public App()
    {
        Services.AppLanguageService.ApplySavedLanguage();
        InitializeComponent();
        Services.AppAccentService.ApplySavedAccent();
        Connectivity.ConnectivityChanged += OnConnectivityChanged;
    }

    protected override Window CreateWindow(IActivationState? activationState)
    {
        return new Window(new AppShell());
    }

    protected override void OnStart()
    {
        _ = Services.MobileSyncCoordinator.ExportPendingToUsbOutboxOnceAsync();
        _ = Services.MobileSyncCoordinator.TryDrainPendingAsync();
        base.OnStart();
    }

    protected override void OnResume()
    {
        _ = Services.MobileSyncCoordinator.ExportPendingToUsbOutboxOnceAsync();
        _ = Services.MobileSyncCoordinator.TryDrainPendingAsync();
        base.OnResume();
    }

    private static void OnConnectivityChanged(object? sender, ConnectivityChangedEventArgs e)
    {
        if (e.NetworkAccess == NetworkAccess.Internet || e.ConnectionProfiles.Contains(ConnectionProfile.WiFi))
        {
            _ = Services.MobileSyncCoordinator.TryDrainPendingAsync();
        }
    }
}
