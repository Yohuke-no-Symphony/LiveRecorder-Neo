using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Yohuke.LiveRecorder.Domain;

namespace Yohuke.LiveRecorder.Agent;

internal sealed class AgentWorkspace(string root, string turnId)
{
    internal string Files => Path.Combine(root, "files");
    internal string Journal => Path.Combine(root, "journals", SafeId(turnId) + ".json");
    private string Snapshots => Path.Combine(root, "snapshots");

    internal static async Task<FileStream> LockAsync(string workspace, CancellationToken ct)
    {
        var locks = Path.Combine(Directory.GetParent(workspace)!.FullName, ".locks");
        Directory.CreateDirectory(locks);
        var path = Path.Combine(locks, SafeId(Path.GetFileName(workspace)));
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException) when (File.Exists(path))
            {
                await Task.Delay(200, ct);
            }
        }
    }

    internal async Task InitializeAsync(JsonObject assignment, HttpClient api, JsonArray? imports, CancellationToken ct)
    {
        if (Directory.Exists(Files))
        {
            return;
        }
        Directory.CreateDirectory(root);
        var stage = Path.Combine(root, ".init-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stage);
        try
        {
            if (assignment["baseWorkspaceId"]?.GetValue<string>() is { } parent && assignment["baseTurnId"]?.GetValue<string>() is { } baseTurn)
            {
                var snapshot = Path.Combine(Directory.GetParent(root)!.FullName, SafeId(parent), "snapshots", SafeId(baseTurn));
                if (!Directory.Exists(snapshot))
                {
                    throw new InvalidDataException("The selected workspace snapshot is unavailable.");
                }
                await CopyAsync(snapshot, stage, ct);
            }
            else if (imports is { Count: > 0 })
            {
                foreach (var item in imports)
                {
                    var path = Path.Combine(stage, ImportPath(item!));
                    if (File.Exists(path))
                    {
                        continue;
                    }
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    using var response = await api.GetAsync("imports/" + SafeId(item!["id"]!.ToString()), HttpCompletionOption.ResponseHeadersRead, ct);
                    response.EnsureSuccessStatusCode();
                    await using var write = File.Create(path);
                    await response.Content.CopyToAsync(write, ct);
                }
            }
            Directory.Move(stage, Files);
        }
        finally
        {
            if (Directory.Exists(stage))
            {
                Directory.Delete(stage, true);
            }
        }
    }

    private static string ImportPath(JsonNode item)
    {
        var extension = Path.GetExtension(item["name"]!.ToString()).ToLowerInvariant();
        if (AgentArtifact.MediaTypeFor(item["name"]!.ToString()) is null)
        {
            throw new InvalidDataException("Invalid shared attachment type.");
        }
        return "shared/" + SafeId(item["digest"]!.ToString()) + extension;
    }

    internal static JsonArray DescribeImports(JsonArray? imports) =>
        new((imports ?? []).Select(item => (JsonNode)new JsonObject
        {
            ["name"] = item!["name"]?.DeepClone(), ["path"] = ImportPath(item)
        }).ToArray());

    internal async Task SnapshotAsync(CancellationToken ct)
    {
        Directory.CreateDirectory(Snapshots);
        var target = Path.Combine(Snapshots, SafeId(turnId));

        var stage = Path.Combine(Snapshots, "." + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stage);
        try
        {
            await CopyAsync(Files, stage, ct);
            if (Directory.Exists(target))
            {
                Directory.Delete(target, true);
            }
            Directory.Move(stage, target);
        }
        finally
        {
            if (Directory.Exists(stage))
            {
                Directory.Delete(stage, true);
            }
        }
    }

    private static async Task CopyAsync(string source, string target, CancellationToken ct)
    {
        foreach (var file in Entries(source))
        {
            ct.ThrowIfCancellationRequested();
            var dest = Path.Combine(target, Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            await using var read = File.OpenRead(file);
            await using var write = File.Create(dest);
            await read.CopyToAsync(write, ct);
        }
    }

    private static IEnumerable<string> Entries(string directory)
    {
        var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false };
        return Directory.EnumerateFiles(directory, "*", options).Where(AgentWorkspaceFileStatus.IsRegularFile);
    }

    private static string SafeId(string value) => value is { Length: > 0 and <= 160 } && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_')
        ? value : throw new InvalidDataException("Invalid workspace identity.");

    private string Resolve(string relative)
    {
        var parts = relative.Replace('\\', '/').Split('/');
        if (Path.IsPathRooted(relative) || parts.Any(p => string.IsNullOrWhiteSpace(p) || p is "." or ".." || p.Contains(':') ||
            p.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || p.Any(char.IsControl) ||
            OperatingSystem.IsWindows() && AgentWorkspaceFileStatus.IsWindowsDeviceName(p)))
        {
            throw new InvalidDataException("Use a relative workspace path.");
        }
        var path = Files;
        foreach (var part in parts)
        {
            path = Path.Combine(path, part);
            if (new FileInfo(path).LinkTarget is not null || (File.Exists(path) || Directory.Exists(path)) && File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
            {
                throw new InvalidDataException("Linked files are not supported.");
            }
        }
        return path;
    }

    internal static bool IsLocal(string name) => name is "list_files" or "read_file" or "write_file" or "run_python" or "publish_file";

    internal static JsonArray Tools() => JsonNode.Parse("""
        [
          {"type":"function","function":{"name":"list_files","description":"List files in this conversation workspace with byte sizes.","parameters":{"type":"object","properties":{},"additionalProperties":false}}},
          {"type":"function","function":{"name":"read_file","description":"Read up to 16000 characters of UTF-8 text from a workspace file. offset is a character offset.","parameters":{"type":"object","properties":{"path":{"type":"string"},"offset":{"type":"integer","minimum":0}},"required":["path"],"additionalProperties":false}}},
          {"type":"function","function":{"name":"write_file","description":"Write a UTF-8 HTML report, script, data or text file at a relative workspace path. For adaptive HTML use color-scheme: light dark and prefers-color-scheme CSS. Subscribe to matchMedia changes for canvas or ECharts and update the existing chart theme while keeping filters and selections. Honor explicit palette requests.","parameters":{"type":"object","properties":{"path":{"type":"string"},"text":{"type":"string"}},"required":["path","text"],"additionalProperties":false}}},
          {"type":"function","function":{"name":"run_python","description":"Run an existing .py analysis script in the current workspace with native Python. Use relative paths to read cached data and generate offline HTML reports or requested exports. Publish the result with publish_file.","parameters":{"type":"object","properties":{"path":{"type":"string"}},"required":["path"],"additionalProperties":false}}},
          {"type":"function","function":{"name":"publish_file","description":"Publish a self-contained UTF-8 HTML report, PNG, CSV, JSON, Python or text attachment. HTML can use <!-- agent:echarts --> to embed the offline chart library. The final file including the library must fit in 16 MiB. Link the filename in your answer.","parameters":{"type":"object","properties":{"path":{"type":"string"}},"required":["path"],"additionalProperties":false}}}
        ]
        """)!.AsArray();

    internal async Task<JsonNode> ExecuteAsync(string name, JsonObject args, HttpClient client, AgentPlaybackCitations playback, CancellationToken ct)
    {
        if (name == "list_files")
        {
            return JsonSerializer.SerializeToNode(Entries(Files).Select(f => new { path = Path.GetRelativePath(Files, f), size = new FileInfo(f).Length }))!;
        }
        var relative = args["path"]?.GetValue<string>() ?? throw new InvalidDataException("Missing path.");
        var path = Resolve(relative);
        if (name == "write_file")
        {
            var text = args["text"]?.GetValue<string>() ?? throw new InvalidDataException("Missing text.");
            await AtomicTextAsync(path, text, ct);
            return new JsonObject { ["path"] = relative };
        }
        if (!File.Exists(path))
        {
            throw new FileNotFoundException("File does not exist in this conversation.");
        }
        if (!AgentWorkspaceFileStatus.IsRegularFile(path))
        {
            throw new InvalidDataException("Only regular workspace files are supported.");
        }
        if (name == "run_python")
        {
            if (!path.EndsWith(".py", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException("Select a Python script.");
            }
            var python = Environment.GetEnvironmentVariable("YLR_AGENT_PYTHON") ?? throw new InvalidDataException("Python is not configured.");
            return await AgentPythonProcess.RunAsync(python, Files, path, ct);
        }
        if (new FileInfo(path).Length > AgentArtifact.MAX_FILE_BYTES)
        {
            throw new InvalidDataException("The file exceeds 16 MiB. Reduce the number of detail rows or split the report into smaller files.");
        }
        if (name == "read_file")
        {
            var text = await File.ReadAllTextAsync(path, ct);
            var offset = Math.Clamp(args["offset"]?.GetValue<int>() ?? 0, 0, text.Length);
            var len = Math.Min(16000, text.Length - offset);
            return new JsonObject { ["text"] = text.Substring(offset, len), ["nextOffset"] = offset + len < text.Length ? offset + len : null };
        }
        if (name != "publish_file")
        {
            throw new InvalidDataException("Unknown workspace tool.");
        }
        await using var stream = File.OpenRead(path);
        var mediaType = AgentArtifact.MediaTypeFor(path) ?? throw new InvalidDataException("Unsupported attachment type.");
        using HttpContent content = mediaType == AgentArtifact.HTML_CONTENT_TYPE
            ? new ByteArrayContent(await AgentHtmlReport.PrepareAsync(stream, ct, playback))
            : new StreamContent(stream);
        content.Headers.ContentType = new MediaTypeHeaderValue(mediaType);
        using var response = await client.PostAsync("artifacts?name=" + Uri.EscapeDataString(Path.GetFileName(path)), content, ct);
        response.EnsureSuccessStatusCode();
        return JsonNode.Parse(await response.Content.ReadAsStringAsync(ct))!;
    }

    internal async Task<string> CacheAsync(string call, JsonNode? value, CancellationToken ct)
    {
        var relative = "cache/" + SafeId(turnId) + "/" + SafeId(call) + ".json";
        await AtomicTextAsync(Resolve(relative), value?.ToJsonString() ?? "null", ct);
        return relative;
    }

    internal static async Task AtomicTextAsync(string path, string text, CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var stage = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllTextAsync(stage, text, new UTF8Encoding(false), ct);
            File.Move(stage, path, true);
        }
        finally
        {
            File.Delete(stage);
        }
    }
}
