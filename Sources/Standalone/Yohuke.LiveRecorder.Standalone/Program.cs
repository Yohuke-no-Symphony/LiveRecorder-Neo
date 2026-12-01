using Avalonia;
using Avalonia.Controls;

namespace Yohuke.LiveRecorder.Standalone;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        return AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .StartWithClassicDesktopLifetime(args, ShutdownMode.OnMainWindowClose);
    }
}
