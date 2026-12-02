using System.Globalization;
using System.Text.Json.Nodes;
using Yohuke.LiveRecorder.Application;
using Yohuke.LiveRecorder.Application.Localization;

namespace Yohuke.LiveRecorder.Infrastructure.Agent;

internal sealed class AgentToolArguments(string name, JsonObject arguments)
{
    internal void Validate()
    {
        if (!AgentToolDefinitions.Tools.TryGetValue(name, out var tool) ||
            arguments.Any(field => !tool.Fields.Contains(field.Key, StringComparer.Ordinal)) ||
            tool.Required.Any(field => arguments[field] is null))
        {
            throw Invalid();
        }
    }

    internal string? Text(string field)
    {
        if (arguments[field] is null)
        {
            return null;
        }
        if (arguments[field] is not JsonValue value || !value.TryGetValue<string>(out var text) || text.Length > 2048)
        {
            throw Invalid();
        }
        return text.Trim();
    }

    internal string Required(string field) => Text(field) is { Length: > 0 } text ? text : throw Invalid();

    internal int? Cursor()
    {
        if (arguments["cursor"] is null)
        {
            return null;
        }
        return arguments["cursor"] is JsonValue value && value.TryGetValue<int>(out var cursor) && cursor >= 0 ? cursor : throw Invalid();
    }

    internal bool HasAny(params string[] fields) => fields.Any(arguments.ContainsKey);

    internal bool Flag(string field) => arguments[field] is null ? false :
        arguments[field] is JsonValue value && value.TryGetValue<bool>(out var enabled) ? enabled : throw Invalid();

    internal int Page()
    {
        if (arguments["page"] is null)
        {
            return 1;
        }
        return arguments["page"] is JsonValue value && value.TryGetValue<int>(out var page) && page is > 0 and < 10_000_000
            ? page : throw Invalid();
    }

    internal DateTime? Utc(string field)
    {
        if (Text(field) is not { } text)
        {
            return null;
        }
        return DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var date)
            ? date.UtcDateTime : throw Invalid();
    }

    internal DateOnly Day(string field) =>
        DateOnly.TryParseExact(Required(field), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) ? day : throw Invalid();

    internal double? OptionalOffset(string field) => arguments[field] is null ? null : Offset(field);

    internal double Offset(string field) =>
        arguments[field] is JsonValue value && value.TryGetValue<double>(out var number) && double.IsFinite(number) && number >= 0
            ? number : throw Invalid();

    internal string[] Rooms() => arguments["roomIds"] is JsonArray values && values.Count > 0
        ? values.Select(node => node is JsonValue value && value.TryGetValue<string>(out var room) && long.TryParse(room, out var id) && id > 0
            ? id.ToString(CultureInfo.InvariantCulture) : throw Invalid()).Distinct().ToArray() : throw Invalid();

    internal static InfrastructureException Invalid() => new(MessageCode.REQUEST_INVALID);
}
