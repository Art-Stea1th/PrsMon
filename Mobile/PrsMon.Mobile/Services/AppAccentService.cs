namespace PrsMon.Mobile.Services;

public static class AppAccentService
{
    private const string AccentPreferenceKey = "app_accent_color";
    public const string DefaultAccent = "#6750A4";

    public static IReadOnlyList<AppAccentOption> AccentOptions { get; } =
    [
        new("Android Default", DefaultAccent),
        new("Blue", "#4091FF"),
        new("Green", "#2E7D32"),
        new("Orange", "#E78623"),
        new("Red", "#D32F2F"),
        new("Cyan", "#00838F"),
        new("Purple", "#7B1FA2"),
        new("Gray", "#607D8B")
    ];

    public static AppAccentOption CurrentAccent =>
        AccentOptions.FirstOrDefault(option => option.ColorHex == GetSavedAccent())
        ?? AccentOptions[0];

    public static string GetSavedAccent() =>
        Preferences.Default.Get(AccentPreferenceKey, DefaultAccent);

    public static void SaveAccent(string colorHex)
    {
        Preferences.Default.Set(AccentPreferenceKey, colorHex);
        ApplyAccent(colorHex);
    }

    public static void ApplySavedAccent() =>
        ApplyAccent(GetSavedAccent());

    public static void ApplyAccent(string colorHex)
    {
        if (Application.Current?.Resources is not ResourceDictionary resources)
        {
            return;
        }

        var color = Color.FromArgb(colorHex);
        var backgroundColor = color.WithAlpha(0.16f);
        resources["AccentColor"] = color;
        resources["AccentBackgroundColor"] = backgroundColor;
        SetBrush(resources, "AccentBrush", color);
        SetBrush(resources, "AccentBackgroundBrush", backgroundColor);
        SetBrush(resources, "NearStarBrush", color);
        SetBrush(resources, "NearStarBackgroundBrush", backgroundColor);
    }

    private static void SetBrush(ResourceDictionary resources, string resourceKey, Color color)
    {
        if (resources[resourceKey] is SolidColorBrush brush)
        {
            brush.Color = color;
            return;
        }

        resources[resourceKey] = new SolidColorBrush(color);
    }
}

public sealed record AppAccentOption(string Name, string ColorHex)
{
    public string DisplayName => $"{Name} ({ColorHex})";
}
