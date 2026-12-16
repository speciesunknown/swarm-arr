using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Arr;

public enum FieldType
{
    Text,
    Int,
    Number,
    Bool,
    DateTime,
    Guid,

    /// <summary>The ID of one record of the target structure.</summary>
    Reference,

    /// <summary>An ordered list of IDs of records of the target structure.</summary>
    References,
}

/// <summary>A request that breaks a rule. Errors: [{path, message, field?, rule?}].</summary>
public class Rejected(params JsonObject[] errors) : Exception(string.Join("; ", errors.Select(e => e["message"])))
{
    public IReadOnlyList<JsonObject> Errors { get; } = errors;

    public Rejected(string path, string message, string? rule = null) : this(Error(path, message, null, rule))
    {
    }

    public static JsonObject Error(string path, string message, string? field = null, string? rule = null)
    {
        var error = new JsonObject { ["path"] = path, ["message"] = message };
        if (field is not null)
            error["field"] = field;
        if (rule is not null)
            error["rule"] = rule;
        return error;
    }
}

/// <summary>A value that isn't what its field takes; the message says what it should be.</summary>
public class BadValue(string message) : Exception(message);

public static partial class Slugs
{
    [GeneratedRegex(@"\A[a-z0-9]+(-[a-z0-9]+)*\z")]
    private static partial Regex Valid();

    [GeneratedRegex("[^a-z0-9]+")]
    private static partial Regex Others();

    /// <summary>System fields every record has, and names the search options use.</summary>
    public static readonly IReadOnlySet<string> ReservedForFields = new HashSet<string>
    {
        "id", "version", "created", "updated", "created-by", "updated-by", "q", "sort", "skip", "take",
    };

    public static bool IsValid(string? text) => text is { Length: <= 50 } && Valid().IsMatch(text);

    public static string FromName(string name) => Others().Replace(name.ToLowerInvariant(), "-").Trim('-');

    public static string ToName(string slug) => char.ToUpperInvariant(slug[0]) + slug[1..].Replace('-', ' ');
}

/// <summary>
/// Field values. In memory: string (Text, Guid, DateTime), long (Int, Reference), decimal (Number), bool, or
/// List&lt;long&gt; (References); null when missing.
/// </summary>
public static partial class Values
{
    private const string TimestampFormat = "yyyy-MM-dd'T'HH:mm:ss.ffffff'Z'";

    [GeneratedRegex(@"\A\d{4}-\d{2}-\d{2}([T ].+)?\z")]
    private static partial Regex IsoDate();

    public static bool IsReference(this FieldType type) => type is FieldType.Reference or FieldType.References;

    public static string Expected(FieldType type) => type switch
    {
        FieldType.Text => "expected text",
        FieldType.Int => "expected a whole number",
        FieldType.Number => "expected a number",
        FieldType.Bool => "expected true or false",
        FieldType.DateTime => "expected an ISO 8601 date, e.g. 2026-01-31 or 2026-01-31T09:00:00Z",
        FieldType.Guid => "expected a GUID",
        FieldType.Reference => "expected a record ID, or @label",
        _ => "expected a list of different record IDs, or @labels",
    };

    /// <summary>UTC, always with microseconds, so timestamps sort correctly as text.</summary>
    public static string Timestamp(DateTime utc) => utc.ToString(TimestampFormat, CultureInfo.InvariantCulture);

    public static string Now() => Timestamp(DateTime.UtcNow);

    /// <summary>The in-memory form of a (non-null) JSON value.</summary>
    public static object Normalise(FieldType type, JsonNode node)
    {
        var json = JsonSerializer.SerializeToElement(node);
        switch (type)
        {
            case FieldType.Text when json.ValueKind == JsonValueKind.String:
                return json.GetString()!;
            case FieldType.Int when Number(json) is { } whole && whole == decimal.Truncate(whole) && whole is >= long.MinValue and <= long.MaxValue:
                return (long)whole;
            case FieldType.Number when Number(json) is { } number:
                return number / 1.000000000000000000000000000000000m; // 12.50 → 12.5
            case FieldType.Bool when json.ValueKind is JsonValueKind.True or JsonValueKind.False:
                return json.GetBoolean();
            case FieldType.Guid when json.ValueKind == JsonValueKind.String && Guid.TryParse(json.GetString(), out var guid):
                return guid.ToString("D");
            case FieldType.DateTime when json.ValueKind == JsonValueKind.String && IsoDate().IsMatch(json.GetString()!)
                && DateTimeOffset.TryParse(json.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var date):
                return Timestamp(date.UtcDateTime);
            case FieldType.Reference when Id(json) is { } id:
                return id;
            case FieldType.References when json.ValueKind == JsonValueKind.Array:
                var ids = json.EnumerateArray().Select(Id).ToList();
                if (ids.All(i => i is not null) && ids.Distinct().Count() == ids.Count)
                    return ids.Select(i => i!.Value).ToList();
                break;
        }
        throw new BadValue(Expected(type));
    }

