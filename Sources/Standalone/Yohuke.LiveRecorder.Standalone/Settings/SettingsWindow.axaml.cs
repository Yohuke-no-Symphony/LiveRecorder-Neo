using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Material.Icons;
using Material.Icons.Avalonia;

namespace Yohuke.LiveRecorder.Standalone;

internal partial class SettingsWindow : Window
{
    private readonly MainWindow owner;
    private readonly DesktopRuntime runtime;
    private readonly DesktopUpdates updates;
    private readonly DesktopClosePreferences closePreferences;
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(4) };
    private readonly CancellationTokenSource lifetime = new();
    private CancellationTokenSource? scan;
    private StandaloneStatus? status;
    private bool loading = true;
    private bool busy;
    private bool refreshing;
    private bool closed;
    private bool displayingUpdates;
    private bool quitting;
    private readonly Dictionary<string, WorkerStatusRow> workerRows = new(StringComparer.OrdinalIgnoreCase);
    private TaskCompletionSource? currentAction;

    internal SettingsWindow(MainWindow owner, DesktopRuntime runtime, DesktopUpdates updates, DesktopClosePreferences closePreferences, int page)
    {
        this.owner = owner;
        this.runtime = runtime;
        this.updates = updates;
        this.closePreferences = closePreferences;
        InitializeComponent();
        RequestedThemeVariant = owner.RequestedThemeVariant;
        Tabs.AddHandler(KeyDownEvent, NavigateTab, RoutingStrategies.Tunnel);
        SizeChanged += (_, _) => Classes.Set("compact", Bounds.Width < 590);
        Tabs.SelectedIndex = page;
        updates.Changed += UpdateChanged;
        runtime.Progress += ShowProgress;
        timer.Tick += PollWorkers;
        Opened += OnOpened;
        Closing += (_, args) => args.Cancel = busy;
        Closed += (_, _) =>
        {
            closed = true;
            updates.Changed -= UpdateChanged;
            runtime.Progress -= ShowProgress;
            timer.Stop();
            lifetime.Cancel();
            scan?.Cancel();
            HidePassword();
            lifetime.Dispose();
        };
    }

    private void NavigateTab(object? sender, KeyEventArgs args)
    {
        if (args.Source is not TabItem || args.KeyModifiers != KeyModifiers.None)
        {
            return;
        }
        var index = args.Key switch
        {
            Key.Left => (Tabs.SelectedIndex - 1 + Tabs.ItemCount) % Tabs.ItemCount,
            Key.Right => (Tabs.SelectedIndex + 1) % Tabs.ItemCount,
            Key.Home => 0,
            Key.End => Tabs.ItemCount - 1,
            _ => -1
        };
        if (index >= 0)
        {
            Tabs.SelectedIndex = index;
            Tabs.ContainerFromIndex(index)?.Focus();
            args.Handled = true;
        }
    }

    internal async Task FinishBeforeShutdownAsync()
    {
        quitting = true;
        foreach (var dialog in OwnedWindows.ToArray())
        {
            dialog.Close();
        }
        if (currentAction is { } current)
        {
            await current.Task;
        }
        if (!closed)
        {
            Close();
        }
    }

    private async void OnOpened(object? sender, EventArgs args)
    {
        loading = false;
        timer.Start();
        await RefreshPageAsync();
    }

    private async void TabChanged(object? sender, SelectionChangedEventArgs args)
    {
        if (!loading && args.Source == Tabs)
        {
            HidePassword();
            Feedback.Text = null;
            scan?.Cancel();
            await RefreshPageAsync();
        }
    }

    private async Task RefreshPageAsync()
    {
        try
        {
            switch (Tabs.SelectedIndex)
            {
                case 0:
                    await ReadStorageAsync();
                    break;
                case 1:
                    await DisplayAccountAsync(false);
                    break;
                case 2:
                    status = await Task.Run(runtime.StatusAsync);
                    DisplayNetwork(status);
                    break;
                case 3:
                    await ReadWorkersAsync();
                    break;
                case 4:
                    DisplayCloseBehavior();
                    DisplayUpdates();
                    break;
            }
        }
        catch (OperationCanceledException) when (closed || scan?.IsCancellationRequested == true)
        {
        }
        catch (Exception error)
        {
            Feedback.Text = error.Message;
        }
    }

    private void ShowProgress(string text)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (busy && !closed)
            {
                Feedback.Text = text;
            }
        });
    }

    private async Task ActAsync(Func<Task> action)
    {
        if (busy || closed || quitting)
        {
            return;
        }
        busy = true;
        currentAction = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Tabs.IsEnabled = false;
        CloseButton.IsEnabled = false;
        Feedback.Text = null;
        try
        {
            await action();
        }
        catch (Exception error)
        {
            Feedback.Text = error.Message;
        }
        finally
        {
            busy = false;
            Tabs.IsEnabled = true;
            CloseButton.IsEnabled = true;
            currentAction.TrySetResult();
            currentAction = null;
        }
    }

    private string Root => Path.GetDirectoryName(runtime.ConfigFile) ?? throw new InvalidOperationException("请先选择数据目录。");

    private async Task ReadStorageAsync()
    {
        var root = Root;
        RootText.Text = root;
        PythonDirectoryText.Text = (await runtime.StatusAsync()).State is "ready" or "degraded" ? await runtime.PythonWorkDirectoryAsync() : "启动本机实例后可配置";
        var previous = runtime.PreviousCopy;
        CleanupButton.IsVisible = PreviousText.IsVisible = previous is not null;
        PreviousText.Text = previous is null ? null : $"迁移前的副本　{previous}\n正在统计旧副本占用…";
        scan?.Cancel();
        using var current = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        scan = current;
        try
        {
            ScanButton.IsEnabled = false;
            UsageList.Children.Clear();
            UsageBar.Children.Clear();
            UsageBar.ColumnDefinitions.Clear();
            UsageSummary.Text = "正在统计文件大小…";
            var oldSize = previous is null ? Task.CompletedTask : ShowPreviousUsageAsync(previous, current.Token);
            var result = await Task.Run(() => DirectoryUsage.Read(root, current.Token), current.Token);
            if (current.IsCancellationRequested)
            {
                return;
            }
            var total = result.Bytes.Values.Sum();
            UsageSummary.Text = "文件合计　" + DirectoryUsage.Format(total)
                + (result.Unreadable == 0 ? "" : $"　有 {result.Unreadable} 项暂时无法读取。");
            foreach (var pair in result.Bytes.OrderByDescending(pair => pair.Value))
            {
                var brush = pair.Key switch
                {
                    "录像" => "DeskPrimary", "Worker" => "DeskSecondary", "数据库" => "DeskInfo",
                    "缓存" => "DeskSuccess", "搬机备份" => "DeskWarning", _ => "DeskOther"
                };
                if (pair.Value > 0)
                {
                    var segment = new Border();
                    segment.Bind(Border.BackgroundProperty, this.GetResourceObservable(brush));
                    Grid.SetColumn(segment, UsageBar.ColumnDefinitions.Count);
                    UsageBar.ColumnDefinitions.Add(new ColumnDefinition(new GridLength((double)pair.Value / total, GridUnitType.Star)));
                    UsageBar.Children.Add(segment);
                }
                var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = 9 };
                var dot = new Border { Width = 8, Height = 8, CornerRadius = new(4), VerticalAlignment = VerticalAlignment.Center };
                dot.Bind(Border.BackgroundProperty, this.GetResourceObservable(brush));
                row.Children.Add(dot);
                var label = new TextBlock { Text = pair.Key };
                Grid.SetColumn(label, 1);
                row.Children.Add(label);
                var size = new TextBlock { Text = DirectoryUsage.Format(pair.Value), Classes = { "detail" } };
                Grid.SetColumn(size, 2);
                row.Children.Add(size);
                UsageList.Children.Add(row);
            }
            await oldSize;
        }
        catch (OperationCanceledException) when (current.IsCancellationRequested)
        {
        }
        finally
        {
            if (scan == current)
            {
                scan = null;
                ScanButton.IsEnabled = true;
            }
        }
    }

    private async Task ShowPreviousUsageAsync(string root, CancellationToken token)
    {
        try
        {
            var usage = await Task.Run(() => Directory.Exists(root) ? DirectoryUsage.Read(root, token) : null, token);
            if (!token.IsCancellationRequested)
            {
                var size = usage is null ? "原目录当前不可用。" : "占用 " + DirectoryUsage.Format(usage.Bytes.Values.Sum())
                    + (usage.Unreadable == 0 ? "" : $"，有 {usage.Unreadable} 项暂时无法读取。");
                PreviousText.Text = $"迁移前的副本　{root}\n{size}";
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
    }

    private async void ScanUsage(object? sender, RoutedEventArgs args)
    {
        await RefreshPageAsync();
    }

    private async void OpenDirectory(object? sender, RoutedEventArgs args)
    {
        await ActAsync(async () =>
        {
            if (!await Launcher.LaunchDirectoryInfoAsync(new DirectoryInfo(Root)))
            {
                throw new IOException("系统文件管理器未能打开数据目录。");
            }
        });
    }

    private async void ChangePythonDirectory(object? sender, RoutedEventArgs args)
    {
        await ActAsync(async () =>
        {
            if (await MainWindow.PickDirectoryAsync(this) is { } folder)
            {
                PythonDirectoryText.Text = await runtime.PythonWorkDirectoryAsync(folder);
            }
        });
    }

    private async void ChangeDirectory(object? sender, RoutedEventArgs args)
    {
        await ActAsync(async () =>
        {
            var folder = await MainWindow.PickDirectoryAsync(this);
            if (folder is null)
            {
                return;
            }
            var config = StandaloneFiles.ConfigPath(Path.Combine(folder, "settings.json"));
            var destination = Path.GetDirectoryName(config)!;
            if (string.Equals(config, runtime.ConfigFile, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            {
                Feedback.Text = "已在使用此目录。";
                return;
            }
            var resume = IsResumingMigration(Root, destination);
            var restore = !resume && File.Exists(Path.Combine(destination, StandaloneFiles.MARKER));
            var action = resume ? "继续迁移" : restore ? "切换到已有实例" : "迁移数据";
            var message = restore ? "将停止当前实例，打开所选目录内已有的账号和录像。"
                : resume ? "将停止当前实例，校验目标目录中已复制的数据，继续完成上一次迁移。成功后可单独清理旧副本。"
                : "将停止本机服务，将数据库、录像、Worker 和设置复制到新目录，再从新目录启动。成功后可单独清理旧副本。";
            var activity = await ActivityTextAsync();
            if (!await new ConfirmWindow(action, $"{message}\n\n当前目录　{Root}\n目标目录　{destination}\n\n{activity}", action).ShowDialog<bool>(this))
            {
                return;
            }
            scan?.Cancel();
            status = await owner.ChangeInstanceAsync(() => runtime.SwitchAsync(config));
            await ReadStorageAsync();
            Feedback.Text = restore ? "已打开所选实例。" : "已迁移并从新目录启动。";
        });
    }

    internal static bool IsResumingMigration(string root, string destination)
    {
        var file = Path.Combine(destination, StandaloneFiles.MIGRATION);
        if (!File.Exists(file))
        {
            StandaloneFiles.CheckCandidate(destination);
            return false;
        }
        StandaloneFiles.RejectLink(destination);
        StandaloneFiles.RejectLink(file);
        var journal = StandaloneFiles.Read<MigrationJournal>(file);
        if (journal.Instance != StandaloneFiles.Manifest(root).Id || journal.Source != root)
        {
            throw new IOException("此目录内未完成的迁移属于其他安装。请从对应的原实例继续迁移。");
        }
        return true;
    }

    private async void CleanOldCopy(object? sender, RoutedEventArgs args)
    {
        await ActAsync(async () =>
        {
            if (runtime.PreviousCopy is not { } path ||
                !await new ConfirmWindow("清理旧副本", $"将永久删除迁移留下的旧副本。\n\n{path}", "删除旧副本", destructive: true).ShowDialog<bool>(this))
            {
                return;
            }
            await Task.Run(runtime.CleanPreviousAsync);
            await ReadStorageAsync();
            Feedback.Text = "已清理旧副本。";
        });
    }

    private async Task<string> ActivityTextAsync()
    {
        var activities = await Task.Run(runtime.ActivitiesAsync);
        return activities.Length == 0 ? "当前没有受影响的任务和直播间。" : "受影响的任务和直播间\n" + string.Join("\n", activities);
    }

    private void HidePassword()
    {
        PasswordInput.Text = null;
        PasswordInput.PasswordChar = '●';
        SetRevealButton(false);
    }

    private async Task DisplayAccountAsync(bool reveal)
    {
        var account = await Task.Run(() => runtime.AdminAsync(reveal: reveal));
        if (closed || Tabs.SelectedIndex != 1)
        {
            return;
        }
        EmailInput.Text = account.Email;
        var visible = reveal && account.Password is not null;
        PasswordInput.Text = visible ? account.Password : null;
        PasswordInput.PlaceholderText = account.PasswordChanged ? "密码已在网页中更改" : "••••••••••••";
        PasswordInput.PasswordChar = visible ? '\0' : '●';
        SetRevealButton(visible);
        RevealButton.IsEnabled = CopyPasswordButton.IsEnabled = !account.PasswordChanged;
        AccountHint.Text = account.PasswordChanged ? "当前密码由用户设置。可以在这里重置为新的随机密码。" : "";
        AccountHint.IsVisible = account.PasswordChanged;
    }

    private void SetRevealButton(bool visible)
    {
        var label = visible ? "隐藏密码" : "显示密码";
        RevealIcon.Kind = visible ? MaterialIconKind.EyeOffOutline : MaterialIconKind.EyeOutline;
        ToolTip.SetTip(RevealButton, label);
        AutomationProperties.SetName(RevealButton, label);
    }

    private async void CopyEmail(object? sender, RoutedEventArgs args)
    {
        await ActAsync(() => CopyAsync(EmailInput.Text));
    }

    private async void CopyPassword(object? sender, RoutedEventArgs args)
    {
        await ActAsync(async () => await CopyAsync((await Task.Run(() => runtime.AdminAsync(reveal: true))).Password));
    }

    private async Task CopyAsync(string? value)
    {
        if (string.IsNullOrEmpty(value) || Clipboard is null)
        {
            throw new InvalidOperationException("当前内容无法复制。");
        }
        await Clipboard.SetTextAsync(value);
        Feedback.Text = "已复制到剪贴板。";
    }

    private async void RevealPassword(object? sender, RoutedEventArgs args)
    {
        await ActAsync(() => DisplayAccountAsync(PasswordInput.PasswordChar != '\0'));
    }

    private async void ResetPassword(object? sender, RoutedEventArgs args)
    {
        await ActAsync(async () =>
        {
            if (!await new ConfirmWindow("重置管理员密码", "将生成新的随机密码。这个管理员在其他浏览器中的会话需要重新登录。",
                    "重置密码", destructive: true).ShowDialog<bool>(this))
            {
                return;
            }
            await Task.Run(() => runtime.AdminAsync(reset: true));
            await owner.ChangeInstanceAsync(runtime.StatusAsync);
            await DisplayAccountAsync(true);
            Feedback.Text = "已重置密码并重新登录桌面网页。";
        });
    }

    private void DynamicChanged(object? sender, RoutedEventArgs args)
    {
        if (PortInput is not null)
        {
            PortInput.IsEnabled = DynamicInput.IsChecked != true;
        }
    }

    private void DisplayNetwork(StandaloneStatus current)
    {
        LanInput.IsChecked = current.Network.AllowLan;
        DynamicInput.IsChecked = current.Network.DynamicPort;
        PortInput.Value = current.Network.Port;
        Addresses.Children.Clear();
        if (current.WebPort <= 0)
        {
            Addresses.Children.Add(new TextBlock { Text = "主站尚未就绪。" });
            return;
        }
        AddAddress(IPAddress.Loopback, current.WebPort);
        if (current.Network.AllowLan)
        {
            var addresses = NetworkInterface.GetAllNetworkInterfaces()
                .Where(network => network.OperationalStatus == OperationalStatus.Up && network.NetworkInterfaceType != NetworkInterfaceType.Loopback)
                .SelectMany(network => network.GetIPProperties().UnicastAddresses)
                .Select(value => value.Address)
                .Where(address => address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(address))
                .Distinct().ToArray();
            foreach (var address in addresses)
            {
                AddAddress(address, current.WebPort);
            }
            if (addresses.Length == 0)
            {
                Addresses.Children.Add(new TextBlock { Text = "未检测到局域网 IPv4 地址。", Classes = { "detail" } });
            }
        }
    }

    private void AddAddress(IPAddress address, int port)
    {
        var url = $"http://{address}:{port}/";
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = 10 };
        row.Children.Add(new TextBlock { Text = IPAddress.IsLoopback(address) ? "本机" : "局域网", Classes = { "detail" }, VerticalAlignment = VerticalAlignment.Center });
        var text = new SelectableTextBlock { Text = url, Classes = { "path" }, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(text, 1);
        row.Children.Add(text);
        var copy = new Button { Content = new MaterialIcon { Kind = MaterialIconKind.ContentCopy }, Classes = { "icon" } };
        AutomationProperties.SetName(copy, $"复制地址 {url}");
        ToolTip.SetTip(copy, "复制地址");
        copy.Click += async (_, _) => await ActAsync(() => CopyAsync(url));
        Grid.SetColumn(copy, 2);
        row.Children.Add(copy);
        Addresses.Children.Add(row);
    }

    private async void ApplyNetwork(object? sender, RoutedEventArgs args)
    {
        await ActAsync(async () =>
        {
            var network = new StandaloneNetwork(LanInput.IsChecked == true, DynamicInput.IsChecked == true, decimal.ToInt32(PortInput.Value ?? 9089));
            if (status?.Network == network)
            {
                Feedback.Text = "网络设置已是当前值。";
                return;
            }
            var activity = await ActivityTextAsync();
            if (!await new ConfirmWindow("应用网络设置", "主站将按选定的地址和端口重新启动。\n\n" + activity, "应用并重启").ShowDialog<bool>(this))
            {
                return;
            }
            status = await owner.ChangeInstanceAsync(() => runtime.ChangeNetworkAsync(network));
            DisplayNetwork(status);
            Feedback.Text = "网络设置已生效。";
        });
    }

    private async void PollWorkers(object? sender, EventArgs args)
    {
        if (Tabs.SelectedIndex == 3 && !busy && !refreshing && !closed)
        {
            await RefreshPageAsync();
        }
    }

    private async Task ReadWorkersAsync()
    {
        if (refreshing || busy)
        {
            return;
        }
        refreshing = true;
        try
        {
            var current = await Task.Run(runtime.StatusAsync);
            if (!closed && !busy && Tabs.SelectedIndex == 3)
            {
                DisplayWorkers(current);
            }
        }
        finally
        {
            refreshing = false;
        }
    }

    private void DisplayWorkers(StandaloneStatus current)
    {
        status = current;
        ServerState.Text = StateText(current.State) + (current.Error is null ? "" : "\n" + current.Error);
        foreach (var obsolete in workerRows.Keys.Except(current.Workers.Select(worker => worker.Kind), StringComparer.OrdinalIgnoreCase).ToArray())
        {
            WorkersList.Children.Remove(workerRows[obsolete]);
            workerRows.Remove(obsolete);
        }
        foreach (var worker in current.Workers)
        {
            if (!workerRows.TryGetValue(worker.Kind, out var row))
            {
                row = new(worker.Kind, RestartAsync, SetWorkerEnabledAsync);
                workerRows.Add(worker.Kind, row);
                WorkersList.Children.Add(row);
            }
            row.Update(worker);
        }
    }

    internal static string StateText(string state) => state switch
    {
        "ready" => "运行正常", "degraded" => "部分组件异常", "running" => "运行中", "starting" => "正在启动",
        "backoff" => "等待自动重试", "failed" => "启动失败", "stopped" => "已停止", _ => state
    };

    private async void RetryServer(object? sender, RoutedEventArgs args)
    {
        await RestartAsync("server", "主站", true);
    }

    private async void RetryDatabase(object? sender, RoutedEventArgs args)
    {
        await RestartAsync("database", "数据库", true);
    }

    private async Task RestartAsync(string component, string title, bool confirm)
    {
        await ActAsync(async () =>
        {
            if (confirm && !await new ConfirmWindow("重启" + title, "正在处理的任务可能会暂时中断。", "重启").ShowDialog<bool>(this))
            {
                return;
            }
            DisplayWorkers(await owner.RetryComponentAsync(component));
            Feedback.Text = "已重新启动" + title + "。";
        });
    }

    private async Task SetWorkerEnabledAsync(string kind, string title, bool enabled)
    {
        await ActAsync(async () =>
        {
            if (!enabled)
            {
                var impact = kind == "recording" ? "此 Worker 负责的房间会停止录制。" : "正在执行的任务可能会中断。";
                if (!await new ConfirmWindow($"停止{title} Worker", impact + "再次启动前，它将保持停止。", "停止").ShowDialog<bool>(this))
                {
                    return;
                }
            }
            DisplayWorkers(await owner.SetWorkerEnabledAsync(kind, enabled));
            Feedback.Text = enabled ? $"已启用{title} Worker。" : $"已停止{title} Worker。";
        });
    }

    private void UpdateChanged()
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (!closed)
            {
                DisplayUpdates();
            }
        });
    }

    private void DisplayCloseBehavior()
    {
        CloseBehaviorInput.SelectedItem = CloseBehaviorInput.Items.OfType<ComboBoxItem>()
            .First(item => Equals(item.Tag, closePreferences.Behavior));
    }

    private async void SetCloseBehavior(object? sender, SelectionChangedEventArgs args)
    {
        if (loading || CloseBehaviorInput.SelectedItem is not ComboBoxItem { Tag: DesktopCloseBehavior selected }
            || selected == closePreferences.Behavior)
        {
            return;
        }
        await ActAsync(async () =>
        {
            try
            {
                await Task.Run(() => closePreferences.Set(selected));
                Feedback.Text = "已保存退出行为。";
            }
            catch (Exception error)
            {
                DisplayCloseBehavior();
                throw new IOException("无法保存退出行为。" + error.Message, error);
            }
        });
    }

    private void DisplayUpdates()
    {
        displayingUpdates = true;
        VersionText.Text = $"版本 {updates.CurrentVersion}　{System.Runtime.InteropServices.RuntimeInformation.RuntimeIdentifier}";
        AutoUpdates.IsChecked = updates.Automatic;
        UpdateState.Text = updates.Description();
        CheckButton.IsEnabled = !updates.Checking;
        ReleaseButton.IsVisible = updates.ReleasePage is not null;
        displayingUpdates = false;
    }

    private async void SetAutoUpdates(object? sender, RoutedEventArgs args)
    {
        if (loading || displayingUpdates)
        {
            return;
        }
        await ActAsync(async () =>
        {
            await updates.SetAutomaticAsync(AutoUpdates.IsChecked == true);
            if (updates.Automatic)
            {
                await updates.CheckAsync(false);
            }
        });
    }

    private async void CheckUpdates(object? sender, RoutedEventArgs args)
    {
        await updates.CheckAsync(true);
    }

    private async void OpenRelease(object? sender, RoutedEventArgs args)
    {
        await ActAsync(async () =>
        {
            if (updates.ReleasePage is { } page && !await Launcher.LaunchUriAsync(page))
            {
                throw new IOException("无法打开版本发布页。");
            }
        });
    }

    private void CloseDialog(object? sender, RoutedEventArgs args)
    {
        Close();
    }
}
