using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Arr;

namespace RemembArr;

/// <summary>rememb-arr's commands: the CLI shows and sends them, and the server runs them.</summary>
public static partial class Cli
{
    private static readonly Dictionary<string, string> OptionHelp = new()
    {
        ["--name"] = "TEXT           display name (default: from the slug)",
        ["--description"] = "TEXT    what it's for",
        ["--json"] = "JSON           the whole request, or a record's values; other options add to it",
        ["--yaml"] = "YAML           the same as --json, in YAML",
        ["--tsv"] = "TSV             several records: a header line of field slugs, then a line each; an empty cell is no value",
        ["--structure"] = "SPEC      repeatable: \"slug=Name:Type,Name:Type\", or JSON",
        ["--field"] = "SPEC          repeatable: \"Name:Type[:target][:required][:validator]\", or JSON",
        ["--add-field"] = "SPEC      repeatable: as --field in create",
        ["--update-field"] = "JSON   repeatable: the slug and what changes, e.g. {\"slug\": \"title\", \"required\": true}",
        ["--remove-field"] = "SLUG   repeatable",
        ["--slug"] = "SLUG           a new slug",
        ["--display-field"] = "SLUG  the field that names its records",
        ["--yes"] = "                go ahead and delete",
        ["--q"] = "TEXT              text to find in any Text field; * and ? are wildcards",
        ["--where"] = "FILTER        repeatable: field=value, or field[op]=value with op eq ne like in gt gte lt lte null",
        ["--sort"] = "FIELD          or -FIELD for descending",
        ["--skip"] = "N",
        ["--take"] = "N              default 50",
        ["--set"] = "FIELD=VALUE     repeatable; a Reference takes an ID or @label, References several with commas",
        ["--unset"] = "FIELD         repeatable: clears it",
        ["--version"] = "N           refuse if the record isn't at this version",
        ["--by"] = "NAME             who is doing this, for the history (default: $REMEMB_ARR_ACTOR)",
    };

    private static readonly Command[] Commands =
    [
        new("brains list", "", "", "every brain, with record counts by structure", (_, _) => throw new InvalidOperationException("the server lists brains itself")),
        new("brains get", "brain", "", "a brain and all its structures", On((b, _) => b.Describe())),
        new("brains create", "brain", "--name --description --json --yaml --structure", "a new brain, optionally with structures",
            (library, a) => library.Create(a[0], Spec(a, ("structures", a.All("--structure").Select(StructureSpec))))),
        new("brains update", "brain", "--name --description --json --yaml", "change a brain's name or description", On((b, a) => b.Update(Spec(a)))),
        new("brains delete", "brain", "--yes", "delete a brain (its file moves to the deleted folder)", (library, a) => a.Has("--yes")
            ? library.Delete(a[0])
            : throw new Rejected("brain", $"this deletes everything in '{a[0]}': add --yes to go ahead", "confirm")),

        new("structures list", "brain", "", "every structure in a brain", On((b, _) => b.ListStructures())),
        new("structures get", "brain structure", "", "one structure and its fields", On((b, a) => b.GetStructure(a[1]))),
        new("structures create", "brain structure", "--name --description --json --yaml --display-field --field", "a new structure", On((b, a) =>
        {
            var spec = Spec(a, ("fields", a.All("--field").Select(FieldSpec)));
            spec["slug"] = a[1];
            return b.CreateStructure(spec);
        })),
        new("structures patch", "brain structure", "--slug --name --description --json --yaml --display-field --add-field --update-field --remove-field",
            "change a structure and its fields", On((b, a) => b.PatchStructure(a[1], Spec(a,
                ("addFields", a.All("--add-field").Select(FieldSpec)),
                ("updateFields", a.All("--update-field").Select(ReadObject)),
                ("removeFields", a.All("--remove-field").Select(s => (JsonNode)JsonValue.Create(s))))))),
        new("structures delete", "brain structure", "--yes", "delete a structure (--yes: and its records)", On((b, a) => b.DeleteStructure(a[1], a.Has("--yes")))),

        new("records list", "brain structure", "--q --where --sort --skip --take", "search, sort and page records (also: records search)", On((b, a) =>
            b.Search(a[1], a.One("--q"), a.All("--where").Select(ParseFilter).ToList(), a.One("--sort"), a.Whole("--skip") ?? 0, a.Whole("--take") ?? 50))),
        new("records get", "brain structure id", "", "one record", On((b, a) => b.GetRecord(a[1], a.Id(2)))),
        new("records create", "brain structure", "--set --json --yaml --tsv --by", "a new record, or several from a list or TSV (all or none)", On((b, a) =>
        {
            var sets = Sets(a);
            if (a.One("--tsv") is { } tsv)
            {
                if (a.Has("--json"))
                    throw new Usage("give --tsv, or --json or --yaml, but not both");
                var rows = Tsv.Read(tsv);
                foreach (var row in rows)
                {
                    foreach (var (field, value) in sets)
                        row[field] = value;
                }
                return b.CreateRecords(a[1], [.. rows.Select(r => ((JsonNode?)new JsonObject(), (IReadOnlyDictionary<string, string>)r))], a.Actor);
            }
            var given = a.One("--json") is { } json ? ReadJson(json) : new JsonObject();
            var items = given is JsonArray list ? list.ToList() : [given];
            var created = b.CreateRecords(a[1], [.. items.Select(i => (i, (IReadOnlyDictionary<string, string>)sets))], a.Actor);
            return given is JsonArray ? created : created[0]!;
        })),
        new("records update", "brain structure id", "--set --unset --json --yaml --version --by", "change some of a record's values", On((b, a) =>
        {
            var given = a.One("--json") is { } json ? ReadObject(json) : [];
            foreach (var field in a.All("--unset"))
                given[field] = null;
            return b.UpdateRecord(a[1], a.Id(2), given, Sets(a), a.Whole("--version"), a.Actor);
        })),
        new("records delete", "brain structure id", "--version --by", "delete a record", On((b, a) => b.DeleteRecord(a[1], a.Id(2), a.Whole("--version"), a.Actor))),
        new("records history", "brain structure id", "", "every change to a record, deleted or not", On((b, a) => b.History(a[1], a.Id(2)))),
    ];

