using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;

namespace PrsMon.Desktop;

internal static class AppBranding
{
    private const int WmSetIcon = 0x0080;
    private const int IconSmall = 0;
    private const int IconBig = 1;

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    public static void ApplyWindowIcon(Window window)
    {
        var iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "appicon.ico");
        if (!File.Exists(iconPath))
            return;

        using var icon = new Icon(iconPath);
        var helper = new WindowInteropHelper(window);
        if (helper.Handle == IntPtr.Zero)
            helper.EnsureHandle();

        SendMessage(helper.Handle, WmSetIcon, (IntPtr)IconBig, icon.Handle);
        SendMessage(helper.Handle, WmSetIcon, (IntPtr)IconSmall, icon.Handle);

        using var stream = File.OpenRead(iconPath);
        window.Icon = BitmapFrame.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
    }
}
