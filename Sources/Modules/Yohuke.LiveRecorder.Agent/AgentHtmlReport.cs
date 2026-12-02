using System.IO.Compression;
using System.Text.Unicode;
using Yohuke.LiveRecorder.Domain;

namespace Yohuke.LiveRecorder.Agent;

internal static class AgentHtmlReport
{
    private static readonly Lazy<byte[]> ChartScript = new(ReadChartScript);

    internal static async Task<byte[]> PrepareAsync(FileStream file, CancellationToken ct, AgentPlaybackCitations? playback = null)
    {
        if (file.Length > AgentArtifact.MAX_FILE_BYTES)
        {
            throw TooLarge();
        }
        var source = new byte[(int)file.Length];
        await file.ReadExactlyAsync(source, ct);
        if (!Utf8.IsValid(source))
        {
            throw new InvalidDataException("Save the HTML report as UTF-8 and publish it again.");
        }
        source = playback?.Html(source) ?? source;
        var marker = "<!-- agent:echarts -->"u8;
        var count = source.AsSpan().Count(marker);
        if (count == 0)
        {
            return source;
        }
        var script = ChartScript.Value;
        var size = source.Length - count * marker.Length + script.Length;
        if (size > AgentArtifact.MAX_FILE_BYTES)
        {
            throw TooLarge();
        }
        var html = new byte[size];
        using var result = new MemoryStream(html);
        ReadOnlySpan<byte> remaining = source;
        for (var i = 0; i < count; i++)
        {
            var index = remaining.IndexOf(marker);
            result.Write(remaining[..index]);
            if (i == 0)
            {
                result.Write(script);
            }
            remaining = remaining[(index + marker.Length)..];
        }
        result.Write(remaining);
        return html;
    }

    private static InvalidDataException TooLarge() => new("The final HTML including embedded libraries exceeds 16 MiB. Reduce the number of detail rows or split the report into smaller files.");

    private static byte[] ReadChartScript()
    {
        using var resource = typeof(AgentHtmlReport).Assembly.GetManifestResourceStream("Agent.ECharts.html.gz")
            ?? throw new InvalidDataException("The Worker is missing its bundled ECharts library.");
        using var gzip = new GZipStream(resource, CompressionMode.Decompress);
        using var script = new MemoryStream();
        gzip.CopyTo(script);
        return script.ToArray();
    }
}
