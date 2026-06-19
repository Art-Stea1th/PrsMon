using Android.OS;
using Android.Provider;

namespace PrsMon.Mobile.Services;

public static partial class OutboxPaths
{
    public static partial string GetOutboxDirectory()
    {
        var documents = global::Android.OS.Environment.GetExternalStoragePublicDirectory(global::Android.OS.Environment.DirectoryDocuments);
        var dir = Path.Combine(documents!.AbsolutePath!, "PrsMonSync");
        Directory.CreateDirectory(dir);
        return dir;
    }

    public static partial string GetDeviceId()
    {
        var context = global::Android.App.Application.Context;
        return Settings.Secure.GetString(context.ContentResolver, Settings.Secure.AndroidId) ?? "unknown-android";
    }
}
