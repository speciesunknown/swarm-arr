using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;

namespace Arr;

public record Structure(long Id, string Slug, string Name, string Description, long? DisplayField, long Version);

public record Field(long Id, string Slug, string Name, string Description, FieldType Type, bool Required, long? Target, JsonArray Validators, long Order);

/// <summary>
/// A brain: one SQLite file holding structures (defined at runtime by typed fields), records and their history.
/// Record values are stored as JSON keyed by field ID, not slug. So removing a field only hides it, and a new field that
/// reuses its slug starts empty. This part is the file and the structures; records are in Brain.Records.cs.
/// </summary>
public sealed partial class Brain : IDisposable
{
    private const long Format = 1;

    private readonly string slug;
    private readonly SqliteConnection db;
    private readonly SqlWriter sql;

    // The live structures by slug, and their fields by structure ID, once read. Forgotten when any of it changes.
    private List<Structure>? structures;
    private readonly Dictionary<long, List<Field>> fieldsOf = [];

    public Brain(string slug, string path, bool isNew = false)
    {
        this.slug = slug;
        // No pooling: a pooled connection would keep the file open after Dispose.
        db = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path, Mode = SqliteOpenMode.ReadWrite, ForeignKeys = true, Pooling = false, DefaultTimeout = 15,
        }.ToString());
        sql = new SqlWriter(db);
        try
        {
            db.Open();
            var format = sql.Scalar(Sql.GetFormat);
            if (format != (isNew ? 0 : Format))
                throw new Rejected("brain", $"brain '{slug}' has format {format}, but this tool reads format {Format}");
            sql.ExecuteOnce(Sql.UseLog);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        sql.Dispose();
        db.Dispose();
    }

    private static string? TextOrNull(SqliteDataReader row, int column) => row.IsDBNull(column) ? null : row.GetString(column);

    private static long? LongOrNull(SqliteDataReader row, int column) => row.IsDBNull(column) ? null : row.GetInt64(column);

    /// <summary>All or nothing. Writers queue up, so what a writer reads can't change before it saves.</summary>
    private T InTransaction<T>(bool write, Func<T> work)
    {
        using var current = sql.Transaction = db.BeginTransaction(deferred: !write);
        try
        {
            var result = work();
            current.Commit();
            return result;
        }
        catch
        {
            ForgetSchema(); // what was read may include changes that are about to be undone
            throw;
        }
        finally
        {
            sql.Transaction = null; // disposing an uncommitted transaction rolls it back
        }
    }

    private T Reading<T>(Func<T> work) => InTransaction(write: false, work);

    private T Writing<T>(Func<T> work) => InTransaction(write: true, work);

    // --- the brain itself ---

    public void Initialise(JsonObject spec) => Writing(() =>
    {
        Json.Object(spec, "brain", "name", "description", "structures");
        sql.ExecuteOnce(Sql.Schema);
        sql.ExecuteOnce($"PRAGMA user_version = {Format}");
        sql.Execute(Sql.InsertBrain,
            Json.TextOr(spec, "name", Slugs.ToName(slug), "brain"), Json.TextOr(spec, "description", "", "brain", canBeBlank: true), Values.Now());
        AddStructures(Json.List(spec, "structures", "structures"));
        return true;
    });

    public JsonObject Describe() => Reading(ShowBrain);

    public JsonObject Update(JsonObject spec) => Writing(() =>
    {
        Json.Object(spec, "brain", "name", "description");
        var (name, description) = sql.Query(Sql.GetBrain, r => (r.GetString(0), r.GetString(1))).Single();
        sql.Execute(Sql.PatchBrain,
            Json.TextOr(spec, "name", name, "brain"), Json.TextOr(spec, "description", description, "brain", canBeBlank: true));
        return ShowBrain();
    });

    private JsonObject ShowBrain() =>
        sql.Query(Sql.GetBrain, r => new JsonObject
        {
            ["slug"] = slug, ["name"] = r.GetString(0), ["description"] = r.GetString(1), ["created"] = r.GetString(2), ["structures"] = ShowAll(),
        }).Single();

    // --- structures ---

    public JsonArray ListStructures() => Reading(ShowAll);

    public JsonObject GetStructure(string structure) => Reading(() => Show(Find(structure)));

    public JsonObject CreateStructure(JsonObject spec) => Writing(() =>
    {
        AddStructures([spec]);
        return Show(Find(spec["slug"]!.GetValue<string>()));
    });

    /// <summary>Changes a schema. Existing records aren't re-checked when rules tighten; their next save must pass.</summary>
    public JsonObject PatchStructure(string structureSlug, JsonObject spec) => Writing(() =>
    {
        Json.Object(spec, "structure", "slug", "name", "description", "displayField", "addFields", "updateFields", "removeFields");
        var structure = Find(structureSlug);
        var newSlug = Json.TextOr(spec, "slug", structureSlug, "structure");
        if (newSlug != structureSlug)
            CheckNewSlug(newSlug, "structure");

        var bySlug = Fields(structure.Id).ToDictionary(f => f.Slug);
        Field Existing(JsonNode? node, string path) =>
            Json.Text(node) is { } s && bySlug.TryGetValue(s, out var found) ? found : throw new Rejected(path, $"no field '{node}'", "unknown");

        foreach (var (node, i) in Json.List(spec, "updateFields", "updateFields").Select((n, i) => (n, i)))
        {
            var path = $"updateFields[{i}]";
            var update = Json.Object(node, path, "slug", "name", "description", "required", "validators", "order");
            var field = Existing(update["slug"], path);
            var (required, validators, order) = Settings(update, field.Type, field.Required, field.Validators, field.Order, path);
            ChangeSchema(Sql.PatchField,
                Json.TextOr(update, "name", field.Name, path), Json.TextOr(update, "description", field.Description, path, canBeBlank: true),
                required, validators.ToJsonString(), order, field.Id);
        }

        foreach (var (node, i) in Json.List(spec, "removeFields", "removeFields").Select((n, i) => (n, i)))
            ChangeSchema(Sql.ArchiveField, Values.Now(), Existing(node, $"removeFields[{i}]").Id);

        AddFields(structure.Id, Json.List(spec, "addFields", "addFields"), "addFields");
        if (Fields(structure.Id).Count == 0)
            throw new Rejected("removeFields", "a structure needs at least one field");
        SetDisplayField(structure.Id, spec["displayField"]);
        ChangeSchema(Sql.PatchStructure,
            newSlug, Json.TextOr(spec, "name", structure.Name, "structure"),
            Json.TextOr(spec, "description", structure.Description, "structure", canBeBlank: true), structure.Id);
        return Show(Find(newSlug));
    });

    /// <summary>Hides the structure and its records. Refused while another structure refers to it.</summary>
    public JsonObject DeleteStructure(string structureSlug, bool withRecords) => Writing(() =>
    {
        var structure = Find(structureSlug);
        var uses = Structures().Where(s => s.Id != structure.Id)
            .SelectMany(s => Fields(s.Id).Where(f => f.Target == structure.Id).Select(f => $"{s.Slug}.{f.Slug}")).ToList();
        if (uses.Count > 0)
            throw new Rejected("structure", $"'{structureSlug}' is referred to by {string.Join(", ", uses)}", "in-use");
        var count = Count(structure.Id);
        if (count > 0 && !withRecords)
            throw new Rejected("structure", $"'{structureSlug}' has {count} record(s): add --yes to delete them too", "confirm");
        ChangeSchema(Sql.ArchiveStructure, Values.Now(), structure.Id);
        return new JsonObject { ["deleted"] = structureSlug, ["records"] = count };
    });

    private void ForgetSchema()
    {
        structures = null;
        fieldsOf.Clear();
    }

    /// <summary>Every statement that changes structures or fields has to come through here.</summary>
    private void ChangeSchema(string statement, params object?[] args)
    {
        ForgetSchema();
        sql.Execute(statement, args);
    }

    private List<Structure> Structures() => structures ??= sql.Query(Sql.ListStructures,
        r => new Structure(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetString(3), LongOrNull(r, 4), r.GetInt64(5)));

    private Structure Find(string structure) =>
        Structures().Find(s => s.Slug == structure)
        ?? throw new Rejected("structure", $"structure '{structure}' not found in brain '{slug}'", "not-found");

    private Structure ById(long id) => Structures().Single(s => s.Id == id);

    private List<Field> Fields(long structureId)
    {
        if (!fieldsOf.TryGetValue(structureId, out var fields))
        {
            fieldsOf[structureId] = fields = sql.Query(Sql.ListFields,
                r => new Field(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetString(3), Enum.Parse<FieldType>(r.GetString(4)), r.GetBoolean(5),
                    LongOrNull(r, 6), JsonNode.Parse(r.GetString(7))!.AsArray(), r.GetInt64(8)), structureId);
        }
        return fields;
    }

    private long Count(long structureId) => sql.Scalar(Sql.CountRecords, structureId);

    private JsonArray ShowAll() => new([.. Structures().Select(Show)]);

    private JsonObject Show(Structure structure)
    {
        var fields = Fields(structure.Id);
        var shown = new JsonArray();
        foreach (var field in fields)
        {
            var item = new JsonObject
            {
                ["slug"] = field.Slug, ["name"] = field.Name, ["type"] = field.Type.ToString(), ["required"] = field.Required, ["order"] = field.Order,
            };
            if (field.Description.Length > 0)
                item["description"] = field.Description;
            if (field.Target is { } target)
                item["target"] = ById(target).Slug;
            if (field.Validators.Count > 0)
                item["validators"] = field.Validators.DeepClone();
            shown.Add(item);
        }
        return new JsonObject
        {
            ["slug"] = structure.Slug, ["name"] = structure.Name, ["description"] = structure.Description, ["version"] = structure.Version,
            ["displayField"] = DisplayField(structure, fields)?.Slug, ["records"] = Count(structure.Id), ["fields"] = shown,
        };
    }

    /// <summary>Adds the structures first and their fields second, so they can refer to each other in any order.</summary>
    private void AddStructures(JsonArray specs)
    {
        var added = new List<(JsonObject Spec, string Slug, string Path)>();
        foreach (var node in specs)
        {
            var path = $"structures[{added.Count}]";
            var spec = Json.Object(node, path, "slug", "name", "description", "displayField", "fields");
            var structure = CheckNewSlug(Json.Text(spec["slug"]), path);
            ChangeSchema(Sql.InsertStructure,
                structure, Json.TextOr(spec, "name", Slugs.ToName(structure), path), Json.TextOr(spec, "description", "", path, canBeBlank: true), Values.Now());
            added.Add((spec, structure, path));
        }

        foreach (var (spec, structure, path) in added)
        {
            var fields = Json.List(spec, "fields", $"{path}.fields");
            if (fields.Count == 0)
                throw new Rejected($"{path}.fields", $"structure '{structure}' needs at least one field");
            var id = Find(structure).Id;
            AddFields(id, fields, $"{path}.fields");
            SetDisplayField(id, spec["displayField"]);
        }
    }

    private string CheckNewSlug(string? structure, string path)
    {
        if (!Slugs.IsValid(structure))
            throw new Rejected($"{path}.slug", $"'{structure}' isn't a valid slug: use lowercase letters, digits and single hyphens");
        if (Structures().Exists(s => s.Slug == structure))
            throw new Rejected($"{path}.slug", $"structure '{structure}' already exists", "conflict");
        return structure!;
    }

    private void AddFields(long structureId, JsonArray specs, string listPath)
    {
        foreach (var (node, i) in specs.Select((n, i) => (n, i)))
        {
            var path = $"{listPath}[{i}]";
            var spec = Json.Object(node, path, "name", "type", "slug", "description", "required", "target", "validators", "order");
            var existing = Fields(structureId);

            var name = Json.TextOr(spec, "name", "", path);
            if (name.Length == 0)
                throw new Rejected($"{path}.name", "a field needs a name");
            var field = Json.TextOr(spec, "slug", Slugs.FromName(name), path);
            if (!Slugs.IsValid(field) || Slugs.ReservedForFields.Contains(field))
                throw new Rejected($"{path}.slug", $"'{field}' can't be a field slug: it's reserved, or not lowercase letters, digits and single hyphens");
            if (existing.Any(f => f.Slug == field))
                throw new Rejected($"{path}.slug", $"field '{field}' already exists", "conflict");

            var typeName = Enum.GetNames<FieldType>().FirstOrDefault(t => t.Equals(Json.Text(spec["type"]), StringComparison.OrdinalIgnoreCase))
                ?? throw new Rejected($"{path}.type", $"unknown type '{spec["type"]}': use one of {string.Join(", ", Enum.GetNames<FieldType>())}");
            var type = Enum.Parse<FieldType>(typeName);
            if (type.IsReference() != spec["target"] is not null)
                throw new Rejected($"{path}.target", "Reference and References fields need a target structure; other types can't have one");
            long? target = type.IsReference() ? Find(Json.TextOr(spec, "target", "", path)).Id : null;

            var next = existing.Count == 0 ? 0 : existing.Max(f => f.Order) + 1;
            var (required, validators, order) = Settings(spec, type, false, [], next, path);
            ChangeSchema(Sql.InsertField,
                structureId, field, name, Json.TextOr(spec, "description", "", path, canBeBlank: true), typeName, required, target, validators.ToJsonString(), order);
        }
    }

    /// <summary>A field's required, validators and order: those given, checked, else the current ones.</summary>
    private static (bool Required, JsonArray Validators, long Order) Settings(
        JsonObject spec, FieldType type, bool required, JsonArray validators, long order, string path)
    {
        if (spec["required"] is { } r && !(r is JsonValue rv && rv.TryGetValue(out required)))
            throw new Rejected($"{path}.required", "expected true or false");
        if (spec["order"] is { } o)
        {
            try
            {
                order = (long)Values.Normalise(FieldType.Int, o);
            }
            catch (BadValue problem)
            {
                throw new Rejected($"{path}.order", problem.Message);
            }
        }
        if (spec["validators"] is { } v)
        {
            if (Arr.Validators.Problem(type, v) is { } problem)
                throw new Rejected($"{path}.validators", problem);
            validators = v.AsArray();
        }
        return (required, validators, order);
    }

    /// <summary>Null leaves it as it is; "" goes back to the default.</summary>
    private void SetDisplayField(long structureId, JsonNode? node)
    {
        if (node is null)
            return;
        var name = Json.Text(node);
        var field = Fields(structureId).FirstOrDefault(f => f.Slug == name);
        if (field is null && name != "")
            throw new Rejected("displayField", $"no field '{node}'", "unknown");
        ChangeSchema(Sql.SetDisplayField, field?.Id, structureId);
    }

    /// <summary>The field that names records: the chosen one, else the first required Text field, else the first Text field.</summary>
    private static Field? DisplayField(Structure structure, List<Field> fields) =>
        fields.FirstOrDefault(f => f.Id == structure.DisplayField)
        ?? fields.FirstOrDefault(f => f.Type == FieldType.Text && f.Required)
        ?? fields.FirstOrDefault(f => f.Type == FieldType.Text);
}
