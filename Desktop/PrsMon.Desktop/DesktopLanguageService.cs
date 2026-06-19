using System.Globalization;
using System.IO;

namespace PrsMon.Desktop;

public static class DesktopLanguageService
{
    private const string EnglishUs = "en-US";
    private const string Russian = "ru-RU";
    private static readonly string SettingsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "PrsMon",
        "desktop-language.txt");

    public static IReadOnlyList<DesktopLanguageOption> SupportedLanguages { get; } =
    [
        new(EnglishUs, "English (US)"),
        new(Russian, "Русский")
    ];

    public static DesktopLanguageOption CurrentLanguage =>
        SupportedLanguages.FirstOrDefault(language => language.Code == GetSavedLanguageCode())
        ?? SupportedLanguages[0];

    public static string GetSavedLanguageCode()
    {
        try
        {
            return File.Exists(SettingsPath)
                ? File.ReadAllText(SettingsPath).Trim()
                : EnglishUs;
        }
        catch
        {
            return EnglishUs;
        }
    }

    public static void SaveLanguage(string code)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
        File.WriteAllText(SettingsPath, code);
        ApplyLanguage(code);
    }

    public static void ApplySavedLanguage() =>
        ApplyLanguage(GetSavedLanguageCode());

    public static void ApplyLanguage(string code)
    {
        var culture = CultureInfo.GetCultureInfo(code);
        CultureInfo.DefaultThreadCurrentCulture = culture;
        CultureInfo.DefaultThreadCurrentUICulture = culture;
        CultureInfo.CurrentCulture = culture;
        CultureInfo.CurrentUICulture = culture;
    }

    public static string Text(string english, string russian) =>
        CurrentLanguage.Code == Russian ? russian : english;
}

public sealed record DesktopLanguageOption(string Code, string DisplayName);
