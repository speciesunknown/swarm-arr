using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace Arr;

/// <summary>A search filter. With no Op, Text means "contains" and anything else "equals".</summary>
public record Filter(string Field, string? Op, string Value);

public sealed partial class Brain
{
    /// <summary>Stored is the values as last read: after a save, it's out of date and the new values are passed along separately.</summary>
    private record Row(long Id, byte[] Stored, long Version, string Created, string? CreatedBy, string Updated, string? UpdatedBy);

    private static readonly string[] Ops = ["eq", "ne", "like", "in", "gt", "gte", "lt", "lte", "null"];

    private static readonly Dictionary<string, (FieldType Type, Func<Row, object?> Value)> SystemFields = new()
    {
        ["id"] = (FieldType.Int, r => r.Id),
        ["version"] = (FieldType.Int, r => r.Version),
        ["created"] = (FieldType.DateTime, r => r.Created),
        ["updated"] = (FieldType.DateTime, r => r.Updated),
        ["created-by"] = (FieldType.Text, r => r.CreatedBy),
        ["updated-by"] = (FieldType.Text, r => r.UpdatedBy),
    };

    // --- commands ---

    public JsonObject GetRecord(string structureSlug, long id) => Reading(() =>
    {
        var structure = Find(structureSlug);
        var fields = Fields(structure.Id);
        var row = FindRecord(structure, id);
        return ShowRecord(structure, fields, row, ValuesOf(row, fields));
    });

    /// <summary>Creates them all, or none. Typed is text from the command line or TSV, applied on top of Given.</summary>
    public JsonArray CreateRecords(string structureSlug, IReadOnlyList<(JsonNode? Given, IReadOnlyDictionary<string, string> Typed)> items, string? actor) => Writing(() =>
    {
        var structure = Find(structureSlug);
        var fields = Fields(structure.Id);
        var created = new List<(Row, Dictionary<string, object?>)>();
        foreach (var ((given, typed), i) in items.Select((n, i) => (n, i)))
        {
            Dictionary<string, object?> values;
            try
            {
                values = Merge(fields, fields.ToDictionary(f => f.Slug, _ => (object?)null), given, typed);
            }
            catch (Rejected rejected) when (items.Count > 1)
            {
                foreach (var error in rejected.Errors)
                    error["path"] = $"[{i}].{error["path"]}";
                throw;
            }
            var now = Values.Now();
            var id = sql.Scalar(Sql.InsertRecord, structure.Id, Stored.Write(Stored.Empty, fields, values), now, actor);
            Log(id, 1, "Created", now, actor, fields, [], values);
            created.Add((new Row(id, Stored.Empty, 1, now, actor, now, actor), values));
        }
        return Present(structure, fields, created);
    });

    /// <summary>Merges values in; null clears. An update that changes nothing is a no-op: no new version, no history.</summary>
    public JsonObject UpdateRecord(string structureSlug, long id, JsonObject given, IReadOnlyDictionary<string, string> typed, long? version, string? actor) => Writing(() =>
    {
        var structure = Find(structureSlug);
        var fields = Fields(structure.Id);
        var row = FindRecord(structure, id);
        CheckVersion(row, version);
        var before = ValuesOf(row, fields);
        var after = Merge(fields, before, given, typed);
        if (fields.Any(f => !Values.Same(before[f.Slug], after[f.Slug])))
        {
            var now = Values.Now();
            sql.Execute(Sql.PatchRecord, Stored.Write(row.Stored, fields, after), now, actor, id);
            row = row with { Version = row.Version + 1, Updated = now, UpdatedBy = actor };
            Log(id, row.Version, "Updated", now, actor, fields, before, after);
        }
        return ShowRecord(structure, fields, row, after);
    });

    /// <summary>Refused while another record refers to it. Its history stays.</summary>
    public JsonObject DeleteRecord(string structureSlug, long id, long? version, string? actor) => Writing(() =>
    {
        var structure = Find(structureSlug);
        var row = FindRecord(structure, id);
        CheckVersion(row, version);
        var uses = new List<string>();
        foreach (var holder in Structures())
        {
            var fields = Fields(holder.Id);
            foreach (var field in fields.Where(f => f.Target == structure.Id))
                uses.AddRange(Rows(holder.Id).Where(r => r.Id != id && Values.Ids(Stored.ReadOne(r.Stored, field)).Contains(id))
                    .Select(r => $"{holder.Slug} {r.Id} ({field.Slug})"));
        }
        if (uses.Count > 0)
            throw new Rejected("record", $"{structureSlug} {id} is referred to by {string.Join(", ", uses)}", "in-use");

        var now = Values.Now();
        sql.Execute(Sql.DeleteRecord, now, actor, id);
        Log(id, row.Version + 1, "Deleted", now, actor, [], [], []);
        return new JsonObject { ["deleted"] = id, ["structure"] = structureSlug };
    });

