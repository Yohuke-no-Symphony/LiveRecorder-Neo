using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.Styling;
using Material.Icons;

namespace Yohuke.LiveRecorder.Standalone;

internal partial class MainWindow : Window
{
    private readonly DesktopRuntime runtime = new();
    private readonly DesktopUpdates updates = new();
    private readonly DesktopClosePreferences closePreferences = new();
    private readonly SemaphoreSlim operation = new(1);
    private readonly DispatcherTimer updateTimer = new() { Interval = TimeSpan.FromHours(1) };
    private readonly DispatcherTimer healthTimer = new() { Interval = TimeSpan.FromSeconds(5) };
    private readonly string[] arguments;
    private DesktopBrowser? browser;
    private Task pendingExports = Task.CompletedTask;
    private SettingsWindow? settings;
    private CloseChoiceWindow? closeChoice;
    private bool closing;
    private string? requestedConfig;
    private StandaloneNetwork? requestedNetwork;
    private StandaloneWorkerPreferences? requestedWorkerPreferences;
    private bool reconnect;
    private bool checkingHealth;
    private bool previousServerFailure;
    private string? loadedFolder;

    internal bool HasStopped { get; private set; }

    public MainWindow() : this([])
    {
    }

    internal MainWindow(string[] arguments)
    {
        this.arguments = arguments;
        InitializeComponent();
        runtime.Progress += message => Dispatcher.UIThread.Post(() =>
        {
            if (!closing && StartupProgress.IsVisible)
            {
                ShowActivity(message);
            }
        });
        updates.Changed += () => Dispatcher.UIThread.Post(() => UpdateButton.IsVisible = updates.AvailableVersion is not null);
        updateTimer.Tick += async (_, _) => await updates.CheckAsync(false);
        healthTimer.Tick += CheckHealth;
        Opened += OnOpened;
        Closing += OnClosing;
        SizeChanged += (_, _) => Classes.Set("compact", Bounds.Width < 600);
    }

    private async void OnOpened(object? sender, EventArgs args)
    {
        Opened -= OnOpened;
        updateTimer.Start();
        healthTimer.Start();
        _ = updates.CheckAsync(false);
        try
        {
            var explicitConfig = DesktopRuntime.ParseConfig(arguments);
            requestedConfig = explicitConfig ?? DesktopRuntime.LastConfig;
            if (requestedConfig is null)
            {
                return;
            }
            FolderInput.Text = Path.GetDirectoryName(requestedConfig);
            LoadSetupOptions(FolderInput.Text);
            if (explicitConfig is null && !File.Exists(requestedConfig))
            {
                ShowActivity("上次使用的数据目录暂不可用。连接原磁盘后重试，或选择其他目录。", true);
                return;
            }
            if (!WorkerSetup.IsVisible)
            {
                await OpenInstanceAsync();
            }
        }
        catch (Exception error)
        {
            ShowSetupError(error);
        }
    }

