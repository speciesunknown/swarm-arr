using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using GraphQL;
using Inside = Arr.Inside;
using GraphQL.Resolvers;
using GraphQL.Types;

namespace ArrServer;

/// <summary>
/// A GraphQL schema over the agents and every memory, made from the structures they have now: each structure is a type whose
/// fields are its fields, and a Reference is a link to a record of its target. Read only. It asks rememb-arr and swarm-arr
/// in this process, through their queues, as their commands would.
/// </summary>
public sealed class Graph
{
    private const string Rememb = "rememb-arr";
    private const string Swarm = "swarm-arr";

    private static readonly HashSet<string> Taken = ["agents", "memories"];

    public required ISchema Schema { get; init; }

    /// <summary>What it was made from: the memories and their structures, with the GraphQL names given to them.</summary>
    public required JsonArray Memories { get; init; }

    // --- making it ---

    public static Graph Make()
    {
        var scalars = new Scalars();
        var memories = new JsonArray();
        foreach (var listed in Inside.Ask(Rememb, null, "brains", "list").AsArray())
            memories.Add(Describe(Inside.Ask(Rememb, null, "brains", "get", (string)listed!["slug"]!)));
        Name(memories);

        var field = Meta("Field", scalars, ("slug", scalars.Text), ("name", scalars.Text), ("field", scalars.Text), ("type", scalars.Text),
            ("target", scalars.Text), ("required", scalars.Bool));
        var structure = Meta("Structure", scalars, ("slug", scalars.Text), ("name", scalars.Text), ("description", scalars.Text), ("field", scalars.Text),
            ("type", scalars.Text), ("displayField", scalars.Text), ("records", scalars.Int), ("fields", List(field)));
        var memory = Meta("Memory", scalars, ("name", scalars.Text), ("description", scalars.Text), ("field", scalars.Text), ("structures", List(structure)));
        var agent = Meta("Agent", scalars, ("agent", scalars.Int), ("brain", scalars.Text), ("model", scalars.Text), ("state", scalars.Text),
            ("status", scalars.Text), ("started", scalars.Text), ("lastActive", scalars.Text), ("shared", new ListGraphType(new NonNullGraphType(scalars.Text))));
        agent.AddField(new FieldType
        {
            Name = "memories", Description = "its brain's own memory, then those it shares: only the structures it may use",
            ResolvedType = List(memory), Resolver = Sync(c => Of(c).MemoriesOf(Source(c))),
        });

        var query = new ObjectGraphType { Name = "Query" };
        query.AddField(new FieldType
        {
            Name = "agents", Description = "the running agents; with all, those that have finished too", ResolvedType = List(agent),
            Arguments = new QueryArguments(new QueryArgument(scalars.Bool) { Name = "all" }),
            Resolver = Sync(c => Of(c).Agents(c.GetArgument<bool?>("all") == true)),
        });
        query.AddField(new FieldType { Name = "memories", Description = "every memory and its structures", ResolvedType = List(memory), Resolver = Sync(_ => memories) });

        // One type for each structure, made first so that references can point at any of them.
        var types = new Dictionary<(string, string), ObjectGraphType>();
        foreach (var m in memories)
            foreach (var s in m!["structures"]!.AsArray())
                types[((string)m["name"]!, (string)s!["slug"]!)] = new ObjectGraphType { Name = (string)s["type"]!, Description = (string?)s["description"] is { Length: > 0 } d ? d : null };
        foreach (var m in memories)
        {
            var name = (string)m!["name"]!;
            var root = new ObjectGraphType { Name = Pascal(name) + "Memory", Description = (string?)m["description"] };
            foreach (var s in m["structures"]!.AsArray())
            {
                var slug = (string)s!["slug"]!;
                var type = types[(name, slug)];
                Fill(type, name, s, types, scalars);
                var page = new ObjectGraphType { Name = (string)s["type"]! + "Page" };
                page.AddField(new FieldType { Name = "total", ResolvedType = new NonNullGraphType(scalars.Int), Resolver = Sync(c => (int)(long)Source(c)["total"]!) });
                page.AddField(new FieldType { Name = "records", ResolvedType = List(type), Resolver = Sync(c => Source(c)["records"]) });
                root.AddField(new FieldType
                {
                    Name = (string)s["field"]!, Description = $"records of {slug}: q finds text in any Text field; where is field=value or field[op]=value", ResolvedType = new NonNullGraphType(page),
                    Arguments = new QueryArguments(
                        new QueryArgument(scalars.Text) { Name = "q" }, new QueryArgument(new ListGraphType(new NonNullGraphType(scalars.Text))) { Name = "where" },
                        new QueryArgument(scalars.Text) { Name = "sort" }, new QueryArgument(scalars.Int) { Name = "take" }, new QueryArgument(scalars.Int) { Name = "skip" }),
                    Resolver = Sync(c => Of(c).Records(name, slug, c.GetArgument<string?>("q"), c.GetArgument<List<string>?>("where"), c.GetArgument<string?>("sort"),
                        c.GetArgument<int?>("take"), c.GetArgument<int?>("skip"))),
                });
            }
            if (root.Fields.Count == 0)
                root.AddField(new FieldType { Name = "empty", Description = "this memory has no structures yet", ResolvedType = scalars.Bool, Resolver = Sync(_ => true) });
            query.AddField(new FieldType { Name = (string)m["field"]!, Description = (string?)m["description"], ResolvedType = new NonNullGraphType(root), Resolver = Sync(_ => new JsonObject()) });
        }
        return new Graph { Schema = new Schema { Query = query }, Memories = memories };
    }

