using System.Text.Json.Nodes;
using Arr;

namespace SwarmArr;

/// <summary>
/// Everything swarm-arr knows, in one brain file of its own: that gives it history, versions and checks. The brains'
/// memories are elsewhere, in rememb-arr.
/// </summary>
public static class Store
{
    public const string Name = "swarm";

    private const string Spec = """
        {"description": "How to start each brain's agents, the agents started, and the mail between brains", "structures": [
          {"slug": "brain", "fields": [
            {"name": "Name", "type": "Text", "required": true},
            {"name": "Model", "type": "Text", "required": true, "validators": [{"codename": "regex", "settings": {"pattern": "\\A[A-Za-z0-9][A-Za-z0-9._:/@\\[\\]-]*\\z"}}]},
            {"name": "Connector", "type": "Text", "required": true, "description": "The kind of program it is"},
            {"name": "Dir", "type": "Text", "required": true},
            {"name": "Shared", "type": "Text", "description": "Other memories its agents use, or single structures in them (memory/structure), with spaces between"},
            {"name": "Output", "type": "Text", "description": "Where its agents put the files they make; blank for the default"},
            {"name": "Context", "type": "Text"}]},
          {"slug": "agent", "fields": [
            {"name": "Brain", "type": "Text", "required": true},
            {"name": "Model", "type": "Text", "required": true, "validators": [{"codename": "regex", "settings": {"pattern": "\\A[A-Za-z0-9][A-Za-z0-9._:/@\\[\\]-]*\\z"}}]},
            {"name": "Connector", "type": "Text", "required": true, "description": "The kind of program it is"},
            {"name": "Dir", "type": "Text", "required": true},
            {"name": "Context", "type": "Text"},
            {"name": "Prompt", "type": "Text", "required": true},
            {"name": "Passphrase", "type": "Guid", "required": true},
            {"name": "Session", "type": "Text", "description": "Its connector's ID for it"},
            {"name": "State", "type": "Text", "required": true},
            {"name": "Status", "type": "Text"},
            {"name": "Paused", "type": "Bool", "description": "It's been told to pause"},
            {"name": "Held", "type": "Bool", "description": "It has paused"},
            {"name": "Inbox", "type": "Text", "description": "What it hasn't been told yet"},
            {"name": "Told", "type": "Int", "description": "The last mail it was told about"},
            {"name": "Problem", "type": "Text", "description": "Why it couldn't be started"}]},
          {"slug": "thread", "description": "Mail between two brains", "fields": [
            {"name": "From", "type": "Text", "required": true, "description": "The brain that began it"},
            {"name": "To", "type": "Text", "required": true},
            {"name": "Summary", "type": "Text", "required": true, "description": "Its first message's"}]},
          {"slug": "message", "description": "One message in a thread", "fields": [
            {"name": "Thread", "type": "Int", "required": true},
            {"name": "From", "type": "Text", "required": true},
            {"name": "To", "type": "Text", "required": true},
            {"name": "Summary", "type": "Text", "required": true},
            {"name": "Detail", "type": "Text"},
            {"name": "Read", "type": "Bool", "description": "Its recipient has read it"}]}]}
        """;

    public static readonly IReadOnlyDictionary<string, string> NoText = new Dictionary<string, string>();

    /// <summary>Runs on the store, making it the first time. Its queue keeps two commands from both making it.</summary>
    public static Func<Library, Arguments, JsonNode> On(Func<Brain, Arguments, JsonNode> run) => (library, arguments) =>
    {
        if (!library.Has(Name))
            library.Create(Name, JsonNode.Parse(Spec)!.AsObject());
        return library.Use(Name, store =>
        {
            if (!upToDate)
                AddMissingFields(store);
            upToDate = true;
            return run(store, arguments);
        });
    };

    private static bool upToDate;

    /// <summary>A store made by an earlier version lacks the structures and fields added since.</summary>
    private static void AddMissingFields(Brain store)
    {
        var made = store.ListStructures().Select(s => (string)s!["slug"]!).ToHashSet();
        foreach (var structure in JsonNode.Parse(Spec)!["structures"]!.AsArray())
        {
            var slug = (string)structure!["slug"]!;
            if (!made.Contains(slug))
            {
                store.CreateStructure(structure.DeepClone().AsObject());
                continue;
            }
            var has = store.GetStructure(slug)["fields"]!.AsArray().Select(f => (string)f!["name"]!).ToHashSet();
            var missing = structure["fields"]!.AsArray().Where(f => !has.Contains((string)f!["name"]!)).Select(f => f!.DeepClone()).ToArray();
            if (missing.Length > 0)
                store.PatchStructure(slug, new JsonObject { ["addFields"] = new JsonArray(missing) });
        }
    }

    public static List<JsonNode> Find(Brain store, string structure, string sort, params Filter[] filters) =>
        [.. store.Search(structure, null, filters, sort, 0, int.MaxValue)["records"]!.AsArray().Select(r => r!)];

    public static long Id(JsonNode record) => (long)record["id"]!;

    public static string? Text(JsonNode record, string field) => (string?)record["values"]![field];

    public static bool Is(JsonNode record, string field) => (bool?)record["values"]![field] ?? false;

