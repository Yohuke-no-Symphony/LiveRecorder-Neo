using System.Net.Http.Headers;
using System.Reflection;
using System.Text.Json;

namespace Yohuke.LiveRecorder.Standalone;

internal sealed class DesktopUpdates
{
    private const string REPOSITORY = "Yohuke-no-Symphony/LiveRecorder-Neo";
    private static readonly HttpClient client = new() { Timeout = TimeSpan.FromSeconds(15) };
    private readonly SemaphoreSlim gate = new(1);
    private readonly string file = Path.Combine(PreferenceDirectory, "update-preferences.json");
    private UpdatePreferences preferences = new();

    internal static string PreferenceDirectory => DesktopRuntime.DefaultPreferences;

    internal string CurrentVersion { get; } = typeof(DesktopUpdates).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()
        ?.InformationalVersion.Split('+')[0] ?? "1.0.0";
    internal bool Automatic => preferences.Automatic;
    internal string? AvailableVersion => IsNewer(preferences.LastRelease, CurrentVersion) ? preferences.LastRelease : null;
    internal Uri? ReleasePage => AvailableVersion is not null && !string.IsNullOrWhiteSpace(preferences.LastTag)
        ? new($"https://github.com/{REPOSITORY}/releases/tag/{Uri.EscapeDataString(preferences.LastTag)}") : null;
    internal string LastResult { get; private set; } = "";
    internal bool Checking { get; private set; }
    internal event Action? Changed;

    internal DesktopUpdates()
    {
        try
        {
            if (File.Exists(file))
            {
                preferences = JsonSerializer.Deserialize<UpdatePreferences>(File.ReadAllText(file)) ?? new();
            }
        }
        catch (Exception error) when (error is IOException or JsonException or UnauthorizedAccessException)
        {
            LastResult = "无法读取更新偏好。" + error.Message;
        }
    }

    internal async Task SetAutomaticAsync(bool value)
    {
        await gate.WaitAsync();
        try
        {
            Save(preferences with { Automatic = value });
        }
        finally
        {
            gate.Release();
            Changed?.Invoke();
        }
    }

    internal async Task CheckAsync(bool manual)
    {
        if (!await gate.WaitAsync(0))
        {
            return;
        }
        try
        {
            var now = DateTimeOffset.UtcNow;
            if (!manual && (!Automatic || preferences.LastCheck is { } last && now - last < TimeSpan.FromDays(1)))
            {
                return;
            }
            Checking = true;
            LastResult = "正在检查桌面版发行包…";
            Changed?.Invoke();
            Save(preferences with { LastCheck = now });
            var suffix = OperatingSystem.IsWindows() ? "-win-x64-setup.exe" : "-osx-arm64.dmg";
            for (var page = 1; ; page++)
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{REPOSITORY}/releases?per_page=50&page={page}");
                request.Headers.UserAgent.Add(new ProductInfoHeaderValue("Yohuke-LiveRecorder-Standalone", "1"));
                request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
                using var response = await client.SendAsync(request);
                response.EnsureSuccessStatusCode();
                using var document = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
                var releases = document.RootElement;
                foreach (var release in releases.EnumerateArray())
                {
                    if (release.GetProperty("draft").GetBoolean() || release.GetProperty("prerelease").GetBoolean())
                    {
                        continue;
                    }
                    foreach (var asset in release.GetProperty("assets").EnumerateArray())
                    {
                        var name = asset.GetProperty("name").GetString();
                        if (name is null || !name.StartsWith("standalone-", StringComparison.OrdinalIgnoreCase)
                            || !name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) || name.Length <= "standalone-".Length + suffix.Length)
                        {
                            continue;
                        }
                        var version = name["standalone-".Length..^suffix.Length];
                        if (!TryVersion(version, out _, out var preview) || preview)
                        {
                            continue;
                        }
                        Save(preferences with { LastRelease = version, LastTag = release.GetProperty("tag_name").GetString() });
                        LastResult = AvailableVersion is null ? "当前已是最新桌面版本。" : $"可更新至 {AvailableVersion}。";
                        return;
                    }
                }
                if (releases.GetArrayLength() < 50)
                {
                    Save(preferences with { LastRelease = null, LastTag = null });
                    LastResult = "发布页中尚无适用于本平台的正式桌面安装包。";
                    return;
                }
            }
        }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException or IOException or JsonException
            or InvalidOperationException or KeyNotFoundException or UnauthorizedAccessException)
        {
            LastResult = "检查更新失败。" + error.Message;
        }
        finally
        {
            Checking = false;
            gate.Release();
            Changed?.Invoke();
        }
    }

    internal string Description()
    {
        var summary = LastResult;
        if (string.IsNullOrEmpty(summary))
        {
            summary = AvailableVersion is null ? "可手动检查适用于本平台的正式版本。" : $"可更新至 {AvailableVersion}。";
        }
        return preferences.LastCheck is { } time ? $"{summary}\n上次检查　{time.LocalDateTime:g}" : summary;
    }

    private static bool IsNewer(string? candidate, string current)
    {
        if (!TryVersion(candidate, out var next, out _) || !TryVersion(current, out var installed, out var preview))
        {
            return false;
        }
        return next > installed || next == installed && preview;
    }

    private static bool TryVersion(string? text, out Version value, out bool preview)
    {
        var pieces = (text ?? "").Trim().TrimStart('v', 'V').Split('+')[0].Split('-', 2);
        preview = pieces.Length == 2;
        value = new Version(0, 0, 0, 0);
        if (!Version.TryParse(pieces[0], out var numeric))
        {
            return false;
        }
        value = new(numeric.Major, numeric.Minor, Math.Max(0, numeric.Build), Math.Max(0, numeric.Revision));
        return true;
    }

    private void Save(UpdatePreferences value)
    {
        Directory.CreateDirectory(PreferenceDirectory);
        var temporary = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(value));
            File.Move(temporary, file, true);
            preferences = value;
        }
        finally
        {
            File.Delete(temporary);
        }
    }
}
