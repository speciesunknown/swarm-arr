using System.Reflection;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Arr.Unit;

/// <summary>The SQL writer on its own: an in-memory database, and no brain, server or command line.</summary>
public sealed class SqlWriterTests : IDisposable
{
    private readonly SqliteConnection db = new("Data Source=:memory:;Foreign Keys=True");
    private readonly SqlWriter sql;
    private readonly long structure;
    private readonly long record;

    public SqlWriterTests()
    {
        db.Open();
        using var setup = new SqlWriter(db);
        setup.ExecuteOnce(Sql.Schema);
        setup.Execute(Sql.InsertStructure, "item", "Item", "", "now");
        structure = setup.Query(Sql.ListStructures, r => r.GetInt64(0)).Single();
        record = Insert(setup, """{"1":"a","2":"b","3":"c"}""");
        sql = new SqlWriter(db);
    }

    public void Dispose()
    {
        sql.Dispose();
        db.Dispose();
    }

    private long Insert(SqlWriter writer, string values) => writer.Scalar(Sql.InsertRecord, structure, values, "now", "me");

    private void Patch(string values, string? by = "me") => sql.Execute(Sql.PatchRecord, values, "later", by, record);

    private (string Values, long Version, string? By) Saved() =>
        sql.Query(Sql.GetRecord, r => (r.GetString(1), r.GetInt64(2), r.IsDBNull(6) ? null : r.GetString(6)), structure, record).Single();

    private void AssertSaved(string values, long version, string? by)
    {
        var saved = Saved();
        Assert.Equal(values, saved.Values);
        Assert.Equal(version, saved.Version);
        Assert.Equal(by, saved.By);
    }

    [Fact]
    public void Ten_patches_of_fields_A_and_C_prepare_one_statement()
    {
        for (var i = 1; i <= 10; i++)
            Patch($$"""{"1":"a{{i}}","2":"b","3":"c{{i}}"}""");

        Assert.Equal(1, sql.Prepared);
        AssertSaved("""{"1":"a10","2":"b","3":"c10"}""", 11, "me");
    }

    [Fact]
    public void Patching_other_fields_reuses_the_same_statement()
    {
        Patch("""{"1":"new","2":"b","3":"new"}"""); // A and C
        Patch("""{"1":"new","2":"new","3":"new"}"""); // B
        Patch("""{"3":"new"}"""); // clears A and B

        Assert.Equal(1, sql.Prepared);
    }

    [Fact]
    public void Each_run_uses_its_own_values_whatever_the_last_ones_were()
    {
        Patch("{}", by: null);
        AssertSaved("{}", 2, null);
        Patch("""{"1":"longer than before"}""", by: "someone");
        AssertSaved("""{"1":"longer than before"}""", 3, "someone");
        Patch("{}", by: null);
        AssertSaved("{}", 4, null);
    }

    [Fact]
    public void Values_are_never_part_of_the_statement()
    {
        const string nasty = """{"1":"'; DROP TABLE records; -- $0 \" 🙂"}""";
        Patch(nasty);
        Assert.Equal(nasty, Saved().Values);
    }

    [Fact]
    public void A_kept_statement_works_across_transactions_and_rollbacks()
    {
        using (var kept = db.BeginTransaction())
        {
            sql.Transaction = kept;
            Patch("""{"1":"kept"}""");
            kept.Commit();
        }
        using (var undone = db.BeginTransaction())
        {
            sql.Transaction = undone;
            Patch("""{"1":"undone"}""");
            undone.Rollback();
        }
        sql.Transaction = null;

        Assert.Equal(1, sql.Prepared);
        Assert.Equal("""{"1":"kept"}""", Saved().Values);
    }

    [Fact]
    public void A_kept_statement_still_works_after_it_fails()
    {
        void Add(string slug) => sql.Execute(Sql.InsertStructure, slug, "Name", "", "now");
        Assert.Throws<SqliteException>(() => Add("item")); // already there
        Add("other");
        Assert.Equal(1, sql.Prepared);
        Assert.Equal(new List<string> { "item", "other" }, sql.Query(Sql.ListStructures, r => r.GetString(1)));
    }

    [Fact]
    public void A_statement_can_run_again_while_its_own_rows_are_being_read()
    {
        Insert(sql, "{}");
        var counts = sql.Query(Sql.ListRecords, _ => sql.Query(Sql.ListRecords, r => r.GetInt64(0), structure).Count, structure);
        Assert.Equal(new List<int> { 2, 2 }, counts);
    }

    public static TheoryData<string> Statements()
    {
        var names = new TheoryData<string>();
        foreach (var field in typeof(Sql).GetFields(BindingFlags.Public | BindingFlags.Static).Where(f => f.Name is not (nameof(Sql.Schema) or nameof(Sql.UseLog))))
            names.Add(field.Name);
        return names;
    }

    [Theory]
    [MemberData(nameof(Statements))]
    public void Every_statement_fits_the_schema(string name)
    {
        using var command = db.CreateCommand();
        command.CommandText = (string)typeof(Sql).GetField(name)!.GetRawConstantValue()!;
        command.Prepare();
    }
}