    /// <summary>Oldest first. Works for deleted records too.</summary>
    public JsonArray History(string structureSlug, long id) => Reading(() =>
    {
        var structure = Find(structureSlug);
        if (sql.Scalar(Sql.CountRecordEver, id, structure.Id) == 0)
            throw new Rejected("record", $"{structureSlug} {id} not found", "not-found");
        return new JsonArray([.. sql.Query<JsonNode>(Sql.ListHistory, r => new JsonObject
        {
            ["version"] = r.GetInt64(0), ["kind"] = r.GetString(1), ["at"] = r.GetString(2), ["by"] = TextOrNull(r, 3), ["changes"] = JsonNode.Parse(r.GetString(4)),
        }, id)]);
    });

    /// <summary>
    /// q: text in any Text field; * and ? are wildcards. Filters must all match. Sort: a field, or -field for
    /// descending; missing values go last either way round.
    /// </summary>
    public JsonObject Search(string structureSlug, string? q, IReadOnlyList<Filter> filters, string? sort, int skip, int take) => Reading(() =>
    {
        if (skip < 0 || take < 0)
            throw new Rejected(skip < 0 ? "skip" : "take", "can't be below 0");
        var structure = Find(structureSlug);
        var fields = Fields(structure.Id);
        JsonObject Page(long total, List<(Row, Dictionary<string, object?>)> records) => new()
        {
            ["structure"] = structureSlug, ["total"] = total, ["skip"] = skip, ["take"] = take, ["records"] = Present(structure, fields, records),
        };
        if (string.IsNullOrWhiteSpace(q) && filters.Count == 0 && sort is null)
        {
            // Nothing to look for, so read only the records to show.
            var rows = sql.Query(Sql.PageRecords, ReadRow, structure.Id, take, skip);
            return Page(Count(structure.Id), rows.Select(r => (r, ValuesOf(r, fields))).ToList());
        }

        var types = SystemFields.ToDictionary(f => f.Key, f => f.Value.Type);
        foreach (var field in fields)
            types[field.Slug] = field.Type;

        var found = Rows(structure.Id).Select(row =>
        {
            var values = ValuesOf(row, fields);
            foreach (var (name, field) in SystemFields)
                values[name] = field.Value(row);
            return (Row: row, Values: values);
        });

        if (!string.IsNullOrWhiteSpace(q))
        {
            var matches = Like(q.Trim());
            var texts = fields.Where(f => f.Type == FieldType.Text).Select(f => f.Slug).ToList();
            found = found.Where(x => texts.Any(t => matches(x.Values[t])));
        }
        foreach (var filter in filters)
        {
            if (!types.TryGetValue(filter.Field, out var type))
                throw new Rejected($"where.{filter.Field}", $"no field '{filter.Field}'", "unknown");
            var test = Test(filter, type);
            found = found.Where(x => test(x.Values[filter.Field]));
        }
        if (sort is not null)
        {
            var descending = sort.StartsWith('-');
            var name = descending ? sort[1..] : sort;
            if (!types.TryGetValue(name, out var type) || type == FieldType.References)
                throw new Rejected("sort", $"can't sort by '{name}'");
            var ordered = found.OrderBy(x => x.Values[name] is null);
            found = descending ? ordered.ThenByDescending(x => x.Values[name], ValueOrder) : ordered.ThenBy(x => x.Values[name], ValueOrder);
        }

        var all = found.ToList();
        return Page(all.Count, all.Skip(skip).Take(take).ToList());
    });

    // --- reading and showing ---

    private List<Row> Rows(long structureId) => sql.Query(Sql.ListRecords, ReadRow, structureId);

    private static Row ReadRow(SqliteDataReader r) =>
        new(r.GetInt64(0), r.GetFieldValue<byte[]>(1), r.GetInt64(2), r.GetString(3), TextOrNull(r, 4), r.GetString(5), TextOrNull(r, 6));

    private Row FindRecord(Structure structure, long id) =>
        sql.Query(Sql.GetRecord, ReadRow, structure.Id, id).SingleOrDefault() ?? throw new Rejected("record", $"{structure.Slug} {id} not found", "not-found");

    private static Dictionary<string, object?> ValuesOf(Row row, List<Field> fields) => Stored.Read(row.Stored, fields);

    private static string Label(Structure structure, long id, object? displayed) =>
        displayed is not null && Values.Show(displayed) is { Length: > 0 } text ? text : $"{structure.Name} {id}";

