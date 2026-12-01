using Avalonia.Controls;
using Avalonia.Interactivity;

namespace Yohuke.LiveRecorder.Standalone;

internal sealed partial class CloseChoiceWindow : Window
{
    internal CloseChoiceWindow()
    {
        InitializeComponent();
        Opened += (_, _) =>
        {
            if (Owner is Window owner)
            {
                RequestedThemeVariant = owner.RequestedThemeVariant;
            }
            TrayButton.Focus();
        };
    }

    private void Cancel(object? sender, RoutedEventArgs args) => Close();

    private void MinimizeToTray(object? sender, RoutedEventArgs args) => Close(DesktopCloseBehavior.MinimizeToTray);

    private void ExitApplication(object? sender, RoutedEventArgs args) => Close(DesktopCloseBehavior.Exit);
}