    /// <summary>A value typed as text (a command-line argument) as JSON. @labels pass through, to be looked up later.</summary>
    public static JsonNode FromText(FieldType type, string text)
    {
        switch (type)
        {
            case FieldType.Int or FieldType.Number when decimal.TryParse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent, CultureInfo.InvariantCulture, out var number):
                return JsonValue.Create(number);
            case FieldType.Bool when bool.TryParse(text, out var flag):
                return JsonValue.Create(flag);
            case FieldType.Reference:
                return IdOrLabel(type, text);
            case FieldType.References:
                return new JsonArray([.. text.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(t => IdOrLabel(type, t))]);
            case FieldType.Int or FieldType.Number or FieldType.Bool:
                throw new BadValue(Expected(type));
            default:
                return JsonValue.Create(text);
        }
    }

    private static JsonNode IdOrLabel(FieldType type, string text) =>
        text.StartsWith('@') ? JsonValue.Create(text)
        : long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? JsonValue.Create(id)
        : throw new BadValue(Expected(type));

    public static JsonNode? ToJson(object? value) => value switch
    {
        null => null,
        string text => JsonValue.Create(text),
        long whole => JsonValue.Create(whole),
        decimal number => JsonValue.Create(number),
        bool flag => JsonValue.Create(flag),
        List<long> ids => new JsonArray([.. ids.Select(id => (JsonNode)JsonValue.Create(id))]),
        _ => throw new InvalidOperationException($"unexpected {value.GetType()}"),
    };

    public static bool Same(object? a, object? b) =>
        a is List<long> x && b is List<long> y ? x.SequenceEqual(y) : Equals(a, b);

    /// <summary>The record IDs a Reference or References value holds.</summary>
    public static IReadOnlyList<long> Ids(object? value) => value switch
    {
        long id => [id],
        List<long> ids => ids,
        _ => [],
    };

    public static string Show(object value) => value switch
    {
        bool flag => flag ? "true" : "false",
        List<long> ids => string.Join(", ", ids),
        _ => Convert.ToString(value, CultureInfo.InvariantCulture)!,
    };

    public static decimal? Number(JsonElement json) =>
        json.ValueKind == JsonValueKind.Number && json.TryGetDecimal(out var number) ? number : null;

    private static long? Id(JsonElement json) =>
        json.ValueKind == JsonValueKind.Number && json.TryGetInt64(out var id) && id > 0 ? id : null;
}

/// <summary>The validators a field can pick. The codename is a stable ID that brains store: never rename or reuse one.</summary>
public static class Validators
{
    private static readonly TimeSpan PatternTimeout = TimeSpan.FromMilliseconds(250);

    /// <summary>codename → the types it applies to, and its one setting (or null).</summary>
    public static readonly IReadOnlyDictionary<string, (FieldType[] Types, string? Setting)> All = new Dictionary<string, (FieldType[], string?)>
    {
        ["regex"] = ([FieldType.Text], "pattern"),
        ["email"] = ([FieldType.Text], null),
        ["min"] = ([FieldType.Int, FieldType.Number], "value"),
        ["max"] = ([FieldType.Int, FieldType.Number], "value"),
    };

