using System.Text.Json.Nodes;
using Xunit;

namespace Arr.Unit;

/// <summary>A brain stays open and remembers its structures, so nothing it remembers may outlive a change or a failed one.</summary>
public sealed class BrainTests : IDisposable
{
    private readonly string home = Directory.CreateTempSubdirectory("rememb-arr-unit-").FullName;
    private readonly Library library;

    public BrainTests()
    {
        library = new Library(home);
        library.Create("b", Parse("""
            {"structures": [
              {"slug": "task", "fields": [{"name": "Title", "type": "Text", "required": true}, {"name": "Points", "type": "Int"}]},
              {"slug": "note", "fields": [{"name": "Body", "type": "Text"}, {"name": "About", "type": "Reference", "target": "task"}]}]}
            """));
    }

    public void Dispose()
    {
        library.Dispose();
        Directory.Delete(home, recursive: true);
    }

    private static JsonObject Parse(string json) => JsonNode.Parse(json)!.AsObject();

    private JsonNode Use(Func<Brain, JsonNode> work) => library.Use("b", work);

    private JsonNode Patch(string json) => Use(b => b.PatchStructure("task", Parse(json)));

    private JsonNode Create(string structure, string json) =>
        Use(b => b.CreateRecords(structure, [(Parse(json), new Dictionary<string, string>())], "me"))[0]!;

    private JsonNode Update(long id, string json) => Use(b => b.UpdateRecord("task", id, Parse(json), new Dictionary<string, string>(), null, "you"));

    private string Fields() => string.Join(",", Use(b => b.GetStructure("task"))["fields"]!.AsArray().Select(f => (string?)f!["slug"]));

    [Fact]
    public void A_changed_structure_is_used_at_once()
    {
        Create("task", """{"title": "One", "points": 1}""");
        Patch("""{"slug": "job", "addFields": [{"name": "Done", "type": "Bool"}], "removeFields": ["points"], "displayField": "done"}""");

        Assert.Equal("""{"title":"Two","done":true}""", Create("job", """{"title": "Two", "done": true}""")["values"]!.ToJsonString());
        Assert.Equal("true", (string?)Use(b => b.GetRecord("job", 2))["label"]);
        Assert.Throws<Rejected>(() => Use(b => b.GetStructure("task")));
        Assert.Equal("job", (string?)Use(b => b.GetStructure("note"))["fields"]![1]!["target"]);
    }

    [Fact]
    public void A_failed_change_leaves_nothing_behind()
    {
        Assert.Equal("title,points", Fields());
        Assert.Throws<Rejected>(() => Patch("""{"removeFields": ["points"], "addFields": [{"name": "Done", "type": "Bool"}, {"name": "Title", "type": "Text"}]}"""));
        Assert.Equal("title,points", Fields());
        Assert.Throws<Rejected>(() => Create("task", """{"title": "One", "done": true}"""));
        Assert.Equal("1", Create("task", """{"title": "One", "points": 1}""")["values"]!["points"]!.ToJsonString());

        Assert.Throws<Rejected>(() => Use(b => b.CreateStructure(Parse("""{"slug": "new", "fields": [{"name": "X", "type": "Nope"}]}"""))));
        Assert.Equal(2, Use(b => b.ListStructures()).AsArray().Count);
    }

    [Fact]
    public void A_deleted_structure_is_gone_and_its_name_starts_afresh()
    {
        Use(b => b.DeleteStructure("note", true));
        Assert.Throws<Rejected>(() => Create("note", """{"body": "x"}"""));
        Use(b => b.CreateStructure(Parse("""{"slug": "note", "fields": [{"name": "Other", "type": "Int"}]}""")));
        Assert.Equal("""{"other":3}""", Create("note", """{"other": 3}""")["values"]!.ToJsonString());
    }

    [Fact]
    public void What_a_save_returns_is_what_was_saved()
    {
        foreach (var saved in new[]
                 {
                     Create("task", """{"title": "Café", "points": 2}"""),
                     Update(1, """{"title": "Two", "points": null}"""),
                     Update(1, """{"title": "Two"}"""), // changes nothing
                 })
            Assert.Equal(1, (long)saved["id"]!);

        var last = Update(1, """{"title": " Three ", "points": 5.0}""");
        Assert.Equal(Use(b => b.GetRecord("task", 1)).ToJsonString(), last.ToJsonString());
        Assert.Equal((3, "me", "you"), ((int)(long)last["version"]!, (string)last["createdBy"]!, (string)last["updatedBy"]!));

        var note = Create("note", """{"body": "b", "about": "@ three "}""");
        Assert.Equal(Use(b => b.GetRecord("note", 2)).ToJsonString(), note.ToJsonString());
        Assert.Equal("""{"about":{"1":" Three "}}""", note["labels"]!.ToJsonString());
    }

    [Theory]
    [InlineData(0, 2, "1,3")]
    [InlineData(1, 2, "3,4")]
    [InlineData(3, 50, "5")]
    [InlineData(9, 2, "")]
    [InlineData(0, 0, "")]
    public void A_plain_list_gives_the_same_page_as_a_search_that_matches_everything(int skip, int take, string ids)
    {
        for (var i = 1; i <= 5; i++)
            Create("task", $$"""{"title": "t{{i}}"}""");
        Use(b => b.DeleteRecord("task", 2, null, "me"));
        Create("note", """{"body": "another structure"}""");

        var plain = Use(b => b.Search("task", null, [], null, skip, take));
        var searched = Use(b => b.Search("task", "*", [], null, skip, take));
        Assert.Equal(searched.ToJsonString(), plain.ToJsonString());
        Assert.Equal(4, (long)plain["total"]!);
        Assert.Equal(ids, string.Join(",", plain["records"]!.AsArray().Select(r => (long)r!["id"]!)));
    }

    [Fact]
    public void Saves_go_to_a_log_that_is_folded_in_when_the_brain_closes()
    {
        var log = Path.Combine(home, "b.db-wal");
        Create("task", """{"title": "One"}""");
        Assert.True(File.Exists(log));
        library.Dispose();
        Assert.False(File.Exists(log));
        Assert.Equal("One", (string?)Use(b => b.GetRecord("task", 1))["label"]);
    }

    [Fact]
    public void Deleting_a_brain_takes_everything_saved_with_it()
    {
        Create("task", """{"title": "One"}""");
        var moved = (string)library.Delete("b")["movedTo"]!;
        Assert.Empty(Directory.GetFiles(home));

        File.Move(moved, Path.Combine(home, "b.db")); // restoring it, as the README says
        Assert.Equal("One", (string?)Use(b => b.GetRecord("task", 1))["label"]);
    }

    [Fact]
    public void A_deleted_brain_is_not_found()
    {
        library.Delete("b");
        Assert.Throws<Rejected>(() => Use(b => b.Describe()));
        library.Create("b", []);
        Assert.Empty(Use(b => b.ListStructures()).AsArray());
    }
}