    /// <summary>A structure's fields, then what rememb-arr keeps about each record, unless a field has its name.</summary>
    private static void Fill(ObjectGraphType type, string memory, JsonNode structure, Dictionary<(string, string), ObjectGraphType> types, Scalars scalars)
    {
        foreach (var f in structure["fields"]!.AsArray())
        {
            var slug = (string)f!["slug"]!;
            var kind = (string)f["type"]!;
            if (kind is "Reference" or "References")
            {
                var target = types[(memory, (string)f["target"]!)];
                var many = kind == "References";
                type.AddField(new FieldType
                {
                    Name = (string)f["field"]!, Description = $"{(many ? "records" : "a record")} of {f["target"]}", ResolvedType = many ? List(target) : target,
                    Resolver = Sync(c => Of(c).Follow(memory, (string)f["target"]!, Source(c)["values"]?[slug], many)),
                });
                continue;
            }
            ScalarGraphType scalar = kind switch { "Int" => scalars.Int, "Number" => scalars.Float, "Bool" => scalars.Bool, _ => scalars.Text };
            type.AddField(new FieldType { Name = (string)f["field"]!, ResolvedType = scalar, Resolver = Sync(c => Value(Source(c)["values"]?[slug], scalar)) });
        }
        foreach (var (name, scalar) in new (string, ScalarGraphType)[] { ("id", scalars.Int), ("label", scalars.Text), ("version", scalars.Int), ("created", scalars.Text), ("createdBy", scalars.Text), ("updated", scalars.Text), ("updatedBy", scalars.Text) })
            if (!type.HasField(name))
                type.AddField(new FieldType { Name = name, ResolvedType = name == "id" ? new NonNullGraphType(scalar) : scalar, Resolver = Sync(c => Value(Source(c)[name], scalar)) });
    }

    private static JsonObject Describe(JsonNode brain) => new()
    {
        ["name"] = (string?)brain["slug"], ["description"] = (string?)brain["description"],
        ["structures"] = new JsonArray([.. brain["structures"]!.AsArray().Select(s => (JsonNode)new JsonObject
        {
            ["slug"] = (string?)s!["slug"], ["name"] = (string?)s["name"], ["description"] = (string?)s["description"], ["displayField"] = (string?)s["displayField"],
            ["records"] = (long?)s["records"],
            ["fields"] = new JsonArray([.. s["fields"]!.AsArray().Select(f => (JsonNode)new JsonObject
            {
                ["slug"] = (string?)f!["slug"], ["name"] = (string?)f["name"], ["type"] = (string?)f["type"], ["target"] = (string?)f["target"], ["required"] = (bool?)f["required"] ?? false,
            })]),
        })]),
    };

