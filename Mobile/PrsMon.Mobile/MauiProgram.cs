using CommunityToolkit.Maui;
using Plugin.Maui.OCR;

namespace PrsMon.Mobile;

public static class MauiProgram
{
    public static MauiApp CreateMauiApp()
    {
        var builder = MauiApp.CreateBuilder();
        builder
            .UseMauiApp<App>()
            .UseMauiCommunityToolkit()
            .UseMauiCommunityToolkitCamera()
            .UseOcr();

        return builder.Build();
    }
}