    /// <summary>Record ID → label, for the live records of a structure: those with these IDs, or all of them.</summary>
    private Dictionary<long, string> Labels(long structureId, IReadOnlyCollection<long>? ids = null)
    {
        if (ids is { Count: 0 })
            return [];
        var structure = ById(structureId);
        var display = DisplayField(structure, Fields(structureId));
        var rows = ids is null ? Rows(structureId) : sql.Query(Sql.ListRecordsById, ReadRow, structureId, $"[{string.Join(',', ids)}]");
        return rows.ToDictionary(r => r.Id, r => Label(structure, r.Id, display is null ? null : Stored.ReadOne(r.Stored, display)));
    }

    private JsonObject ShowRecord(Structure structure, List<Field> fields, Row row, Dictionary<string, object?> values)
    {
        var shown = Present(structure, fields, [(row, values)]);
        var record = shown[0]!.AsObject();
        shown.Clear(); // detaches it
        return record;
    }

    /// <summary>Records as they're returned. Takes their values separately, so a saved record needn't be read back.</summary>
    private JsonArray Present(Structure structure, List<Field> fields, List<(Row Row, Dictionary<string, object?> Values)> records)
    {
        var display = DisplayField(structure, fields);
        var targets = fields.Where(f => f.Target is not null).GroupBy(f => f.Target!.Value).ToDictionary(g => g.Key, g =>
            Labels(g.Key, records.SelectMany(r => g.SelectMany(f => Values.Ids(r.Values[f.Slug]))).ToHashSet()));
        var result = new JsonArray();
        foreach (var (row, values) in records)
        {
            var shown = new JsonObject();
            var labels = new JsonObject();
            foreach (var field in fields)
            {
                shown[field.Slug] = Values.ToJson(values[field.Slug]);
                if (field.Target is not { } target || values[field.Slug] is not { } chosen)
                    continue;
                var chosenLabels = new JsonObject();
                foreach (var id in Values.Ids(chosen))
                    chosenLabels[id.ToString()] = targets[target].GetValueOrDefault(id);
                labels[field.Slug] = chosenLabels;
            }
            var record = new JsonObject
            {
                ["id"] = row.Id, ["structure"] = structure.Slug, ["label"] = Label(structure, row.Id, display is null ? null : values[display.Slug]), ["version"] = row.Version,
                ["created"] = row.Created, ["createdBy"] = row.CreatedBy, ["updated"] = row.Updated, ["updatedBy"] = row.UpdatedBy,
                ["values"] = shown,
            };
            if (labels.Count > 0)
                record["labels"] = labels;
            result.Add(record);
        }
        return result;
    }

    // --- writing ---

    private static void CheckVersion(Row row, long? expected)
    {
        if (expected is not null && expected != row.Version)
            throw new Rejected("version", $"expected version {expected}, but it's at version {row.Version}: read it again", "conflict");
    }

    private void Log(long id, long version, string kind, string at, string? actor, List<Field> fields, Dictionary<string, object?> before, Dictionary<string, object?> after) =>
        sql.Execute(Sql.InsertHistory, id, version, kind, at, actor, Stored.Changes(fields, before, after));

    /// <summary>
    /// The record after applying the given JSON values (null clears) and then the typed ones. The whole record is
    /// checked, so a record is valid after every save, and every problem is reported at once.
    /// </summary>
    private Dictionary<string, object?> Merge(List<Field> fields, Dictionary<string, object?> before, JsonNode? given, IReadOnlyDictionary<string, string> typed)
    {
        if (given is not JsonObject values)
            throw new Rejected("values", "expected a JSON object of field slugs and values");
        var bySlug = fields.ToDictionary(f => f.Slug);
        var after = new Dictionary<string, object?>(before);
        var errors = new List<JsonObject>();
        var wrong = new HashSet<string>();

        foreach (var name in values.Select(v => v.Key).Union(typed.Keys))
        {
            if (!bySlug.TryGetValue(name, out var field))
            {
                errors.Add(Rejected.Error($"values.{name}", $"no field '{name}': use {string.Join(", ", bySlug.Keys)}", name, "unknown"));
                continue;
            }
            try
            {
                var node = typed.TryGetValue(name, out var text) ? Values.FromText(field.Type, text) : values[name];
                after[name] = node is null or JsonArray { Count: 0 } ? null
                    : field.Type.IsReference() ? Resolve(field, node)
                    : Values.Normalise(field.Type, node);
            }
            catch (BadValue problem)
            {
                wrong.Add(name);
                errors.Add(Rejected.Error($"values.{name}", problem.Message, name, field.Type.IsReference() ? "reference" : "type"));
            }
        }

        foreach (var field in fields.Where(f => !wrong.Contains(f.Slug)))
        {
            if (after[field.Slug] is not { } value || (value is string text && string.IsNullOrWhiteSpace(text)))
            {
                if (field.Required)
                    errors.Add(Rejected.Error($"values.{field.Slug}", "required", field.Slug, "required"));
                continue;
            }
            foreach (var (codename, message) in Arr.Validators.Failures(value, field.Validators))
                errors.Add(Rejected.Error($"values.{field.Slug}", message, field.Slug, codename));
        }
        return errors.Count == 0 ? after : throw new Rejected([.. errors]);
    }

