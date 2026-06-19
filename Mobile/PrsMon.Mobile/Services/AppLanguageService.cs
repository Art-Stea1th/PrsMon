using System.Globalization;

namespace PrsMon.Mobile.Services;

public static class AppLanguageService
{
    private const string LanguagePreferenceKey = "app_language";
    public const string EnglishUs = "en-US";
    public const string Russian = "ru-RU";

    public static IReadOnlyList<AppLanguageOption> SupportedLanguages { get; } =
    [
        new(EnglishUs, "English (US)"),
        new(Russian, "Русский")
    ];

    public static AppLanguageOption CurrentLanguage =>
        SupportedLanguages.FirstOrDefault(language => language.Code == GetSavedLanguageCode())
        ?? SupportedLanguages[0];

    public static string GetSavedLanguageCode() =>
        Preferences.Default.Get(LanguagePreferenceKey, EnglishUs);

    public static void SaveLanguage(string code)
    {
        if (!SupportedLanguages.Any(language => language.Code == code))
        {
            throw new ArgumentException($"Unsupported language: {code}", nameof(code));
        }

        Preferences.Default.Set(LanguagePreferenceKey, code);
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

public sealed record AppLanguageOption(string Code, string DisplayName);