    /// <summary>The options of these names that were given, as values; a blank one clears the field.</summary>
    public static JsonObject Given(Arguments a, params string[] names)
    {
        var given = new JsonObject();
        foreach (var name in names)
        {
            if (a.One($"--{name}") is { } value)
                given[name] = string.IsNullOrWhiteSpace(value) ? null : value;
        }
        return given;
    }

    public static string Needed(Arguments a, string option) =>
        a.One(option) is { } value && !string.IsNullOrWhiteSpace(value) ? value : throw new Usage($"this needs {option}");
}

/// <summary>How each brain's agents are started.</summary>
public static class Brains
{
    public static JsonNode List(Brain store) => new JsonArray([.. Store.Find(store, "brain", "name").Select(Show)]);

    public static JsonNode Get(Brain store, string name) => Find(store, name)
        ?? throw new Rejected("brain", $"brain '{name}' isn't configured: use brains create", "not-found");

    /// <summary>Configures a brain, and gives it an empty memory unless rememb-arr already has one by that name.</summary>
    public static JsonNode Create(Brain store, Arguments a)
    {
        var name = a.One("--name")!;
        if (!Slugs.IsValid(name))
            throw new Rejected("brain", $"'{name}' isn't a valid brain name: use lowercase letters, digits and single hyphens");
        if (Find(store, name) is not null)
            throw new Rejected("brain", $"brain '{name}' is already configured: use brains configure", "conflict");
        var given = Store.Given(a, "connector", "model", "dir", "output", "shared", "context");
        Check(given, name);
        given["name"] = name;
        given["connector"] ??= Connectors.Default;
        var made = store.CreateRecords("brain", [(given, Store.NoText)], a.Actor)[0]!;
        try
        {
            var isNew = Memory.Ensure(name, a.One("--description"), a.Actor);
            var shown = Show(made).AsObject();
            shown["memory"] = isNew ? "created" : "already there";
            EnsureShared(made, a.Actor);
            return shown;
        }
        catch
        {
            store.DeleteRecord("brain", Store.Id(made), null, a.Actor);
            throw;
        }
    }

    public static JsonNode Configure(Brain store, Arguments a)
    {
        var name = a.One("--name")!;
        var given = Store.Given(a, "connector", "model", "dir", "output", "shared", "context");
        Check(given, name);
        var changed = store.UpdateRecord("brain", Store.Id(Get(store, name)), given, Store.NoText, a.Whole("--version"), a.Actor);
        if (a.One("--description") is { } description)
            Memory.Ask(a.Actor, "brains", "update", name, $"--description={description}");
        if (given.ContainsKey("shared"))
            EnsureShared(changed, a.Actor);
        return Show(changed);
    }

    public static JsonNode Forget(Brain store, Arguments a)
    {
        var name = a.One("--name")!;
        store.DeleteRecord("brain", Store.Id(Get(store, name)), a.Whole("--version"), a.Actor);
        return new JsonObject { ["forgotten"] = name };
    }

    public static JsonNode Show(JsonNode record) => new JsonObject
    {
        ["brain"] = Store.Text(record, "name"), ["connector"] = Store.Text(record, "connector"), ["model"] = Store.Text(record, "model"), ["dir"] = Store.Text(record, "dir"), ["output"] = Output(record),
        ["shared"] = new JsonArray([.. Shared(record).Select(s => (JsonNode)s)]), ["context"] = Store.Text(record, "context"),
        ["version"] = (long)record["version"]!, ["updated"] = (string?)record["updated"], ["updatedBy"] = (string?)record["updatedBy"],
    };

    /// <summary>Where a brain's agents put the files they make. The default is outside any project, so it needs no tidying there.</summary>
    public static string Output(JsonNode brain) => Store.Text(brain, "output") ?? Path.Combine(Cli.App.Home, "output", Store.Text(brain, "name")!);

    /// <summary>What a brain's agents use besides its own memory: each is a memory, or memory/structure.</summary>
    public static string[] Shared(JsonNode brain) => Store.Text(brain, "shared")?.Split(' ') ?? [];

    private static void EnsureShared(JsonNode brain, string? actor)
    {
        foreach (var memory in Shared(brain).Select(s => s.Split('/')[0]).Distinct())
            Memory.Ensure(memory, null, actor);
    }

    private static JsonNode? Find(Brain store, string name) => Store.Find(store, "brain", "name", new Filter("name", "eq", name)).FirstOrDefault();

    private static void Check(JsonObject given, string name)
    {
        if ((string?)given["shared"] is { } shared)
        {
            var others = shared.Split([' ', ',', '\n', '\r', '\t'], StringSplitOptions.RemoveEmptyEntries).Distinct().ToList();
            foreach (var other in others)
            {
                var parts = other.Split('/');
                if (parts.Length > 2 || !parts.All(Slugs.IsValid))
                    throw new Rejected("values.shared", $"'{other}' should be a brain, or brain/structure");
                if (parts[0] == name)
                    throw new Rejected("values.shared", $"'{other}' is in its own memory: list only the others");
            }
            others.RemoveAll(o => o.Contains('/') && others.Contains(o.Split('/')[0])); // the whole memory is shared anyway
            given["shared"] = others.Count > 0 ? string.Join(' ', others) : null;
        }
        if ((string?)given["connector"] is { } connector)
            Connectors.Make(connector); // refuses an unknown one
        if ((string?)given["dir"] is { } dir && !Directory.Exists(dir))
            throw new Rejected("values.dir", $"there's no folder {dir}", "not-found");
    }
}
