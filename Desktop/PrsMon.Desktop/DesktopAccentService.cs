using System.IO;
using Microsoft.Win32;
using System.Windows;
using System.Windows.Media;

namespace PrsMon.Desktop;

public static class DesktopAccentService
{
    private const string DefaultTheme = "system";
    private static readonly string SettingsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "PrsMon",
        "desktop-theme.txt");

    public static IReadOnlyList<DesktopThemeOption> ThemeOptions { get; } =
    [
        new("system", "System", "Система"),
        new("dark", "Dark", "Тёмная"),
        new("light", "Light", "Светлая")
    ];

    public static DesktopThemeOption CurrentTheme =>
        ThemeOptions.FirstOrDefault(option => option.Code == GetSavedTheme())
        ?? ThemeOptions[0];

    public static bool IsEffectiveLightTheme { get; private set; }

    public static string GetSavedTheme()
    {
        try
        {
            return File.Exists(SettingsPath)
                ? File.ReadAllText(SettingsPath).Trim()
                : DefaultTheme;
        }
        catch
        {
            return DefaultTheme;
        }
    }

    public static void SaveTheme(string themeCode)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
        File.WriteAllText(SettingsPath, themeCode);
        ApplyTheme(themeCode);
    }

    public static void ApplySavedTheme() =>
        ApplyTheme(GetSavedTheme());

    public static void ApplyTheme(string themeCode)
    {
        if (Application.Current is null)
        {
            return;
        }

        var effectiveTheme = themeCode == "system"
            ? (IsSystemLightTheme() ? "light" : "dark")
            : themeCode;
        IsEffectiveLightTheme = effectiveTheme == "light";
        ApplyPalette(effectiveTheme == "light" ? LightPalette : DarkPalette);
        ApplyAccent(GetSystemAccentColor());
    }

    private static void ApplyPalette(DesktopPalette palette)
    {
        SetColor("WindowSurfaceBackgroundColor", palette.WindowSurfaceBackground);
        SetColor("WindowBackgroundColor", palette.WindowBackground);
        SetColor("WindowHeaderColor", palette.WindowHeader);

        SetColor("ControlLightLightColor", palette.ControlLightLight);
        SetColor("ControlLightColor", palette.ControlLight);
        SetColor("ControlColor", palette.Control);
        SetColor("ControlDarkColor", palette.ControlDark);
        SetColor("ControlDarkDarkColor", palette.ControlDarkDark);

        SetColor("TextLightColor", palette.TextLight);
        SetColor("TextColor", palette.Text);
        SetColor("TextDarkColor", palette.TextDark);

        SetColor("BorderLightLightColor", palette.BorderLightLight);
        SetColor("BorderLightColor", palette.BorderLight);
        SetColor("BorderColor", palette.Border);
        SetColor("BorderDarkColor", palette.BorderDark);
        SetColor("BorderDarkDarkColor", palette.BorderDarkDark);

        SetBrush("WindowBackgroundBrush", palette.WindowBackground, 1);
        SetBrush("WindowSurfaceBackgroundBrush", palette.WindowSurfaceBackground, 1);
        SetBrush("WindowHeaderBrush", palette.WindowHeader, 1);

        SetBrush("ControlLightLightBrush", palette.ControlLightLight, 1);
        SetBrush("ControlLightBrush", palette.ControlLight, 1);
        SetBrush("ControlBrush", palette.Control, 1);
        SetBrush("ControlDarkBrush", palette.ControlDark, 1);
        SetBrush("ControlDarkDarkBrush", palette.ControlDarkDark, 1);

        SetBrush("TextLightBrush", palette.TextLight, 1);
        SetBrush("TextBrush", palette.Text, 1);
        SetBrush("TextDarkBrush", palette.TextDark, 1);

        SetBrush("BorderLightLightBrush", palette.BorderLightLight, 1);
        SetBrush("BorderLightBrush", palette.BorderLight, 1);
        SetBrush("BorderBrush", palette.Border, 1);
        SetBrush("BorderDarkBrush", palette.BorderDark, 1);
        SetBrush("BorderDarkDarkBrush", palette.BorderDarkDark, 1);
    }

    private static void ApplyAccent(System.Windows.Media.Color color)
    {
        SetColor("AccentColor", color);
        SetBrush("AccentBrush", color, 1);
        SetBrush("AccentBorderBrush", color, 0.55);
        SetBrush("AccentBackgroundBrush", color, 0.12);
        SetBrush("NearStarBrush", color, 1);
        SetBrush("NearStarBorderBrush", color, 0.55);
        SetBrush("NearStarBackgroundBrush", color, 0.12);
    }

    private static void SetColor(string resourceKey, System.Windows.Media.Color color)
    {
        Application.Current.Resources[resourceKey] = color;
    }

    private static void SetBrush(string resourceKey, System.Windows.Media.Color color, double opacity)
    {
        if (Application.Current.Resources[resourceKey] is SolidColorBrush brush && !brush.IsFrozen)
        {
            brush.Color = color;
            brush.Opacity = opacity;
            return;
        }

        Application.Current.Resources[resourceKey] = new SolidColorBrush(color) { Opacity = opacity };
    }

    private static bool IsSystemLightTheme()
    {
        try
        {
            var value = Registry.GetValue(
                @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                "AppsUseLightTheme",
                0);
            return value is int intValue && intValue != 0;
        }
        catch
        {
            return false;
        }
    }

    private static System.Windows.Media.Color GetSystemAccentColor()
    {
        try
        {
            var value = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\DWM", "AccentColor", null);
            if (value is int accent)
            {
                var bytes = BitConverter.GetBytes(accent);
                return System.Windows.Media.Color.FromRgb(bytes[0], bytes[1], bytes[2]);
            }
        }
        catch
        {
        }

        return System.Windows.Media.Color.FromRgb(103, 80, 164);
    }

    private static System.Windows.Media.Color C(string value) =>
        (System.Windows.Media.Color)ColorConverter.ConvertFromString(value);

    private static readonly DesktopPalette DarkPalette = new(
        C("#070708"), C("#070708"), C("#0F0F10"),
        C("#272729"), C("#1F1F21"), C("#171719"), C("#131314"), C("#0F0F10"),
        C("#DFDFE1"), C("#AFAFAF"), C("#7F7F7F"),
        C("#313134"), C("#28282B"), C("#212123"), C("#171718"), C("#131314"));

    private static readonly DesktopPalette LightPalette = new(
        C("#F4F5F7"), C("#F0F1F3"), C("#FAFAFB"),
        C("#FFFFFF"), C("#F3F4F6"), C("#E9EAED"), C("#DFE1E5"), C("#D3D6DC"),
        C("#17191D"), C("#3D4148"), C("#6E747D"),
        C("#C9CED7"), C("#D4D8E0"), C("#DEE1E7"), C("#C4C9D2"), C("#B8BEC8"));
}

public sealed record DesktopThemeOption(string Code, string EnglishName, string RussianName);

internal sealed record DesktopPalette(
    System.Windows.Media.Color WindowSurfaceBackground,
    System.Windows.Media.Color WindowBackground,
    System.Windows.Media.Color WindowHeader,
    System.Windows.Media.Color ControlLightLight,
    System.Windows.Media.Color ControlLight,
    System.Windows.Media.Color Control,
    System.Windows.Media.Color ControlDark,
    System.Windows.Media.Color ControlDarkDark,
    System.Windows.Media.Color TextLight,
    System.Windows.Media.Color Text,
    System.Windows.Media.Color TextDark,
    System.Windows.Media.Color BorderLightLight,
    System.Windows.Media.Color BorderLight,
    System.Windows.Media.Color Border,
    System.Windows.Media.Color BorderDark,
    System.Windows.Media.Color BorderDarkDark);