    /// <summary>Gives each memory, structure and field the GraphQL name it goes by: letters, digits and _, unique where it must be.</summary>
    private static void Name(JsonArray memories)
    {
        var roots = new HashSet<string>(Taken);
        var typeNames = new HashSet<string> { "Query", "Agent", "Memory", "Structure", "Field" };
        foreach (var m in memories)
        {
            var name = (string)m!["name"]!;
            m["field"] = Unique(Camel(name), roots);
            typeNames.Add(Pascal(name) + "Memory");
            var inMemory = new HashSet<string> { "empty" };
            foreach (var s in m["structures"]!.AsArray())
            {
                s!["field"] = Unique(Camel((string)s["slug"]!), inMemory);
                var type = Unique(Pascal(name) + "_" + Pascal((string)s["slug"]!), typeNames);
                typeNames.Add(type + "Page");
                s["type"] = type;
                var inType = new HashSet<string>();
                foreach (var f in s["fields"]!.AsArray())
                    f!["field"] = Unique(Camel((string)f["slug"]!), inType);
            }
        }
    }

    private static string Unique(string name, HashSet<string> taken)
    {
        var chosen = name;
        for (var n = 2; !taken.Add(chosen); n++)
            chosen = $"{name}_{n}";
        return chosen;
    }

    /// <summary>contact-details becomes contactDetails; anything not allowed in a GraphQL name becomes _.</summary>
    public static string Camel(string slug)
    {
        var words = slug.Split(['-', ' ', '.'], StringSplitOptions.RemoveEmptyEntries);
        var text = new StringBuilder();
        foreach (var word in words)
            text.Append(text.Length == 0 ? word : char.ToUpperInvariant(word[0]) + word[1..]);
        var name = new string([.. text.ToString().Select(c => char.IsAsciiLetterOrDigit(c) || c == '_' ? c : '_')]);
        return name.Length == 0 || char.IsAsciiDigit(name[0]) || name.StartsWith("__") ? "m" + name : name;
    }

    public static string Pascal(string slug) => Camel(slug) is var name && char.IsAsciiLetterLower(name[0]) ? char.ToUpperInvariant(name[0]) + name[1..] : Camel(slug);

    private static ObjectGraphType Meta(string name, Scalars scalars, params (string Name, IGraphType Type)[] fields)
    {
        var type = new ObjectGraphType { Name = name };
        foreach (var (field, graphType) in fields)
            type.AddField(new FieldType
            {
                Name = field, ResolvedType = graphType,
                Resolver = Sync(c => graphType is ScalarGraphType scalar ? Value(Source(c)[field], scalar) : Source(c)[field] is JsonArray list ? list.Select(i => i is JsonValue ? Value(i, scalars.Text) : i).ToList() : null),
            });
        return type;
    }

    private static ListGraphType List(IGraphType type) => new(new NonNullGraphType(type));

    private static FuncFieldResolver<object?> Sync(Func<IResolveFieldContext, object?> resolve) => new(resolve);

    private static JsonObject Source(IResolveFieldContext c) => (JsonObject)c.Source!;

    private static Reader Of(IResolveFieldContext c) => (Reader)c.UserContext["reader"]!;

    private static object? Value(JsonNode? node, ScalarGraphType scalar) => node is not JsonValue value ? null : scalar switch
    {
        IntGraphType => value.GetValueKind() == JsonValueKind.Number ? (int)value.GetValue<long>() : null,
        FloatGraphType => value.GetValueKind() == JsonValueKind.Number ? value.GetValue<double>() : null,
        BooleanGraphType => value.GetValueKind() is JsonValueKind.True or JsonValueKind.False ? value.GetValue<bool>() : null,
        _ => value.GetValueKind() == JsonValueKind.String ? value.GetValue<string>() : value.ToJsonString(),
    };

    /// <summary>One of each, shared by the whole schema.</summary>
    private sealed class Scalars
    {
        public readonly StringGraphType Text = new();
        public readonly IntGraphType Int = new();
        public readonly FloatGraphType Float = new();
        public readonly BooleanGraphType Bool = new();
    }

    // --- answering a query ---

    /// <summary>What one query reads, kept for as long as it runs: a structure that's referred to is read once, not once a record.</summary>
    public sealed class Reader(Graph graph)
    {
        private readonly Dictionary<(string, string), Dictionary<long, JsonObject>> read = [];
        private readonly HashSet<(string, string)> whole = [];
        private JsonArray? brains;
        private readonly Lock gate = new();

