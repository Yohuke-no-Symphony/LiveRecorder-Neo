using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;

namespace Yohuke.LiveRecorder.Standalone;

internal partial class App : Application
{
    private MainWindow? mainWindow;

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var window = new MainWindow(desktop.Args ?? []);
            desktop.MainWindow = mainWindow = window;
            desktop.ShutdownRequested += (_, args) =>
            {
                if (!window.HasStopped)
                {
                    args.Cancel = true;
                    _ = window.RequestExitAsync();
                }
            };
            if (this.TryGetFeature<IActivatableLifetime>() is { } activation)
            {
                activation.Activated += (_, args) =>
                {
                    if (args.Kind == ActivationKind.Reopen)
                    {
                        window.RestoreFromTray();
                    }
                };
            }
        }
        base.OnFrameworkInitializationCompleted();
    }

    private void ShowMainWindow(object? sender, EventArgs args) => mainWindow?.RestoreFromTray();

    private void QuitFromTray(object? sender, EventArgs args)
    {
        if (mainWindow is { } window)
        {
            _ = window.RequestExitAsync();
        }
    }
}
