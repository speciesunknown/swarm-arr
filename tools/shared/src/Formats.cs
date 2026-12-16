using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;

namespace Arr;

public enum Format
{
    Json,
    Yaml,
    Tsv,
}

public static class Formats
{
    private static readonly JsonSerializerOptions Readable = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static Format Parse(string name) => name.ToLowerInvariant() switch
    {
        "json" => Format.Json,
        "yaml" => Format.Yaml,
        "tsv" => Format.Tsv,
        _ => throw new Usage($"unknown format '{name}': use yaml, json or tsv"),
    };

    /// <summary>A command's result as text, ending with a line break.</summary>
    public static string Write(JsonNode? node, Format format) => format switch
    {
        Format.Yaml => Yaml.Write(node),
        Format.Tsv => Tsv.Write(node),
        _ => (node?.ToJsonString(Readable) ?? "null") + Environment.NewLine,
    };
}

/// <summary>
/// YAML 1.2 to and from JSON values. Reading: one document, without aliases; unquoted numbers, true, false and null are
/// what they look like, and everything else is text (so dates and "no" stay text).
/// </summary>
public static partial class Yaml
{
    private const string TextTag = "tag:yaml.org,2002:str";

    [GeneratedRegex(@"\A[-+]?(\.[0-9]+|[0-9]+(\.[0-9]*)?)([eE][-+]?[0-9]+)?\z")]
    private static partial Regex Number();

    [GeneratedRegex(@"\A\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}\.\d+Z\z")]
    private static partial Regex Timestamp();

    /// <summary>Words some YAML readers take for something other than text.</summary>
    private static readonly HashSet<string> NotText = new(StringComparer.OrdinalIgnoreCase) { "null", "true", "false", "yes", "no", "on", "off", "y", "n" };

    // --- reading ---

    public static JsonNode? Read(string text)
    {
        try
        {
            var parser = new Parser(new StringReader(text));
            parser.MoveNext(); // the start of the stream
            parser.MoveNext();
            if (parser.Current is not DocumentStart)
                throw new Usage("can't read YAML: it's empty");
            parser.MoveNext();
            var node = Node(parser);
            parser.MoveNext(); // the end of the document
            return parser.Current is StreamEnd ? node : throw new Usage("can't read YAML: expected one document");
        }
        catch (YamlException problem)
        {
            throw new Usage($"can't read YAML: line {problem.Start.Line}: {problem.Message}");
        }
    }

    /// <summary>Reads the node the parser is at, and moves past it.</summary>
    private static JsonNode? Node(Parser parser)
    {
        var start = parser.Current!;
        parser.MoveNext();
        switch (start)
        {
            case Scalar scalar:
                return Value(scalar);
            case SequenceStart:
                var list = new JsonArray();
                while (parser.Current is not SequenceEnd)
                    list.Add(Node(parser));
                parser.MoveNext();
                return list;
            case MappingStart:
                var map = new JsonObject();
                while (parser.Current is not MappingEnd)
                {
                    if (parser.Current is not Scalar key)
                        throw Problem(parser.Current!, "a key must be text");
                    parser.MoveNext();
                    if (map.ContainsKey(key.Value))
                        throw Problem(key, $"'{key.Value}' is there twice");
                    map[key.Value] = Node(parser);
                }
                parser.MoveNext();
                return map;
            default:
                throw Problem(start, "aliases (*name) aren't supported");
        }
    }

    private static Usage Problem(ParsingEvent at, string message) => new($"can't read YAML: line {at.Start.Line}: {message}");

