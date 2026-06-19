using PrsMon.Mobile.Services;

namespace PrsMon.Mobile.Views;

public partial class SettingsPage : ContentPage
{
    private bool _initializing;

    public SettingsPage()
    {
        InitializeComponent();
        LoadLanguages();
        LoadAccents();
        ApplyLanguageText();
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        LoadLanguages();
        LoadAccents();
        ApplyLanguageText();
    }

    private void LoadLanguages()
    {
        _initializing = true;
        try
        {
            LanguagePicker.ItemsSource = AppLanguageService.SupportedLanguages
                .Select(language => language.DisplayName)
                .ToList();
            var current = AppLanguageService.CurrentLanguage;
            LanguagePicker.SelectedIndex = AppLanguageService.SupportedLanguages
                .Select((language, index) => new { language.Code, index })
                .First(item => item.Code == current.Code)
                .index;
        }
        finally
        {
            _initializing = false;
        }
    }

    private void OnLanguageSelected(object? sender, EventArgs e)
    {
        if (_initializing || LanguagePicker.SelectedIndex < 0)
        {
            return;
        }

        var selected = AppLanguageService.SupportedLanguages[LanguagePicker.SelectedIndex];
        AppLanguageService.SaveLanguage(selected.Code);
        ApplyLanguageText();
        if (Shell.Current is AppShell shell)
        {
            shell.ApplyLanguage();
        }

        StatusLabel.Text = AppLanguageService.Text(
            $"Language saved: {selected.DisplayName}",
            $"Язык сохранён: {selected.DisplayName}");
    }

    private void LoadAccents()
    {
        _initializing = true;
        try
        {
            AccentPicker.ItemsSource = AppAccentService.AccentOptions
                .Select(option => option.DisplayName)
                .ToList();
            var current = AppAccentService.CurrentAccent;
            AccentPicker.SelectedIndex = AppAccentService.AccentOptions
                .Select((option, index) => new { option.ColorHex, index })
                .First(item => item.ColorHex == current.ColorHex)
                .index;
            AccentPreview.Background = new SolidColorBrush(Color.FromArgb(current.ColorHex));
        }
        finally
        {
            _initializing = false;
        }
    }

    private void OnAccentSelected(object? sender, EventArgs e)
    {
        if (_initializing || AccentPicker.SelectedIndex < 0)
        {
            return;
        }

        var selected = AppAccentService.AccentOptions[AccentPicker.SelectedIndex];
        AppAccentService.SaveAccent(selected.ColorHex);
        AccentPreview.Background = new SolidColorBrush(Color.FromArgb(selected.ColorHex));
        StatusLabel.Text = AppLanguageService.Text(
            $"Accent saved: {selected.Name}",
            $"Акцент сохранён: {selected.Name}");
    }

    private void ApplyLanguageText()
    {
        TitleLabel.Text = AppLanguageService.Text("Settings", "Настройки");
        SubtitleLabel.Text = AppLanguageService.Text("App preferences", "Настройки приложения");
        LanguageLabel.Text = AppLanguageService.Text("Language", "Язык");
        LanguagePicker.Title = AppLanguageService.Text("Select language", "Выберите язык");
        LanguageHintLabel.Text = AppLanguageService.Text(
            "Choose Russian or English (US).",
            "Выберите русский или английский (США).");
        AccentLabel.Text = AppLanguageService.Text("Accent color", "Цвет акцента");
        AccentPicker.Title = AppLanguageService.Text("Select accent", "Выберите акцент");
        AccentHintLabel.Text = AppLanguageService.Text(
            "Applies to highlights, scan frame, and section dividers.",
            "Применяется к подсветке, рамке скана и разделителям.");
        StatusLabel.Text = AppLanguageService.Text("Ready", "Готово");
        Title = AppLanguageService.Text("Settings", "Настройки");
    }
}