    private static Func<Library, Arguments, JsonNode> On(Func<Brain, Arguments, JsonNode> run) => (library, arguments) =>
        library.Use(arguments[0], brain => run(brain, arguments));

    public static readonly App App = new()
    {
        Name = "rememb-arr",
        About = "structured memory for agents. Brains hold structures; structures hold records.",
        Commands = Commands,
        OptionHelp = OptionHelp,
        Aliases = new Dictionary<string, string> { ["records search"] = "records list" },
        FileOptions = ["--json", "--yaml", "--tsv", "--structure", "--field", "--add-field", "--update-field"],
        QueueFor = a => a.Count > 0 ? a[0] : null, // the first positional is always the brain, if there is one
        Notes = """
            fields:   "Name:Type[:target][:required][:validator[=setting]]", or a JSON object
                      types: Text Int Number Bool DateTime Guid Reference References
                      Reference points at one record of its target structure, References at any number
                      validators: regex=PATTERN email min=N max=N
            choosing: --set tags="@one,@two", or in JSON a list: {"tags": ["@one", "@two"]}
            changing: if a new value depends on the old one, pass the --version you read, or another writer's change is lost
            output formats, chosen with --format on any command:
                      yaml  the default
                      json  for scripts
                      tsv   the shortest: a header line, then a line each; of a record, only its id, version and values
            input formats, each inline, @file, or - for standard input:
                      --yaml and --json  wherever a command lists them
                      --tsv              records create only; References are like --set: 3,@two
            problems: {"errors": [...]} on standard error, always in JSON
            exit:     0 done, 1 refused, 2 wrong usage

            example:
              brains create my-project --structure "task=Title:Text:required,Points:Int:min=1" --structure "note=Body:Text,Tasks:References:task"
              records create my-project task --set title="Write the docs" --set points=2
              records create my-project note --set body="Nearly there" --set tasks="@Write the docs"
              records list my-project task --where "points[gte]=2" --sort -updated
            """,
    };

    // --- reading requests ---

    private static JsonNode ReadJson(string text)
    {
        try
        {
            var node = JsonNode.Parse(text);
            Visit(node);
            return node ?? throw new Usage("expected JSON, not null");
        }
        catch (Exception problem) when (problem is JsonException or ArgumentException)
        {
            throw new Usage($"can't read JSON: {problem.Message}");
        }
    }