    /// <summary>Replaces each @label with the ID of the one record so labelled (ignoring case), and checks the records exist.</summary>
    private object Resolve(Field field, JsonNode node)
    {
        if (field.Type == FieldType.References && node is not JsonArray)
            throw new BadValue("expected a list in JSON, like [3, 4] or [\"@one\", \"@two\"]");
        Dictionary<long, string>? all = null; // only needed to find a record by its label
        JsonNode? LookUp(JsonNode? item)
        {
            if (Json.Text(item) is not { } text || !text.StartsWith('@'))
                return item?.DeepClone();
            all ??= Labels(field.Target!.Value);
            var matches = all.Where(l => l.Value.Equals(text[1..], StringComparison.OrdinalIgnoreCase)).Select(l => l.Key).ToList();
            return matches.Count == 1
                ? JsonValue.Create(matches[0])
                : throw new BadValue($"{matches.Count} records are labelled '{text[1..]}'" + (matches.Count > 0 ? $": {string.Join(", ", matches)}" : ""));
        }

        var value = Values.Normalise(field.Type, node is JsonArray list ? new JsonArray([.. list.Select(LookUp)]) : LookUp(node)!);
        var chosen = Values.Ids(value);
        var found = Labels(field.Target!.Value, chosen);
        var missing = chosen.Where(id => !found.ContainsKey(id)).ToList();
        return missing.Count == 0 ? value : throw new BadValue($"no {ById(field.Target.Value).Slug} with ID {string.Join(", ", missing)}");
    }

    // --- searching ---

    /// <summary>Orders values of one type; text ignores case.</summary>
    private static readonly IComparer<object?> ValueOrder = Comparer<object?>.Create((a, b) =>
        a is string x && b is string y ? StringComparer.OrdinalIgnoreCase.Compare(x, y) : Comparer<object?>.Default.Compare(a, b));

    /// <summary>Matches text against a pattern with * and ?, ignoring case; without any, "contains".</summary>
    private static Func<object?, bool> Like(string pattern)
    {
        if (!pattern.Contains('*') && !pattern.Contains('?'))
            pattern = $"*{pattern}*";
        var regex = new Regex(@"\A" + Regex.Escape(pattern).Replace(@"\*", ".*").Replace(@"\?", ".") + @"\z",
            RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
        return value => value is string text && regex.IsMatch(text);
    }

    private static Func<object?, bool> Test(Filter filter, FieldType type)
    {
        var path = $"where.{filter.Field}";
        var op = filter.Op ?? (type == FieldType.Text ? "like" : "eq");
        if (!Ops.Contains(op))
            throw new Rejected(path, $"unknown operator '{op}': use one of {string.Join(", ", Ops)}");
        if (op == "null")
            return bool.TryParse(filter.Value, out var isNull) ? v => v is null == isNull : throw new Rejected(path, "null takes true or false");
        if (op == "like")
            return type == FieldType.Text ? Like(filter.Value) : throw new Rejected(path, "like is for Text fields");
        if (op is "gt" or "gte" or "lt" or "lte" && type is not (FieldType.Int or FieldType.Number or FieldType.DateTime))
            throw new Rejected(path, $"{op} can't be used on a {type} field");

        // A References field matches by the IDs in its list.
        var itemType = type == FieldType.References ? FieldType.Reference : type;
        List<object> wanted;
        try
        {
            var texts = op == "in" ? filter.Value.Split(',', StringSplitOptions.TrimEntries) : [filter.Value];
            wanted = texts.Select(t => Values.Normalise(itemType, Values.FromText(itemType, t))).ToList();
        }
        catch (BadValue problem)
        {
            throw new Rejected(path, itemType == FieldType.Reference ? "expected a record ID" : problem.Message, "type");
        }

        bool Has(object? v) => v is List<long> ids ? ids.Any(id => wanted.Contains(id)) : v is not null && wanted.Contains(v);
        int Compare(object? v) => ValueOrder.Compare(v, wanted[0]);
        return op switch
        {
            "ne" => v => !Has(v),
            "gt" => v => v is not null && Compare(v) > 0,
            "gte" => v => v is not null && Compare(v) >= 0,
            "lt" => v => v is not null && Compare(v) < 0,
            "lte" => v => v is not null && Compare(v) <= 0,
            _ => Has, // eq, in
        };
    }
}
