using System.Text.Json.Nodes;
using Arr;
using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Configs;
using BenchmarkDotNet.Jobs;
using BenchmarkDotNet.Running;
using BenchmarkDotNet.Toolchains.InProcess.Emit;
using Microsoft.Data.Sqlite;

namespace RemembArr.Benchmarks;

public static class Entry
{
    /// <summary>
    /// Runs in this process. BenchmarkDotNet normally builds a new project for each run, which is slower.
    /// </summary>
    public static void Main(string[] args) =>
        BenchmarkSwitcher.FromAssembly(typeof(Entry).Assembly)
            .Run(args, DefaultConfig.Instance.AddJob(Job.Default.WithToolchain(InProcessEmitToolchain.Instance)));
}

/// <summary>Whole commands as the server runs them, without the pipe. Records have fields A, B and C.</summary>
[MemoryDiagnoser]
public class Commands
{
    private readonly string home = Directory.CreateTempSubdirectory("rememb-arr-bench-").FullName;
    private Library library = null!;
    private int n;

    [Params(1, 100, 1000)]
    public int Records;

    [GlobalSetup]
    public void Setup()
    {
        library = new Library(home);
        Run("brains", "create", "bench", "--structure", "item=A:Text:required,B:Text,C:Int");
        var items = Enumerable.Range(1, Records).Select(i => (JsonNode)new JsonObject { ["a"] = $"item {i}", ["b"] = new string('x', 100), ["c"] = 0 });
        Run("records", "create", "bench", "item", "--json", new JsonArray([.. items]).ToJsonString());
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        library.Dispose();
        Directory.Delete(home, recursive: true);
    }

    private JsonNode Run(params string[] args) => Cli.App.Plan(args, "bench").Run(library);

    [Benchmark]
    public JsonNode PatchAandC() => Run("records", "update", "bench", "item", "1", "--set", $"a=n{++n}", "--set", $"c={n}");

    [Benchmark]
    public JsonNode GetOne() => Run("records", "get", "bench", "item", "1");

    [Benchmark]
    public JsonNode ListTen() => Run("records", "list", "bench", "item", "--take", "10");

    [Benchmark]
    public JsonNode FindOne() => Run("records", "list", "bench", "item", "--where", "a[eq]=item 1");
}

/// <summary>The SQL writer on its own: the statement that patches a record.</summary>
[MemoryDiagnoser]
public class PatchStatement
{
    private readonly SqliteConnection db = new("Data Source=:memory:");
    private SqlWriter kept = null!;

    [GlobalSetup]
    public void Setup()
    {
        db.Open();
        kept = new SqlWriter(db);
        kept.ExecuteOnce(Sql.Schema);
        kept.Execute(Sql.InsertStructure, "item", "Item", "", "now");
        kept.Scalar(Sql.InsertRecord, 1L, "{}", "now", "me");
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        kept.Dispose();
        db.Dispose();
    }

    [Benchmark(Baseline = true)]
    public void PreparedEachTime()
    {
        using var writer = new SqlWriter(db);
        writer.Execute(Sql.PatchRecord, "{}", "later", "me", 1L);
    }

    [Benchmark]
    public void PreparedOnce() => kept.Execute(Sql.PatchRecord, "{}", "later", "me", 1L);
}
