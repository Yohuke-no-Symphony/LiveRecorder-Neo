using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;

namespace Yohuke.LiveRecorder.Standalone;

internal partial class App : Application
{
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var window = new MainWindow(desktop.Args ?? []);
            desktop.MainWindow = window;
            desktop.ShutdownRequested += (_, args) =>
            {
                if (!window.HasStopped)
                {
                    args.Cancel = true;
                    window.Close();
                }
            };
        }
        base.OnFrameworkInitializationCompleted();
    }
}
