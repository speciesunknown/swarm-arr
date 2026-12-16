using System.Text.Json.Nodes;
using Xunit;

namespace Arr.Unit;

public class FormatsTests
{
    private static void AssertSame(string json, JsonNode? actual) =>
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(json), JsonNode.Parse(actual?.ToJsonString() ?? "null")), actual?.ToJsonString());

    // --- YAML ---

    [Theory]
    [InlineData("a: 1\nb: -2.5\nc: true\nd: ~\ne:\n", """{"a":1,"b":-2.5,"c":true,"d":null,"e":null}""")]
    [InlineData("a: no\nb: 2026-01-31\nc: \"1\"\nd: !!str 12\ne: 0x1F", """{"a":"no","b":"2026-01-31","c":"1","d":"12","e":"0x1F"}""")]
    [InlineData("- title: one\n  tags: [1, \"@two\"]\n- title: |\n    first\n    second\n", """[{"title":"one","tags":[1,"@two"]},{"title":"first\nsecond\n"}]""")]
    [InlineData("{\"json\": [\"is\", \"YAML\", 1.0, {}]}", """{"json":["is","YAML",1.0,{}]}""")]
    public void Yaml_is_read(string yaml, string json) => AssertSame(json, Yaml.Read(yaml));

    [Theory]
    [InlineData("")]
    [InlineData("a: 1\na: 2")]
    [InlineData("a: &x 1\nb: *x")]
    [InlineData("a: 1\n---\nb: 2")]
    [InlineData("a: [1")]
    [InlineData("a: !thing 1")]
    [InlineData("? [a]\n: 1")]
    public void Bad_yaml_is_refused(string yaml) => Assert.Throws<Usage>(() => Yaml.Read(yaml));

    public static TheoryData<string> Awkward() => new()
    {
        "", " ", "plain words", "it's", "ends: here", "ends:", "a #comment", "a#b", "#", "- x", "-", "?", "@one", "`", "%", "!x", "&x", "*x", "|", ">", "[1]", "{a}",
        "true", "No", "null", "~", "y", "12", "1.5", "+1", ".5", "1e3", "0x1F", "007", "1:30", "2026-01-31", "2026-01-31T09:00:00.000000Z", "<<", "=", "---", "...",
        "Café ☕ 🙂", "🙂", " leading", "trailing ", "tab\there", "\ttab", "quote\"s and \\slashes\\", "'single'", "a, b", "a:b", "bell\u0007", "\u0085\u2028\uFEFF",
        "one\ntwo", "one\ntwo\n", "one\ntwo\n\n", "\none", " one\ntwo", "one\n\n  two", "one\n  \ntwo", "one \ntwo ", "one\r\ntwo", "\n", "\n\n", "one\n\ttwo", "a: b\n- c\n# d", "---\nx",
    };

    [Theory]
    [MemberData(nameof(Awkward))]
    public void Any_text_survives_being_written_and_read(string text)
    {
        JsonNode Everywhere() => new JsonObject
        {
            ["a"] = text, ["list"] = new JsonArray(text, text), ["deep"] = new JsonObject { ["maps"] = new JsonArray(new JsonObject { ["x"] = text, ["y"] = text }, new JsonArray(text)) }, ["end"] = 1,
        };
        var yaml = Yaml.Write(Everywhere());
        Assert.True(JsonNode.DeepEquals(Everywhere(), JsonNode.Parse(Yaml.Read(yaml)!.ToJsonString())!), yaml);
        var asKey = new JsonObject { [text] = 1 };
        Assert.Equal(text, Yaml.Read(Yaml.Write(asKey))!.AsObject().Single().Key);
        Assert.Equal(text, Yaml.Read(Yaml.Write(JsonValue.Create(text)))!.GetValue<string>());
    }

    [Fact]
    public void Yaml_is_short()
    {
        var record = JsonNode.Parse("""{"id":1,"label":"Moon","by":null,"values":{"prose":"one\ntwo","tags":[1,2],"none":[]},"more":[{"a":1,"b":"2"}]}""");
        Assert.Equal("id: 1\nlabel: Moon\nby: null\nvalues:\n  prose: |-\n    one\n    two\n  tags: [1, 2]\n  none: []\nmore:\n- a: 1\n  b: \"2\"\n", Yaml.Write(record));
    }

    // --- TSV ---

    [Fact]
    public void Tsv_is_read()
    {
        var rows = Tsv.Read("title\ttags\tnote\r\nOne\t1,@two\t\r\n\r\nTwo\\tb\\\\\t\tx\\ny\nThree");
        Assert.Equal(3, rows.Count);
        Assert.Equal(new Dictionary<string, string> { ["title"] = "One", ["tags"] = "1,@two" }, rows[0]);
        Assert.Equal(new Dictionary<string, string> { ["title"] = "Two\tb\\", ["note"] = "x\ny" }, rows[1]);
        Assert.Equal(new Dictionary<string, string> { ["title"] = "Three" }, rows[2]);
    }

    [Theory]
    [InlineData("")]
    [InlineData("title")]
    [InlineData("a\ta\n1\t2")]
    [InlineData("a\t\n1\t2")]
    [InlineData("a\n1\t2")]
    [InlineData("a\nC:\\x")]
    [InlineData("a\nx\\")]
    public void Bad_tsv_is_refused(string tsv) => Assert.Throws<Usage>(() => Tsv.Read(tsv));

    [Fact]
    public void Records_are_written_as_id_version_and_values()
    {
        var page = JsonNode.Parse("""
            {"structure":"s","total":5,"skip":0,"take":2,"records":[
              {"id":1,"label":"x","version":2,"values":{"title":"a\tb\\","tags":[1,2],"done":false,"due":null}},
              {"id":2,"label":"y","version":1,"values":{"title":"c","tags":null,"done":null,"due":"2026"}}]}
            """);
        Assert.Equal("id\tversion\ttitle\ttags\tdone\tdue\n1\t2\ta\\tb\\\\\t1,2\tfalse\t\n2\t1\tc\t\t\t2026\n", Tsv.Write(page));
        Assert.Equal("2 of 5 records; see --skip and --take", Tsv.Note(page));
    }

    [Fact]
    public void Anything_else_gets_a_column_for_each_property()
    {
        Assert.Equal("a\tb\tc\n1\t\t\n\t{\"x\":\"é\"}\ttrue\n", Tsv.Write(JsonNode.Parse("""[{"a":1},{"b":{"x":"é"},"c":true}]""")));
        Assert.Equal("stopped\ntrue\n", Tsv.Write(JsonNode.Parse("""{"stopped":true}""")));
    }
}
