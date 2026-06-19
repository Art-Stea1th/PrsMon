namespace PrsMon.Mobile;

public partial class AppShell : Shell
{
    public AppShell()
    {
        InitializeComponent();
        ApplyLanguage();
    }

    public void ApplyLanguage()
    {
        HomeContent.Title = Services.AppLanguageService.Text("Home", "Главная");
        ScanContent.Title = Services.AppLanguageService.Text("Scan", "Скан");
        CaptureContent.Title = Services.AppLanguageService.Text("Capture", "Фото");
        HistoryContent.Title = Services.AppLanguageService.Text("History", "История");
        SettingsContent.Title = Services.AppLanguageService.Text("Settings", "Настройки");
    }
}
