using Android.App;
using Android.Content.PM;
using Microsoft.Maui;

namespace PrsMon.Mobile;

[Activity(
    Label = "PrsMon",
    Icon = "@mipmap/prsmon_launcher",
    RoundIcon = "@mipmap/prsmon_launcher_round",
    Theme = "@style/Maui.SplashTheme",
    MainLauncher = true,
    LaunchMode = LaunchMode.SingleTop,
    Exported = true,
    ConfigurationChanges = ConfigChanges.ScreenSize
        | ConfigChanges.Orientation
        | ConfigChanges.UiMode
        | ConfigChanges.ScreenLayout
        | ConfigChanges.SmallestScreenSize
        | ConfigChanges.Density)]
public sealed class MainActivity : MauiAppCompatActivity
{
}
