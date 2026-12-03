using System.Globalization;
using System.Text.Json;

namespace Yohuke.LiveRecorder.Analytics.Worker.Execution;

internal static class PlatformCollectionJson
{
    internal static JsonElement? Object(JsonElement parent, string name) => parent.ValueKind == JsonValueKind.Object &&
        parent.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Object ? value : null;

    internal static string? Text(JsonElement parent, string name) => parent.ValueKind == JsonValueKind.Object &&
        parent.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    internal static long? Number(JsonElement parent, string name)
    {
        if (parent.ValueKind != JsonValueKind.Object || !parent.TryGetProperty(name, out var value))
        {
            return null;
        }
        return value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number) ? number :
            value.ValueKind == JsonValueKind.String && long.TryParse(value.GetString(), NumberStyles.Integer,
                CultureInfo.InvariantCulture, out number) ? number : null;
    }

    internal static long? Count(JsonElement parent, string name) => Number(parent, name) is { } value && value >= 0 ? value : null;

    internal static string? Id(JsonElement parent, string name) => Number(parent, name) is { } value && value > 0
        ? value.ToString(CultureInfo.InvariantCulture) : null;

    internal static bool IsBvid(string? value) => value is { Length: 12 } && value.StartsWith("BV", StringComparison.Ordinal) &&
        value.All(char.IsAsciiLetterOrDigit);
}