    private static JsonNode? Value(Scalar scalar)
    {
        var text = scalar.Value;
        if (!scalar.Tag.IsEmpty)
            return scalar.Tag.Value == TextTag ? JsonValue.Create(text) : throw Problem(scalar, $"the tag {scalar.Tag.Value} isn't supported");
        if (scalar.Style != ScalarStyle.Plain)
            return JsonValue.Create(text);
        return text switch
        {
            "" or "~" or "null" or "Null" or "NULL" => null,
            "true" or "True" or "TRUE" => JsonValue.Create(true),
            "false" or "False" or "FALSE" => JsonValue.Create(false),
            _ => Number().IsMatch(text) && decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number)
                ? JsonValue.Create(number)
                : JsonValue.Create(text),
        };
    }

    // --- writing ---

    public static string Write(JsonNode? node)
    {
        var output = new StringBuilder();
        if (node is JsonObject { Count: > 0 } or JsonArray { Count: > 0 })
            Block(output, node, 0);
        else
            output.Append(Inline(node, 0)).Append('\n');
        return output.ToString();
    }

    /// <summary>A map or list that isn't empty. Its first line is already indented.</summary>
    private static void Block(StringBuilder output, JsonNode node, int indent)
    {
        var first = true;
        void Line(string start)
        {
            if (!first)
                output.Append(' ', indent);
            first = false;
            output.Append(start);
        }

        if (node is JsonObject map)
        {
            foreach (var (key, value) in map)
            {
                Line($"{Quoted(key)}:");
                if (IsInline(value))
                {
                    output.Append(' ').Append(Inline(value, indent)).Append('\n');
                    continue;
                }
                // A list starts level with its key, which YAML allows and is shorter.
                var inner = value is JsonObject ? indent + 2 : indent;
                output.Append('\n').Append(' ', inner);
                Block(output, value!, inner);
            }
            return;
        }
        foreach (var item in (JsonArray)node)
        {
            Line("- ");
            if (IsInline(item))
                output.Append(Inline(item, indent)).Append('\n');
            else
                Block(output, item!, indent + 2);
        }
    }

    private static bool IsInline(JsonNode? node) => node switch
    {
        JsonObject map => map.Count == 0,
        JsonArray list => list.All(i => i?.GetValueKind() == JsonValueKind.Number), // IDs
        _ => true,
    };

    private static string Inline(JsonNode? node, int indent) => node switch
    {
        null => "null",
        JsonObject => "{}",
        JsonArray list => $"[{string.Join(", ", list.Select(i => i!.ToJsonString()))}]",
        JsonValue value when value.GetValueKind() == JsonValueKind.String => Text(value.GetValue<string>(), indent),
        JsonNode other => other.ToJsonString(),
    };

    /// <summary>Text with line breaks as an indented block, if that keeps it exactly; otherwise on one line.</summary>
    private static string Text(string text, int indent)
    {
        var body = text.EndsWith('\n') ? text[..^1] : text;
        var lines = body.Split('\n');
        if (!text.Contains('\n') || lines.Any(l => l.Any(NeedsEscape)) || lines[0].Length == 0 || lines[0][0] == ' ' || lines[^1].Length == 0
            || lines.Any(l => l.Length > 0 && string.IsNullOrWhiteSpace(l)))
            return Quoted(text);
        var start = new string(' ', indent + 2);
        return (text.EndsWith('\n') ? "|" : "|-") + string.Concat(lines.Select(l => l.Length == 0 ? "\n" : $"\n{start}{l}"));
    }

    private static bool NeedsEscape(char c) => char.IsControl(c) || c is '\u2028' or '\u2029' or '\uFEFF' or '\uFFFE' or '\uFFFF';

    /// <summary>On one line, in quotes only if it needs them.</summary>
    private static string Quoted(string text)
    {
        if (IsPlain(text))
            return text;
        var quoted = new StringBuilder("\"");
        foreach (var c in text)
        {
            _ = c switch
            {
                '"' => quoted.Append("\\\""),
                '\\' => quoted.Append("\\\\"),
                '\n' => quoted.Append("\\n"),
                '\r' => quoted.Append("\\r"),
                '\t' => quoted.Append("\\t"),
                _ when NeedsEscape(c) => quoted.Append($"\\u{(int)c:X4}"),
                _ => quoted.Append(c),
            };
        }
        return quoted.Append('"').ToString();
    }

    private static bool IsPlain(string text) =>
        Timestamp().IsMatch(text)
        || (text.Length > 0 && (char.IsLetter(text[0]) || char.IsSurrogate(text[0]) || text[0] is '_' or '/' or '(') && !char.IsWhiteSpace(text[^1]) && text[^1] != ':'
            && !NotText.Contains(text) && !text.Contains(": ") && !text.Contains(" #") && !text.Any(NeedsEscape));
}

/// <summary>
/// Tab-separated values: a header line, then one line for each record. In a cell, \t \n \r and \\ stand for a tab, line
/// breaks and a backslash, and an empty cell means no value.
/// </summary>
public static class Tsv
{
    private static readonly JsonSerializerOptions Compact = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    // --- reading ---

