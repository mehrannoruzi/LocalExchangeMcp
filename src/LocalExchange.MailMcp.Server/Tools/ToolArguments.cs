using System.Globalization;
using System.Text.Json;
using LocalExchange.MailMcp.Application.Exchange;

namespace LocalExchange.MailMcp.Server.Tools;

internal sealed class ToolArguments
{
    private readonly Dictionary<string, JsonElement> _values = new(StringComparer.Ordinal);

    public ToolArguments(JsonElement schema, IDictionary<string, JsonElement>? supplied)
    {
        var properties = schema.GetProperty("properties");
        if (supplied is not null)
        {
            foreach (var (name, value) in supplied)
            {
                if (!properties.TryGetProperty(name, out var property) || !IsValid(property, value))
                {
                    throw new ExchangeException(ExchangeFailure.Validation);
                }
                _values.Add(name, value);
            }
        }
        if (schema.TryGetProperty("required", out var required)
            && required.EnumerateArray().Any(item => !_values.ContainsKey(item.GetString()!)))
        {
            throw new ExchangeException(ExchangeFailure.Validation);
        }
        foreach (var property in properties.EnumerateObject())
        {
            if (property.Value.TryGetProperty("default", out var fallback))
            {
                _values.TryAdd(property.Name, fallback);
            }
        }
    }

    public string String(string name) => Optional(name) ?? throw new ExchangeException(ExchangeFailure.Validation);
    public string? Optional(string name) => _values.TryGetValue(name, out var value) ? value.GetString() : null;
    public bool Bool(string name) => MaybeBool(name) ?? false;
    public bool? MaybeBool(string name) => _values.TryGetValue(name, out var value) ? value.GetBoolean() : null;
    public int Int(string name) => MaybeInt(name) ?? throw new ExchangeException(ExchangeFailure.Validation);
    public int? MaybeInt(string name) => _values.TryGetValue(name, out var value) ? value.GetInt32() : null;
    public string[] Strings(string name) => _values.TryGetValue(name, out var value)
        ? value.EnumerateArray().Select(item => item.GetString()!).ToArray() : [];

    public DateTimeOffset? Date(string name, TimeZoneInfo zone)
    {
        var text = Optional(name);
        if (text is null)
        {
            return null;
        }
        if (text.Length < 10 || text[4] != '-' || text[7] != '-')
        {
            throw new ExchangeException(ExchangeFailure.Validation);
        }
        if ((text.EndsWith('Z') || (text.Length >= 20 && text[^6] is '+' or '-'))
            && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var offset))
        {
            return offset;
        }
        if (DateTime.TryParseExact(text, ["yyyy-MM-dd", "yyyy-MM-dd'T'HH:mm", "yyyy-MM-dd'T'HH:mm:ss", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF"],
            CultureInfo.InvariantCulture, DateTimeStyles.None, out var local) && !zone.IsInvalidTime(local) && !zone.IsAmbiguousTime(local))
        {
            return new DateTimeOffset(local, zone.GetUtcOffset(local));
        }
        throw new ExchangeException(ExchangeFailure.Validation);
    }

    private static bool IsValid(JsonElement spec, JsonElement value)
    {
        switch (spec.GetProperty("type").GetString())
        {
            case "string":
                if (value.ValueKind != JsonValueKind.String || value.GetString()!.Length > 20000)
                {
                    return false;
                }
                return !spec.TryGetProperty("enum", out var choices)
                    || choices.EnumerateArray().Any(choice => choice.GetString() == value.GetString());
            case "boolean":
                return value.ValueKind is JsonValueKind.True or JsonValueKind.False;
            case "integer":
                return value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number)
                    && number >= spec.GetProperty("minimum").GetInt32() && number <= spec.GetProperty("maximum").GetInt32();
            case "array":
                return value.ValueKind == JsonValueKind.Array
                    && value.GetArrayLength() >= spec.GetProperty("minItems").GetInt32()
                    && value.GetArrayLength() <= spec.GetProperty("maxItems").GetInt32()
                    && value.EnumerateArray().All(item => item.ValueKind == JsonValueKind.String && item.GetString()!.Length <= 512);
            default:
                return false;
        }
    }
}