    private void FolderChanged(object? sender, TextChangedEventArgs args)
    {
        if (PortInput is not null && WorkerSetup is not null)
        {
            try
            {
                LoadSetupOptions(FolderInput.Text);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
            {
                ShowActivity(error.Message, true);
            }
        }
    }

    private void LoadSetupOptions(string? folder)
    {
        folder = folder?.Trim();
        if (string.IsNullOrEmpty(folder) || !Path.IsPathFullyQualified(folder))
        {
            WorkerSetup.IsVisible = true;
            return;
        }
        WorkerSetup.IsVisible = StandaloneWorkerPreferences.NeedsInitialSelection(folder);
        if (folder == loadedFolder)
        {
            return;
        }
        var network = StandaloneNetwork.Load(folder);
        if (WorkerSetup.IsVisible)
        {
            var workers = StandaloneWorkerPreferences.Load(folder);
            foreach (var choice in WorkerChoices.Children.OfType<CheckBox>())
            {
                choice.IsChecked = workers.IsEnabled((string)choice.Tag!);
            }
        }
        LanInput.IsChecked = network.AllowLan;
        DynamicInput.IsChecked = network.DynamicPort;
        PortInput.Value = network.Port;
        loadedFolder = folder;
        UpdateNetworkSummary();
    }

    private async void BrowseSetup(object? sender, RoutedEventArgs args)
    {
        try
        {
            var directory = await PickDirectoryAsync(this);
            if (directory is not null)
            {
                FolderInput.Text = directory;
                LoadSetupOptions(directory);
            }
        }
        catch (Exception error)
        {
            ShowSetupError(error);
        }
    }

    private void DynamicChanged(object? sender, RoutedEventArgs args)
    {
        if (PortInput is not null)
        {
            PortInput.IsEnabled = DynamicInput.IsChecked != true;
            UpdateNetworkSummary();
        }
    }

    private void NetworkInputChanged(object? sender, RoutedEventArgs args) => UpdateNetworkSummary();

    private void UpdateNetworkSummary()
    {
        if (NetworkSummary is not null && PortInput is not null)
        {
            var access = LanInput.IsChecked == true ? "局域网" : "仅本机";
            var port = DynamicInput.IsChecked == true ? "自动端口" : $"{PortInput.Value ?? 9089:0}";
            NetworkSummary.Text = $"{access} · {port}";
        }
    }

    private async void StartSetup(object? sender, RoutedEventArgs args)
    {
        try
        {
            ApplySetupInputs();
            await OpenInstanceAsync();
        }
        catch (Exception error)
        {
            ShowSetupError(error);
        }
    }

    private async void RetrySetup(object? sender, RoutedEventArgs args)
    {
        try
        {
            if (reconnect)
            {
                await ChangeInstanceAsync(runtime.StatusAsync);
            }
            else
            {
                ApplySetupInputs();
                await OpenInstanceAsync();
            }
        }
        catch (Exception error)
        {
            ShowSetupError(error);
        }
    }

    private void ApplySetupInputs()
    {
        var directory = FolderInput.Text?.Trim();
        if (string.IsNullOrEmpty(directory) || !Path.IsPathFullyQualified(directory))
        {
            throw new InvalidOperationException("请选择数据目录或输入完整路径。");
        }
        requestedConfig = Path.Combine(Path.GetFullPath(directory), "settings.json");
        requestedNetwork = new(LanInput.IsChecked == true, DynamicInput.IsChecked == true, decimal.ToInt32(PortInput.Value ?? 9089));
        requestedWorkerPreferences = WorkerSetup.IsVisible ? new StandaloneWorkerPreferences
        {
            DisabledKinds = [.. WorkerChoices.Children.OfType<CheckBox>()
                .Where(choice => choice.IsChecked != true).Select(choice => (string)choice.Tag!)]
        } : null;
    }

    private async Task OpenInstanceAsync()
    {
        if (requestedConfig is null)
        {
            return;
        }
        await ChangeInstanceAsync(() => runtime.StartAsync(requestedConfig, requestedNetwork, requestedWorkerPreferences));
    }

    internal async Task<StandaloneStatus> ChangeInstanceAsync(Func<Task<StandaloneStatus>> change)
    {
        await operation.WaitAsync();
        try
        {
            if (closing)
            {
                throw new OperationCanceledException();
            }
            DropBrowser();
            ShowProgress("正在准备夜半录播");
            await pendingExports;
            reconnect = false;
            var status = await Task.Run(change);
            if (status.State is not ("ready" or "degraded"))
            {
                throw new InvalidOperationException(status.Error ?? "本机服务尚未就绪。");
            }
            requestedConfig = runtime.ConfigFile;
            requestedNetwork = null;
            requestedWorkerPreferences = null;
            var folder = Path.GetDirectoryName(requestedConfig);
            if (folder is not null)
            {
                FolderInput.Text = folder;
                loadedFolder = folder;
                LanInput.IsChecked = status.Network.AllowLan;
                DynamicInput.IsChecked = status.Network.DynamicPort;
                PortInput.Value = status.Network.Port;
            }
            if (!closing)
            {
                reconnect = true;
                await ShowBrowserAsync(status);
                reconnect = false;
                previousServerFailure = false;
            }
            return status;
        }
        catch (Exception error)
        {
            if (!closing)
            {
                ShowSetupError(error);
            }
            throw;
        }
        finally
        {
            operation.Release();
        }
    }

    internal Task<StandaloneStatus> RetryComponentAsync(string component) =>
        ChangeComponentAsync(() => runtime.RetryAsync(component), component is "server" or "database" || browser is null);

    internal Task<StandaloneStatus> SetWorkerEnabledAsync(string kind, bool enabled) =>
        ChangeComponentAsync(() => runtime.SetWorkerEnabledAsync(kind, enabled), reloadBrowser: false);

    private async Task<StandaloneStatus> ChangeComponentAsync(Func<Task> change, bool reloadBrowser)
    {
        async Task<StandaloneStatus> ChangeAsync()
        {
            await change();
            return await runtime.StatusAsync();
        }
        if (reloadBrowser)
        {
            return await ChangeInstanceAsync(ChangeAsync);
        }
        await operation.WaitAsync();
        try
        {
            var status = await Task.Run(ChangeAsync);
            UpdateShellState(status);
            return status;
        }
        finally
        {
            operation.Release();
        }
    }

    private async Task ShowBrowserAsync(StandaloneStatus status)
    {
        var config = runtime.ConfigFile ?? throw new InvalidOperationException("缺少当前实例设置路径。");
        var next = new DesktopBrowser(this, config, status.WebPort, () => Task.Run(runtime.SessionAsync), ShowNotice, BrowserFailed);
        browser = next;
        next.ThemeChanged += dark =>
        {
            if (browser == next && !closing)
            {
                RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light;
            }
        };
        next.View.NavigationCompleted += (_, _) => Dispatcher.UIThread.Post(UpdateNavigation);
        BrowserHost.Content = next.View;
        ShowActivity("正在登录本机网页…");
        await next.OpenAsync();
        if (closing || browser != next)
        {
            return;
        }
        SetupSurface.IsVisible = false;
        SettingsButton.IsEnabled = true;
        NavigationBar.IsVisible = true;
        StatusBar.IsVisible = true;
        SettingsButton.IsVisible = true;
        UpdateShellState(status);
        UpdateNavigation();
        ShowNotice(null);
    }

    private void BrowserFailed(DesktopBrowser failed, string message)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (browser == failed && !closing)
            {
                reconnect = true;
                ShowSetupError(new InvalidOperationException(message));
            }
        });
    }

    private async void CheckHealth(object? sender, EventArgs args)
    {
        if (checkingHealth || closing || operation.CurrentCount == 0 || (browser is null && !previousServerFailure))
        {
            return;
        }
        checkingHealth = true;
        UpdateNavigation();
        var serverReady = false;
        var original = browser;
        try
        {
            var status = await Task.Run(runtime.StatusAsync);
            if (original != browser || closing || operation.CurrentCount == 0)
            {
                return;
            }
            UpdateShellState(status);
            if (status.State is not ("ready" or "degraded"))
            {
                previousServerFailure = true;
                ShowSetupError(new IOException(status.Error ?? "本机主站正在恢复。"));
            }
            else if (previousServerFailure || original?.Port != status.WebPort)
            {
                serverReady = true;
                previousServerFailure = false;
                await ChangeInstanceAsync(runtime.StatusAsync);
            }
        }
        catch (Exception error)
        {
            if (!closing && operation.CurrentCount > 0 && (original == browser || serverReady))
            {
                previousServerFailure = !serverReady;
                ShowSetupError(error);
            }
        }
        finally
        {
            checkingHealth = false;
        }
    }

    private void DropBrowser()
    {
        StatusBar.IsVisible = false;
        SettingsButton.IsVisible = false;
        NavigationBar.IsVisible = false;
        RequestedThemeVariant = ThemeVariant.Default;
        if (browser is { } previous)
        {
            previous.Dispose();
            pendingExports = Task.WhenAll(pendingExports, previous.FinishExportsAsync());
        }
        browser = null;
        BrowserHost.Content = null;
    }

    private void UpdateShellState(StandaloneStatus status)
    {
        var enabled = status.Workers.Count(worker => worker.Enabled);
        var online = status.Workers.Count(worker => worker.Online);
        var degraded = status.State == "degraded";
        ShellState.Text = degraded ? $"本机 · Worker {online}/{enabled} 在线" : "本机运行中";
        StateDot.Classes.Set("warning", degraded);
        ToolTip.SetTip(ShellState, status.Error ?? $"网页端口 {status.WebPort} · {online} 个 Worker 在线");
    }

    private void UpdateNavigation()
    {
        BackButton.IsEnabled = browser?.View.CanGoBack == true;
        ForwardButton.IsEnabled = browser?.View.CanGoForward == true;
    }

    private void GoBack(object? sender, RoutedEventArgs args) => browser?.View.GoBack();
    private void GoForward(object? sender, RoutedEventArgs args) => browser?.View.GoForward();
    private void RefreshPage(object? sender, RoutedEventArgs args) => browser?.View.Refresh();

    private void ShowProgress(string title)
    {
        SetupSurface.IsVisible = true;
        SetupInputs.IsVisible = false;
        WizardActions.IsVisible = false;
        RetryButton.IsVisible = false;
        StartupProgress.IsVisible = true;
        SetupDescription.IsVisible = false;
        SetupTitle.Text = title;
        ShowActivity(null);
        SettingsButton.IsEnabled = false;
        ShowNotice(null);
    }

    private void ShowActivity(string? message, bool error = false)
    {
        ProgressText.Text = message;
        ActivityPanel.IsVisible = !string.IsNullOrWhiteSpace(message);
        ActivityIcon.Kind = error ? MaterialIconKind.AlertCircleOutline : MaterialIconKind.ProgressClock;
        ActivityIcon.Classes.Set("error", error);
        ActivityPanel.Classes.Set("error", error);
    }

    private void ShowSetupError(Exception error)
    {
        if (closing)
        {
            return;
        }
        DropBrowser();
        SetupSurface.IsVisible = true;
        SetupTitle.Text = reconnect ? "网页连接失败" : "无法打开本机实例";
        SetupDescription.IsVisible = !reconnect;
        SetupInputs.IsVisible = !reconnect;
        StartupProgress.IsVisible = false;
        WizardActions.IsVisible = true;
        StartButton.IsVisible = !reconnect;
        StartLabel.Text = "应用并重试";
        RetryButton.IsVisible = reconnect;
        RetryButton.IsDefault = reconnect;
        SettingsButton.IsVisible = runtime.ConfigFile is not null;
        if (error.Message.Contains("端口", StringComparison.Ordinal) || error.Message.Contains("address", StringComparison.OrdinalIgnoreCase))
        {
            NetworkOptions.IsChecked = true;
        }
        SettingsButton.IsEnabled = runtime.ConfigFile is not null;
        ShowActivity(error.Message, true);
    }

    private void ShowNotice(string? text)
    {
        Notice.Text = text;
        NoticePanel.IsVisible = !string.IsNullOrEmpty(text);
    }

    private void DismissNotice(object? sender, RoutedEventArgs args) => ShowNotice(null);

    private void ExpandNetwork(object? sender, RoutedEventArgs args)
    {
        var expanded = NetworkOptions.IsChecked == true;
        NetworkControls.IsVisible = expanded;
        NetworkChevron.Kind = expanded ? MaterialIconKind.ChevronUp : MaterialIconKind.ChevronDown;
    }

    private async void OpenSettings(object? sender, RoutedEventArgs args)
    {
        await ShowSettingsAsync(0);
    }

    private async void OpenUpdates(object? sender, RoutedEventArgs args)
    {
        await ShowSettingsAsync(4);
    }

    private async Task ShowSettingsAsync(int page)
    {
        if (settings is not null)
        {
            settings.Activate();
            return;
        }
        try
        {
            settings = new(this, runtime, updates, closePreferences, page);
            await settings.ShowDialog(this);
        }
        catch (Exception error)
        {
            ShowNotice(error.Message);
        }
        finally
        {
            settings = null;
        }
    }

    internal static async Task<string?> PickDirectoryAsync(Window owner)
    {
        var items = await owner.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "选择数据目录" });
        return items.FirstOrDefault()?.TryGetLocalPath();
    }

    private async void OnClosing(object? sender, WindowClosingEventArgs args)
    {
        if (HasStopped)
        {
            return;
        }
        args.Cancel = true;
        if (args.CloseReason is WindowCloseReason.ApplicationShutdown or WindowCloseReason.OSShutdown || !IsVisible)
        {
            await RequestExitAsync();
            return;
        }
        if (closing)
        {
            return;
        }
        if (closeChoice is not null || OwnedWindows.Any(child => child.IsVisible))
        {
            RestoreFromTray();
            return;
        }
        try
        {
            DesktopCloseBehavior? choice = closePreferences.Behavior;
            if (choice == DesktopCloseBehavior.Ask)
            {
                closeChoice = new CloseChoiceWindow();
                try
                {
                    choice = await closeChoice.ShowDialog<DesktopCloseBehavior?>(this);
                }
                finally
                {
                    closeChoice = null;
                }
            }
            if (choice == DesktopCloseBehavior.MinimizeToTray && !closing)
            {
                Hide();
            }
            else if (choice == DesktopCloseBehavior.Exit)
            {
                await RequestExitAsync();
            }
        }
        catch (Exception error)
        {
            ShowNotice(error.Message);
        }
    }

    internal void RestoreFromTray()
    {
        if (HasStopped)
        {
            return;
        }
        if (!IsVisible)
        {
            Show();
        }
        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }
        Window target = this;
        while (target.OwnedWindows.LastOrDefault(child => child.IsVisible) is { } dialog)
        {
            target = dialog;
        }
        target.Activate();
    }

    internal async Task RequestExitAsync()
    {
        if (closing || HasStopped)
        {
            return;
        }
        closing = true;
        try
        {
            closeChoice?.Close();
            if (settings is not null)
            {
                await settings.FinishBeforeShutdownAsync();
            }
            updateTimer.Stop();
            healthTimer.Stop();
            DropBrowser();
            ShowProgress("正在关闭夜半录播");
            if (!IsVisible)
            {
                RestoreFromTray();
            }
            await operation.WaitAsync();
            try
            {
                await pendingExports;
                await Task.Run(async () =>
                {
                    await runtime.StopAsync();
                    await runtime.DisposeAsync();
                });
            }
            finally
            {
                operation.Release();
            }
            HasStopped = true;
        }
        catch (Exception error)
        {
            closing = false;
            updateTimer.Start();
            healthTimer.Start();
            RestoreFromTray();
            ShowSetupError(error);
            return;
        }
        Close();
    }
}