    /// <summary>The first problem with a field's validators, or null.</summary>
    public static string? Problem(FieldType type, JsonNode node)
    {
        const string shape = """validators must be a list like [{"codename": "min", "settings": {"value": 1}}]""";
        if (node is not JsonArray list)
            return shape;
        var numbers = new Dictionary<string, decimal>();
        var seen = new HashSet<string>();
        foreach (var item in list)
        {
            if (item is not JsonObject validator || Json.Text(validator["codename"]) is not { } codename)
                return shape;
            if (validator.Any(p => p.Key is not ("codename" or "settings")))
                return $"validator '{codename}' takes only codename and settings";
            if (!All.TryGetValue(codename, out var definition))
                return $"unknown validator '{codename}': use one of {string.Join(", ", All.Keys)}";
            if (!seen.Add(codename))
                return $"validator '{codename}' is listed twice";
            var (types, setting) = definition;
            if (!types.Contains(type))
                return $"validator '{codename}' can't be used on a {type} field";
            if (validator["settings"] is not (null or JsonObject))
                return $"validator '{codename}' needs its settings as an object";
            var settings = validator["settings"] as JsonObject ?? [];
            if (!settings.Select(s => s.Key).SequenceEqual(setting is null ? [] : new[] { setting }))
                return $"validator '{codename}' takes " + (setting is null ? "no settings" : $"one setting, '{setting}'");
            if (setting == "value")
            {
                if (settings["value"] is not { } value || Values.Number(JsonSerializer.SerializeToElement(value)) is not { } number)
                    return $"validator '{codename}' needs a number";
                numbers[codename] = number;
            }
            if (setting == "pattern")
            {
                if (Json.Text(settings["pattern"]) is not { } pattern)
                    return "validator 'regex' needs a pattern";
                try
                {
                    _ = new Regex(pattern);
                }
                catch (ArgumentException problem)
                {
                    return $"validator 'regex' has an invalid pattern: {problem.Message}";
                }
            }
        }
        return numbers.TryGetValue("min", out var min) && numbers.TryGetValue("max", out var max) && min > max ? "min is above max" : null;
    }

    /// <summary>(codename, message) for each validator a present value fails.</summary>
    public static IEnumerable<(string Codename, string Message)> Failures(object value, JsonArray validators)
    {
        foreach (var validator in validators)
        {
            var codename = validator!["codename"]!.GetValue<string>();
            var settings = validator["settings"];
            var message = codename switch
            {
                "regex" when Json.Text(settings!["pattern"])! is var pattern && !Matches(pattern, value) => $"must match {pattern}",
                "email" when !Matches(@"\A[^@\s]+@[^@\s]+\.[^@\s]+\z", value) => "must be an email address",
                "min" when Limit(settings) is var min && Convert.ToDecimal(value) < min => $"must be at least {Values.Show(min)}",
                "max" when Limit(settings) is var max && Convert.ToDecimal(value) > max => $"must be at most {Values.Show(max)}",
                _ => null,
            };
            if (message is not null)
                yield return (codename, message);
        }
    }

    private static decimal Limit(JsonNode? settings) => Values.Number(JsonSerializer.SerializeToElement(settings!["value"]))!.Value;

    private static bool Matches(string pattern, object value)
    {
        try
        {
            return Regex.IsMatch((string)value, pattern, RegexOptions.CultureInvariant, PatternTimeout);
        }
        catch (RegexMatchTimeoutException)
        {
            return false;
        }
    }
}

/// <summary>Reading JSON requests.</summary>
public static class Json
{
    public static string? Text(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    /// <summary>The object itself, if it is one and has only the allowed properties.</summary>
    public static JsonObject Object(JsonNode? node, string path, params string[] allowed)
    {
        if (node is not JsonObject given)
            throw new Rejected(path, "expected a JSON object");
        var unknown = given.Select(p => p.Key).Except(allowed).ToList();
        return unknown.Count == 0
            ? given
            : throw new Rejected(path, $"unknown: {string.Join(", ", unknown)}. Use {string.Join(", ", allowed)}", "unknown");
    }

    /// <summary>A text property, trimmed, or <paramref name="current"/> if it's missing or null.</summary>
    public static string TextOr(JsonObject spec, string key, string current, string path, bool canBeBlank = false) =>
        spec[key] is not { } node ? current
        : Text(node) is { } text && (canBeBlank || !string.IsNullOrWhiteSpace(text)) ? text.Trim()
        : throw new Rejected($"{path}.{key}", canBeBlank ? "expected text" : "expected text that isn't blank");

    /// <summary>A list property; empty if it's missing or null.</summary>
    public static JsonArray List(JsonObject spec, string key, string path) =>
        spec[key] is not { } node ? [] : node as JsonArray ?? throw new Rejected(path, "expected a list");
}
