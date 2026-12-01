using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Avalonia.Controls;
using Avalonia.Platform.Storage;

namespace Yohuke.LiveRecorder.Standalone;

internal sealed partial class BrowserDownloads
{
    private const int CHUNK_BYTES = 49152;
    private readonly NativeWebView view;
    private readonly Window owner;
    private readonly Uri origin;
    private readonly Action<string?> notice;
    private readonly CancellationToken lifetime;
    private readonly SemaphoreSlim dialogs = new(1);
    private readonly HashSet<Task> saving = [];
    private readonly string bridgeToken = Guid.NewGuid().ToString("N");
    private readonly string script;
    private Guid activeId;
    private long nextOffset;
    private TaskCompletionSource<byte[]>? pendingChunk;
    internal event Action<bool>? ThemeChanged;

    internal BrowserDownloads(NativeWebView view, Window owner, Uri origin, Action<string?> notice, CancellationToken lifetime)
    {
        this.view = view;
        this.owner = owner;
        this.origin = origin;
        this.notice = notice;
        this.lifetime = lifetime;
        using var stream = typeof(BrowserDownloads).Assembly.GetManifestResourceStream(
            "Yohuke.LiveRecorder.Standalone.Browser.downloads.js") ?? throw new InvalidOperationException("缺少文件导出组件。");
        using var reader = new StreamReader(stream);
        script = reader.ReadToEnd() + "(" + JsonSerializer.Serialize(bridgeToken) + ")";
        view.WebMessageReceived += Receive;
    }

    internal Task AttachAsync()
    {
        return view.InvokeScript(script);
    }

    internal void Detach()
    {
        view.WebMessageReceived -= Receive;
    }

    internal Task FinishAsync() => Task.WhenAll(saving.ToArray());

    [GeneratedRegex(@"^/api/(?:sessions/[^/]+/segments/[^/]+/download|clips/[^/]+(?:/share/[^/]+)?/download|jobs/[^/]+/outputs/[0-9]+)$", RegexOptions.CultureInvariant)]
    private static partial Regex DownloadPath();

    internal bool TryDownload(Uri url)
    {
        if (!url.IsAbsoluteUri || url.UserInfo.Length > 0 || origin.Scheme != url.Scheme || origin.Host != url.Host
            || origin.Port != url.Port || !DownloadPath().IsMatch(url.AbsolutePath))
        {
            return false;
        }
        Queue(() => SaveUrlAsync(url));
        return true;
    }

