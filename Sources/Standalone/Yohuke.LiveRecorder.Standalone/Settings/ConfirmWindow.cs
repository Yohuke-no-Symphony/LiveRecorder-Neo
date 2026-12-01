using Avalonia.Automation;
using Avalonia.Controls;
using Material.Icons;

namespace Yohuke.LiveRecorder.Standalone;

internal sealed partial class ConfirmWindow : Window
{
    internal ConfirmWindow(string title, string message, string action, bool destructive = false)
    {
        InitializeComponent();
        Title = TitleText.Text = title;
        Body.Text = message;
        ActionLabel.Text = action;
        ActionIcon.Kind = destructive ? MaterialIconKind.AlertCircleOutline : MaterialIconKind.Check;
        ConfirmButton.Classes.Add(destructive ? "danger" : "accent");
        AutomationProperties.SetName(ConfirmButton, action);
        CancelButton.Click += (_, _) => Close(false);
        ConfirmButton.Click += (_, _) => Close(true);
        Opened += (_, _) =>
        {
            if (Owner is Window owner)
            {
                RequestedThemeVariant = owner.RequestedThemeVariant;
            }
            CancelButton.Focus();
        };
    }
}