        public object Agents(bool all)
        {
            var agents = Inside.Ask(Swarm, null, ["agents", "list", .. all ? new[] { "--all" } : []]).AsArray();
            var shared = Brains().ToDictionary(b => (string)b!["brain"]!, b => b!["shared"]?.DeepClone() ?? new JsonArray());
            return agents.Select(a =>
            {
                var agent = a!.DeepClone().AsObject();
                agent["shared"] = shared.GetValueOrDefault((string)agent["brain"]!)?.DeepClone() ?? new JsonArray();
                return agent;
            }).ToList();
        }

        public object MemoriesOf(JsonObject agent)
        {
            var result = new List<JsonNode>();
            void Add(string memory, string? only)
            {
                if (graph.Memories.FirstOrDefault(m => (string)m!["name"]! == memory) is not JsonObject found)
                    return;
                if (result.FirstOrDefault(m => (string)m["name"]! == memory) is JsonObject already)
                {
                    if (only is not null && !already["structures"]!.AsArray().Any(s => (string)s!["slug"]! == only))
                        already["structures"]!.AsArray().Add(found["structures"]!.AsArray().First(s => (string)s!["slug"]! == only)!.DeepClone());
                    return;
                }
                var copy = found.DeepClone().AsObject();
                if (only is not null)
                    copy["structures"] = new JsonArray([.. found["structures"]!.AsArray().Where(s => (string)s!["slug"]! == only).Select(s => s!.DeepClone())]);
                result.Add(copy);
            }
            Add((string)agent["brain"]!, null);
            foreach (var share in agent["shared"]?.AsArray() ?? [])
                if (((string)share!).Split('/') is var parts)
                    Add(parts[0], parts.Length > 1 ? parts[1] : null);
            return result;
        }

        public object Records(string memory, string structure, string? q, List<string>? where, string? sort, int? take, int? skip)
        {
            List<string> args = ["records", "list", memory, structure];
            if (q is { Length: > 0 })
                args.Add($"--q={q}");
            foreach (var filter in where ?? [])
                args.Add($"--where={filter}");
            if (sort is { Length: > 0 })
                args.Add($"--sort={sort}");
            if (take is not null)
                args.Add($"--take={take}");
            if (skip is not null)
                args.Add($"--skip={skip}");
            var page = Inside.Ask(Rememb, null, [.. args]).AsObject();
            lock (gate)
            {
                var known = Known(memory, structure);
                foreach (var r in page["records"]!.AsArray())
                    known[(long)r!["id"]!] = r.AsObject();
            }
            return page;
        }

        /// <summary>The records a Reference or References value points at; one that's gone is left out.</summary>
        public object? Follow(string memory, string target, JsonNode? value, bool many)
        {
            var ids = value switch
            {
                JsonArray list => list.Select(i => (long)i!).ToList(),
                JsonValue one when one.GetValueKind() == JsonValueKind.Number => [(long)one],
                _ => [],
            };
            List<JsonObject> found;
            lock (gate)
            {
                var known = Known(memory, target);
                var missing = ids.Where(id => !known.ContainsKey(id)).Distinct().ToList();
                // The first time, the whole structure as far as it goes, since the other rows will want it too; after that, only what's missing.
                if (missing.Count > 0)
                    foreach (var r in Inside.Ask(Rememb, null, ["records", "list", memory, target, .. whole.Add((memory, target)) ? ["--take=1000"] : new[] { $"--where=id[in]={string.Join(',', missing)}", $"--take={missing.Count}" }])["records"]!.AsArray())
                        known[(long)r!["id"]!] = r.AsObject();
                found = [.. ids.Where(known.ContainsKey).Select(id => known[id])];
            }
            return many ? found : found.FirstOrDefault();
        }

        private Dictionary<long, JsonObject> Known(string memory, string structure) =>
            read.TryGetValue((memory, structure), out var known) ? known : read[(memory, structure)] = [];

        private JsonArray Brains()
        {
            lock (gate)
                return brains ??= Inside.Ask(Swarm, null, "brains", "list").AsArray();
        }
    }
}