    private void Receive(object? sender, WebMessageReceivedEventArgs args)
    {
        if (lifetime.IsCancellationRequested || args.Body is not { Length: > 0 and < 80000 })
        {
            return;
        }
        try
        {
            using var document = JsonDocument.Parse(args.Body);
            var item = document.RootElement;
            if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("token", out var token)
                || token.GetString() != bridgeToken || !item.TryGetProperty("kind", out var type))
            {
                return;
            }
            var kind = type.GetString();
            if (kind == "appearance")
            {
                if (item.TryGetProperty("dark", out var dark) && dark.ValueKind is JsonValueKind.True or JsonValueKind.False)
                {
                    ThemeChanged?.Invoke(dark.GetBoolean());
                }
                return;
            }
            if (kind == "url")
            {
                if (Uri.TryCreate(item.GetProperty("href").GetString(), UriKind.Absolute, out var url))
                {
                    TryDownload(url);
                }
                return;
            }
            if (!Guid.TryParseExact(item.GetProperty("id").GetString(), "D", out var id))
            {
                return;
            }
            if (kind == "file")
            {
                var size = item.GetProperty("size").GetInt64();
                var name = item.GetProperty("name").GetString();
                if (size >= 0)
                {
                    Queue(() => SaveBlobAsync(id, size, name));
                }
            }
            else if (id == activeId && pendingChunk is not null)
            {
                if (kind == "error")
                {
                    pendingChunk.TrySetException(new IOException("网页无法继续读取导出文件。"));
                }
                else if (kind == "chunk" && item.GetProperty("offset").GetInt64() == nextOffset)
                {
                    pendingChunk.TrySetResult(Convert.FromBase64String(item.GetProperty("data").GetString()!));
                }
            }
        }
        catch (Exception error) when (error is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            pendingChunk?.TrySetException(new InvalidDataException("网页提供了无效的导出数据。", error));
        }
    }

    private void Queue(Func<Task> save)
    {
        saving.RemoveWhere(task => task.IsCompleted);
        saving.Add(RunAsync(save));
    }

    private async Task RunAsync(Func<Task> save)
    {
        try
        {
            await dialogs.WaitAsync(lifetime);
            try
            {
                await save();
            }
            finally
            {
                dialogs.Release();
            }
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested)
        {
        }
        catch (Exception error)
        {
            notice("文件保存失败。" + error.Message);
        }
    }

    private async Task SaveUrlAsync(Uri url)
    {
        var manager = view.TryGetCookieManager() ?? throw new InvalidOperationException("无法读取本机网页会话。");
        using var handler = new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false };
        foreach (var cookie in await manager.GetCookiesAsync().WaitAsync(lifetime))
        {
            var sessionChunk = cookie.Name.StartsWith("lr.sessionC", StringComparison.Ordinal)
                && int.TryParse(cookie.Name.AsSpan("lr.sessionC".Length), out var chunk) && chunk > 0;
            if ((cookie.Name is "lr.session" or "lr.clip-share" || sessionChunk) && cookie.Domain.TrimStart('.') == origin.Host)
            {
                handler.CookieContainer.Add(new Cookie(cookie.Name, cookie.Value, cookie.Path, origin.Host)
                    { HttpOnly = true, Secure = cookie.Secure, Expires = cookie.Expires });
            }
        }
        using var client = new HttpClient(handler);
        using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, lifetime);
        response.EnsureSuccessStatusCode();
        var disposition = response.Content.Headers.ContentDisposition;
        var name = disposition?.FileNameStar ?? disposition?.FileName?.Trim('"') ?? "录像";
        await SaveFileAsync(name, stream => response.Content.CopyToAsync(stream, lifetime));
    }

    private async Task SaveBlobAsync(Guid id, long size, string? fileName)
    {
        try
        {
            await SaveFileAsync(fileName, async stream =>
            {
                activeId = id;
                for (long offset = 0; offset < size;)
                {
                    var count = (int)Math.Min(CHUNK_BYTES, size - offset);
                    pendingChunk = new(TaskCreationOptions.RunContinuationsAsynchronously);
                    nextOffset = offset;
                    var command = FormattableString.Invariant($"window.ylrDesktopDownloads.pull('{id:D}',{offset},{count});");
                    await view.InvokeScript(command).WaitAsync(lifetime);
                    var data = await pendingChunk.Task.WaitAsync(TimeSpan.FromSeconds(20), lifetime);
                    if (data.Length != count)
                    {
                        throw new EndOfStreamException("导出文件大小不符。");
                    }
                    await stream.WriteAsync(data, lifetime);
                    offset += data.Length;
                }
            });
        }
        finally
        {
            pendingChunk = null;
            activeId = Guid.Empty;
            if (!lifetime.IsCancellationRequested)
            {
                await view.InvokeScript($"window.ylrDesktopDownloads?.release('{id:D}');");
            }
        }
    }

    private async Task SaveFileAsync(string? suggestedName, Func<Stream, Task> write)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var name = new string((suggestedName ?? "").Replace('\\', '/').Split('/')[^1]
            .Where(character => !char.IsControl(character) && !invalid.Contains(character)).ToArray()).Trim(' ', '.');
        var destination = await owner.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "导出文件", SuggestedFileName = string.IsNullOrEmpty(name) ? "导出文件" : name, ShowOverwritePrompt = true
        }).WaitAsync(lifetime);
        if (destination is null)
        {
            return;
        }
        var path = destination.TryGetLocalPath() ?? throw new IOException("请选择本地文件。");
        var temporary = Path.Combine(Path.GetDirectoryName(path)!, ".ylr-" + Guid.NewGuid().ToString("N"));
        try
        {
            await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true))
            {
                await write(stream);
                await stream.FlushAsync(lifetime);
            }
            lifetime.ThrowIfCancellationRequested();
            File.Move(temporary, path, true);
            notice("已保存 " + Path.GetFileName(path));
        }
        finally
        {
            File.Delete(temporary);
        }
    }
}
