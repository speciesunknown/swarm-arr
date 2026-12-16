using System.Text;
using Xunit;

namespace Arr.Unit;

public class StoredTests
{
    private static Field Make(long id, string slug, FieldType type) => new(id, slug, slug, "", type, false, null, [], id);

    private static readonly List<Field> Fields =
    [
        Make(1, "text", FieldType.Text), Make(2, "int", FieldType.Int), Make(3, "number", FieldType.Number), Make(4, "bool", FieldType.Bool),
        Make(5, "date", FieldType.DateTime), Make(6, "one", FieldType.Reference), Make(7, "many", FieldType.References),
    ];

    private static readonly Dictionary<string, object?> All = new()
    {
        ["text"] = "Café 🙂 \"quoted\"\n\tnext\\", ["int"] = long.MinValue, ["number"] = 12.5m, ["bool"] = false,
        ["date"] = "2026-01-31T09:00:00.000000Z", ["one"] = 7L, ["many"] = new List<long> { 3, 1, 2 },
    };

    private static byte[] Bytes(string json) => Encoding.UTF8.GetBytes(json);

    [Fact]
    public void Every_type_comes_back_as_it_went_in()
    {
        var stored = Bytes(Stored.Write(Stored.Empty, Fields, All));
        var read = Stored.Read(stored, Fields);
        Assert.Equal(Fields.Count, read.Count);
        foreach (var field in Fields)
        {
            Assert.True(Values.Same(All[field.Slug], read[field.Slug]), field.Slug);
            Assert.True(Values.Same(All[field.Slug], Stored.ReadOne(stored, field)), field.Slug);
        }
    }

    [Fact]
    public void Missing_values_are_null_and_are_not_stored()
    {
        var none = Fields.ToDictionary(f => f.Slug, _ => (object?)null);
        Assert.Equal("{}", Stored.Write(Stored.Empty, Fields, none));
        var read = Stored.Read(Stored.Empty, Fields);
        Assert.Equal(Fields.Select(f => f.Slug), read.Keys);
        Assert.All(read.Values, Assert.Null);
        Assert.Null(Stored.ReadOne(Stored.Empty, Fields[0]));
    }

    [Fact]
    public void Removed_fields_values_are_hidden_but_kept()
    {
        var stored = Bytes("""{"90":[1,{"a":"}"}],"1":"old","91":"café","92":1.50}""");
        var fields = Fields.Take(1).ToList();

        Assert.Equal(new Dictionary<string, object?> { ["text"] = "old" }, Stored.Read(stored, fields));
        Assert.Equal("old", Stored.ReadOne(stored, fields[0]));
        Assert.Equal("""{"90":[1,{"a":"}"}],"91":"café","92":1.50,"1":"new"}""",
            Stored.Write(stored, fields, new Dictionary<string, object?> { ["text"] = "new" }));
    }

    [Fact]
    public void Changes_lists_only_what_changed()
    {
        var after = new Dictionary<string, object?>(All) { ["int"] = 5L, ["bool"] = null, ["many"] = new List<long> { 3, 1, 2 } };
        Assert.Equal("""[{"field":"int","from":-9223372036854775808,"to":5},{"field":"bool","from":false,"to":null}]""",
            Stored.Changes(Fields, All, after));
    }
}