    /// <summary>Each line as the text typed for each field, as --set would give it.</summary>
    public static List<Dictionary<string, string>> Read(string text)
    {
        var lines = text.Split('\n').Select((line, i) => (Cells: line.TrimEnd('\r'), Number: i + 1)).Where(l => !string.IsNullOrWhiteSpace(l.Cells)).ToList();
        if (lines.Count < 2)
            throw new Usage("can't read TSV: expected a header line of field slugs, then a line for each record");
        var header = lines[0].Cells.Split('\t').Select(c => c.Trim()).ToArray();
        if (header.Any(h => h.Length == 0) || header.Distinct().Count() != header.Length)
            throw new Usage("can't read TSV: every column needs a different field slug");

        var rows = new List<Dictionary<string, string>>();
        foreach (var (line, number) in lines.Skip(1))
        {
            var cells = line.Split('\t');
            if (cells.Length > header.Length)
                throw new Usage($"can't read TSV: line {number} has {cells.Length} cells, but there are {header.Length} columns");
            var row = new Dictionary<string, string>();
            for (var i = 0; i < cells.Length; i++)
            {
                if (cells[i].Length > 0)
                    row[header[i]] = Unescape(cells[i], number);
            }
            rows.Add(row);
        }
        return rows;
    }

    private static string Unescape(string cell, int line)
    {
        if (!cell.Contains('\\'))
            return cell;
        var text = new StringBuilder();
        for (var i = 0; i < cell.Length; i++)
        {
            if (cell[i] != '\\')
            {
                text.Append(cell[i]);
                continue;
            }
            i++;
            text.Append((i < cell.Length ? cell[i] : ' ') switch
            {
                't' => '\t',
                'n' => '\n',
                'r' => '\r',
                '\\' => '\\',
                _ => throw new Usage($"can't read TSV: line {line}: a backslash must be written \\\\"),
            });
        }
        return text.ToString();
    }

    // --- writing ---

    /// <summary>
    /// Records get the columns id and version, then their fields. Anything else gets a column for each property. What a
    /// cell can't hold is written as JSON.
    /// </summary>
    public static string Write(JsonNode? node)
    {
        var rows = Items(node).Select(Row).ToList();
        var columns = new List<string>();
        foreach (var name in rows.SelectMany(r => r.Keys))
        {
            if (!columns.Contains(name))
                columns.Add(name);
        }
        var output = new StringBuilder(string.Join('\t', columns.Select(Escape))).Append('\n');
        foreach (var row in rows)
            output.Append(string.Join('\t', columns.Select(c => Cell(row.GetValueOrDefault(c))))).Append('\n');
        return output.ToString();
    }

    /// <summary>If this is one page of a longer list, says so: the page itself has nowhere to.</summary>
    public static string? Note(JsonNode? node)
    {
        if (node is not JsonObject found || !IsPage(found))
            return null;
        var (shown, total) = (found["records"]!.AsArray().Count, found["total"]!.GetValue<long>());
        return shown < total ? $"{shown} of {total} records; see --skip and --take" : null;
    }

    private static bool IsPage(JsonObject node) => node["records"] is JsonArray && node["total"] is not null;

    private static IEnumerable<JsonNode?> Items(JsonNode? node) => node switch
    {
        JsonArray list => list,
        JsonObject found when IsPage(found) => found["records"]!.AsArray(),
        _ => new[] { node },
    };

    private static Dictionary<string, JsonNode?> Row(JsonNode? item)
    {
        if (item is not JsonObject map)
            return new() { ["value"] = item };
        if (map["values"] is not JsonObject values || map["version"] is null)
            return map.ToDictionary(p => p.Key, p => p.Value);
        var row = new Dictionary<string, JsonNode?> { ["id"] = map["id"], ["version"] = map["version"] };
        foreach (var (field, value) in values)
            row[field] = value;
        return row;
    }

    private static string Cell(JsonNode? node) => node switch
    {
        null => "",
        JsonArray list when list.All(i => i?.GetValueKind() == JsonValueKind.Number) => string.Join(',', list.Select(i => i!.ToJsonString())),
        JsonValue value when value.GetValueKind() == JsonValueKind.String => Escape(value.GetValue<string>()),
        JsonNode other => Escape(other.ToJsonString(Compact)),
    };

    private static string Escape(string text) =>
        text.Replace("\\", "\\\\").Replace("\t", "\\t").Replace("\n", "\\n").Replace("\r", "\\r");
}
