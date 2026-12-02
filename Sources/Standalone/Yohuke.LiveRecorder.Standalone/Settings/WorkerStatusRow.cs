using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Material.Icons;
using Material.Icons.Avalonia;

namespace Yohuke.LiveRecorder.Standalone;

internal sealed class WorkerStatusRow : Grid
{
    private readonly TextBlock summary = new() { Classes = { "detail" } };
    private readonly SelectableTextBlock error = new() { Classes = { "detail" } };
    private readonly Button toggle = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly Button retry = new() { Classes = { "icon" }, VerticalAlignment = VerticalAlignment.Center };
    private readonly Border state = new() { Width = 7, Height = 7, CornerRadius = new(4), VerticalAlignment = VerticalAlignment.Center };
    private readonly string title;
    private bool enabled;
    private bool online;
    private string? stateBrush;
    private IDisposable? binding;

    internal WorkerStatusRow(string kind, Func<string, string, bool, Task> restart, Func<string, string, bool, Task> setEnabled)
    {
        var (name, slug, icon) = kind.ToLowerInvariant() switch
        {
            "recording" => ("录像", "recording", MaterialIconKind.VideoOutline),
            "transcoding" => ("转码", "transcoding", MaterialIconKind.MovieOpenOutline),
            "clip" or "clipping" => ("切片", "clip", MaterialIconKind.ContentCut),
            "analytics" => ("运营分析", "analytics", MaterialIconKind.ChartBoxOutline),
            "ai" => ("分析（原 AI 节点）", "ai", MaterialIconKind.ChartBoxOutline),
            "agent" => ("Agent", "agent", MaterialIconKind.RobotOutline),
            _ => (kind, kind.ToLowerInvariant(), MaterialIconKind.ServerNetwork)
        };
        title = name;
        ColumnDefinitions = new("Auto,*,Auto");
        ColumnSpacing = 10;
        Margin = new(0, 4);
        var symbol = new MaterialIcon { Kind = icon, Classes = { "secondary" } };
        Children.Add(symbol);
        var heading = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        heading.Children.Add(new TextBlock { Text = name, Classes = { "field-label" } });
        heading.Children.Add(state);
        var labels = new StackPanel { Spacing = 2, Children = { heading, summary, error } };
        SetColumn(labels, 1);
        Children.Add(labels);
        toggle.Click += async (_, _) => await setEnabled(slug, title, !enabled);
        retry.Content = new MaterialIcon { Kind = MaterialIconKind.Refresh };
        retry.Click += async (_, _) => await restart(slug, title, online);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { toggle, retry } };
        SetColumn(actions, 2);
        Children.Add(actions);
    }

    internal void Update(StandaloneWorker worker)
    {
        enabled = worker.Enabled;
        online = worker.Online;
        var link = online ? "已连接主站" : "未连接主站";
        var heartbeat = worker.LastSeenAtUtc is { } time ? $" · 心跳 {time.ToLocalTime():T}" : "";
        summary.Text = enabled ? $"{SettingsWindow.StateText(worker.State)} · {link}{heartbeat}" : "已停止";
        error.Text = worker.Error;
        error.IsVisible = !string.IsNullOrWhiteSpace(worker.Error);
        var color = !enabled ? "DeskMuted" : worker.State == "failed" ? "DeskError" : online ? "DeskSuccess" : "DeskWarning";
        if (color != stateBrush)
        {
            binding?.Dispose();
            binding = state.Bind(Border.BackgroundProperty, this.GetResourceObservable(color));
            stateBrush = color;
        }
        var action = enabled ? "停止" : "启动";
        toggle.Content = action;
        AutomationProperties.SetName(toggle, action + title + " Worker");
        retry.IsVisible = enabled;
        var label = (online ? "重启" : "重试") + title + " Worker";
        ToolTip.SetTip(retry, label);
        AutomationProperties.SetName(retry, label);
    }
}
