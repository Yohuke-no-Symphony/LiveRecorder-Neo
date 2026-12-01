using System.Net;
using System.Security.Cryptography;
using System.Text;
using Avalonia.Controls;
using Avalonia.Platform;

namespace Yohuke.LiveRecorder.Standalone;

internal sealed class DesktopBrowser : IDisposable
{
    private const int COOKIE_CHUNK_LENGTH = 3400;
    private readonly Uri origin;
    private readonly Func<Task<string>> session;
    private readonly Action<string?> notice;
    private readonly Action<DesktopBrowser, string> failed;
    private readonly CancellationTokenSource lifetime = new();
    private readonly TaskCompletionSource ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource pageReady = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly BrowserDownloads downloads;
    private readonly Window owner;
    private bool disposed;

    internal NativeWebView View { get; } = new();
    internal int Port => origin.Port;
    internal Task FinishExportsAsync() => downloads.FinishAsync();
    internal event Action<bool>? ThemeChanged;

    internal DesktopBrowser(Window owner, string config, int port, Func<Task<string>> session, Action<string?> notice,
        Action<DesktopBrowser, string> failed)
    {
        this.owner = owner;
        this.session = session;
        this.notice = notice;
        this.failed = failed;
        origin = new($"http://127.0.0.1:{port}/");
        var instance = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(config))));
        View.AdapterPreference = OperatingSystem.IsWindows() ? [WebViewAdapterType.WebView2] : [WebViewAdapterType.WkWebView];
        View.EnvironmentRequested += (_, options) =>
        {
#if DEBUG
            options.EnableDevTools = true;
#else
            options.EnableDevTools = false;
#endif
            if (options is WindowsWebView2EnvironmentRequestedEventArgs windows)
            {
                windows.IsInPrivateModeEnabled = true;
                windows.UserDataFolder = Path.Combine(DesktopUpdates.PreferenceDirectory, "WebView2", instance);
            }
            if (options is AppleWKWebViewEnvironmentRequestedEventArgs mac)
            {
                mac.NonPersistentDataStore = true;
            }
        };
        downloads = new(View, owner, origin, notice, lifetime.Token);
        downloads.ThemeChanged += dark => ThemeChanged?.Invoke(dark);
        View.AdapterCreated += (_, _) => ready.TrySetResult();
        View.NavigationStarted += NavigationStarted;
        View.NewWindowRequested += NewWindowRequested;
        View.NavigationCompleted += NavigationCompleted;
        View.ProcessTerminated += (_, _) => Fail("网页进程已退出，请重新连接网页。");
    }

    internal async Task OpenAsync()
    {
        try
        {
            await ready.Task.WaitAsync(TimeSpan.FromSeconds(25), lifetime.Token);
        }
        catch (TimeoutException)
        {
            throw new InvalidOperationException(OperatingSystem.IsWindows()
                ? "无法启动嵌入式浏览器。请修复 Microsoft Edge WebView2 运行时后重试。"
                : "无法启动系统 WebKit 浏览器，请重新打开应用。");
        }
        var cookies = View.TryGetCookieManager() ?? throw new InvalidOperationException("嵌入式浏览器未提供原生 Cookie 存储。");
        var ticket = await session();
        lifetime.Token.ThrowIfCancellationRequested();
        var expected = SessionCookies(ticket, origin.Host);
        foreach (var cookie in expected)
        {
            cookies.AddOrUpdateCookie(cookie);
        }
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(8));
        try
        {
            while (true)
            {
                var stored = await cookies.GetCookiesAsync().WaitAsync(timeout.Token);
                if (expected.All(item => stored.Any(cookie => cookie.Name == item.Name && cookie.Value == item.Value)))
                {
                    break;
                }
                await Task.Delay(40, timeout.Token);
            }
        }
        catch (OperationCanceledException) when (!lifetime.IsCancellationRequested)
        {
            throw new InvalidOperationException("浏览器未能保存本机登录会话，请重试。");
        }
        View.Navigate(origin);
        try
        {
            await pageReady.Task.WaitAsync(TimeSpan.FromSeconds(22), lifetime.Token);
        }
        catch (TimeoutException)
        {
            throw new InvalidOperationException("主站已启动，但内嵌页面未能显示。请检查安装包内的 WebUI 后重新连接。");
        }
    }

    private static List<Cookie> SessionCookies(string ticket, string host)
    {
        var count = (ticket.Length + COOKIE_CHUNK_LENGTH - 1) / COOKIE_CHUNK_LENGTH;
        var result = new List<Cookie> { new("lr.session", count <= 1 ? ticket : "chunks-" + count, "/", host) { HttpOnly = true } };
        if (count > 1)
        {
            for (var index = 0; index < count; index++)
            {
                var start = index * COOKIE_CHUNK_LENGTH;
                var part = ticket.Substring(start, Math.Min(COOKIE_CHUNK_LENGTH, ticket.Length - start));
                result.Add(new Cookie("lr.sessionC" + (index + 1), part, "/", host) { HttpOnly = true });
            }
        }
        return result;
    }

    private void NavigationStarted(object? sender, WebViewNavigationStartingEventArgs args)
    {
        if (args.Request?.OriginalString == "about:blank")
        {
            args.Cancel = pageReady.Task.IsCompletedSuccessfully;
            return;
        }
        if (IsLocal(args.Request))
        {
            if (downloads.TryDownload(args.Request!))
            {
                args.Cancel = true;
            }
            return;
        }
        args.Cancel = true;
        _ = OpenExternalAsync(args.Request);
    }

    private void NewWindowRequested(object? sender, WebViewNewWindowRequestedEventArgs args)
    {
        args.Handled = true;
        if (IsLocal(args.Request))
        {
            if (!downloads.TryDownload(args.Request!))
            {
                View.Navigate(args.Request!);
            }
            return;
        }
        _ = OpenExternalAsync(args.Request);
    }

    private async void NavigationCompleted(object? sender, WebViewNavigationCompletedEventArgs args)
    {
        if (disposed || !IsLocal(args.Request))
        {
            return;
        }
        if (!args.IsSuccess)
        {
            Fail("网页加载失败，请确认本机主站运行正常后重新连接。");
            return;
        }
        try
        {
            await downloads.AttachAsync();
            if (!pageReady.Task.IsCompleted)
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
                timeout.CancelAfter(TimeSpan.FromSeconds(16));
                do
                {
                    var mounted = await View.InvokeScript("document.querySelector('#app')?.childElementCount > 0").WaitAsync(timeout.Token);
                    if (string.Equals(mounted?.Trim('"'), "true", StringComparison.OrdinalIgnoreCase))
                    {
                        pageReady.TrySetResult();
                        return;
                    }
                    await Task.Delay(125, timeout.Token);
                } while (!timeout.IsCancellationRequested);
                Fail("主站没有显示录播页面，请检查安装包内的 WebUI 后重新连接。");
            }
        }
        catch (OperationCanceledException) when (!disposed)
        {
            Fail("主站没有显示录播页面，请检查安装包内的 WebUI 后重新连接。");
        }
        catch (Exception error) when (!disposed)
        {
            Fail("网页初始化失败。" + error.Message);
        }
        catch (Exception) when (disposed)
        {
        }
    }

    private void Fail(string message)
    {
        if (disposed)
        {
            return;
        }
        if (!pageReady.TrySetException(new IOException(message)))
        {
            failed(this, message);
        }
    }

    private bool IsLocal(Uri? url)
    {
        return url is { IsAbsoluteUri: true, UserInfo.Length: 0 }
            && Uri.Compare(origin, url, UriComponents.SchemeAndServer, UriFormat.UriEscaped, StringComparison.OrdinalIgnoreCase) == 0;
    }

    private async Task OpenExternalAsync(Uri? url)
    {
        if (url is not { IsAbsoluteUri: true, Scheme: "http" or "https", UserInfo.Length: 0 })
        {
            return;
        }
        try
        {
            if (!await owner.Launcher.LaunchUriAsync(url))
            {
                notice("系统未能打开链接。");
            }
        }
        catch (Exception error)
        {
            notice(error.Message);
        }
    }

    public void Dispose()
    {
        if (!disposed)
        {
            disposed = true;
            lifetime.Cancel();
            downloads.Detach();
            View.Stop();
            lifetime.Dispose();
        }
    }
}
