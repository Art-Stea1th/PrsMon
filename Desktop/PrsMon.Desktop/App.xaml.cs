using System.Windows;
using System.IO;
using System.Threading.Tasks;

namespace PrsMon.Desktop;

public partial class App : System.Windows.Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += (_, args) =>
        {
            WriteCrashLog(args.Exception);
            args.Handled = false;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            if (args.ExceptionObject is Exception exception)
            {
                WriteCrashLog(exception);
            }
        };
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            WriteCrashLog(args.Exception);
        };
    }

    private static void WriteCrashLog(Exception exception)
    {
        try
        {
            File.WriteAllText(
                @"D:\Projects\Programming\PrsMon\error_log.txt",
                $"{DateTimeOffset.Now:O}{Environment.NewLine}{exception}");
        }
        catch
        {
            // Last-resort crash logging must never create a secondary crash.
        }
    }
}