    /// <summary>Looks at every property, because JsonNode only notices a repeated one (an ArgumentException) when it's read.</summary>
    private static void Visit(JsonNode? node)
    {
        foreach (var child in node switch { JsonObject o => o.Select(p => p.Value), JsonArray a => a, _ => [] })
            Visit(child);
    }

    private static JsonObject ReadObject(string text) => ReadJson(text) as JsonObject ?? throw new Usage("expected a JSON object");

    private static bool IsJson(string text) => text.TrimStart().StartsWith('{');

    private static (string Key, string Value) Pair(string text, string shape) =>
        text.IndexOf('=') is var i and > 0 ? (text[..i].Trim(), text[(i + 1)..]) : throw new Usage($"expected {shape}, not '{text}'");

    private static Dictionary<string, string> Sets(Arguments a)
    {
        var values = new Dictionary<string, string>();
        foreach (var (field, value) in a.All("--set").Select(s => Pair(s, "field=value")))
            values[field] = value;
        return values;
    }

    /// <summary>--json, with the short options on top; each list's items are added to the property of that name.</summary>
    private static JsonObject Spec(Arguments a, params (string Key, IEnumerable<JsonNode> Items)[] lists)
    {
        var spec = a.One("--json") is { } json ? ReadObject(json) : [];
        foreach (var (option, key) in new[] { ("--name", "name"), ("--description", "description"), ("--display-field", "displayField"), ("--slug", "slug") })
        {
            if (a.One(option) is { } value)
                spec[key] = value;
        }
        foreach (var (key, items) in lists)
        {
            foreach (var item in items)
            {
                if (spec[key] is null)
                    spec[key] = new JsonArray();
                (spec[key] as JsonArray ?? throw new Usage($"'{key}' must be a list")).Add(item);
            }
        }
        return spec;
    }

    private static JsonNode StructureSpec(string text)
    {
        if (IsJson(text))
            return ReadObject(text);
        var (slug, fields) = Pair(text, "slug=Name:Type,Name:Type");
        return new JsonObject { ["slug"] = slug, ["fields"] = new JsonArray([.. fields.Split(',').Select(f => FieldSpec(f.Trim()))]) };
    }

    private static JsonNode FieldSpec(string text)
    {
        if (IsJson(text))
            return ReadObject(text);
        var parts = new Queue<string>(text.Split(':', StringSplitOptions.TrimEntries));
        if (parts.Count < 2)
            throw new Usage($"expected Name:Type, not '{text}'");
        var field = new JsonObject { ["name"] = parts.Dequeue(), ["type"] = parts.Dequeue() };
        if (field["type"]!.ToString().ToLowerInvariant() is "reference" or "references")
            field["target"] = parts.TryDequeue(out var target) ? target : throw new Usage($"'{text}' needs a target structure: {text}:target");

        var validators = new JsonArray();
        foreach (var part in parts)
        {
            var equals = part.IndexOf('=');
            var codename = equals < 0 ? part : part[..equals];
            if (part == "required")
                field["required"] = true;
            else if (Validators.All.TryGetValue(codename, out var definition))
            {
                var validator = new JsonObject { ["codename"] = codename };
                if (equals >= 0)
                {
                    var setting = part[(equals + 1)..];
                    validator["settings"] = new JsonObject
                    {
                        [definition.Setting ?? "value"] = definition.Setting != "value" ? setting
                            : decimal.TryParse(setting, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var number) ? number
                            : throw new Usage($"{codename} needs a number, not '{setting}'"),
                    };
                }
                validators.Add(validator);
            }
            else
                throw new Usage($"'{part}' in '{text}' isn't 'required' or a validator ({string.Join(", ", Validators.All.Keys)}); use JSON for settings containing ':'");
        }
        if (validators.Count > 0)
            field["validators"] = validators;
        return field;
    }

    [GeneratedRegex(@"\A([^\[\]]+)(?:\[(\w+)\])?\z")]
    private static partial Regex FilterKey();

    private static Filter ParseFilter(string text)
    {
        const string shape = "field=value or field[op]=value";
        var (key, value) = Pair(text, shape);
        var match = FilterKey().Match(key);
        return match.Success
            ? new Filter(match.Groups[1].Value, match.Groups[2].Success ? match.Groups[2].Value : null, value)
            : throw new Usage($"expected {shape}, not '{text}'");
    }
}
