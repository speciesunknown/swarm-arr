using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace Arr;

/// <summary>
/// A folder of brains. A brain stays open after it's first used, so its prepared
/// statements last. Different brains can be used at once, but each one by one thread at a time: its queue sees to that.
/// </summary>
public sealed partial class Library(string home) : IDisposable
{
    /// <summary>Names Windows won't allow for a file, whatever its extension.</summary>
    [GeneratedRegex(@"\A(con|prn|aux|nul|com\d|lpt\d)\z")]
    private static partial Regex DeviceName();

    private static bool IsBrainName(string slug) => Arr.Slugs.IsValid(slug) && !DeviceName().IsMatch(slug);

    /// <summary>The brain's file, whether or not it exists.</summary>
    public string PathOf(string slug) =>
        IsBrainName(slug)
            ? Path.Combine(home, slug + ".db")
            : throw new Rejected("brain", $"'{slug}' isn't a valid brain slug: use lowercase letters, digits and single hyphens");

    public bool Has(string slug) => File.Exists(PathOf(slug));

    private readonly ConcurrentDictionary<string, Brain> open = new();

    /// <summary>Does something with a brain, opening it if it isn't open yet.</summary>
    public T Use<T>(string slug, Func<Brain, T> work)
    {
        var path = PathOf(slug);
        if (!File.Exists(path))
        {
            Close(slug); // it was deleted by hand
            throw new Rejected("brain", $"brain '{slug}' not found", "not-found");
        }
        if (!open.TryGetValue(slug, out var brain))
            open[slug] = brain = new Brain(slug, path);
        try
        {
            return work(brain);
        }
        catch (SqliteException)
        {
            Close(slug); // start afresh next time, in case the connection is what's wrong
            throw;
        }
    }

    private void Close(string slug)
    {
        if (open.TryRemove(slug, out var brain))
            brain.Dispose();
    }

    /// <summary>Closes every brain. Only when none is in use.</summary>
    public void Dispose()
    {
        foreach (var slug in open.Keys)
            Close(slug);
    }

    /// <summary>The brains' names. Files that can't be brains are left out.</summary>
    public List<string> Slugs() =>
        [.. Directory.GetFiles(home, "*.db").Select(p => Path.GetFileNameWithoutExtension(p)!)
            .Where(IsBrainName).Order(StringComparer.Ordinal)];

    /// <summary>A brain with its record counts by structure, or with its error if it can't be read. Null if it's gone.</summary>
    public JsonObject? Summary(string slug)
    {
        if (!File.Exists(PathOf(slug)))
            return null;
        try
        {
            var shown = Use(slug, b => b.Describe());
            var counts = new JsonObject();
            foreach (var structure in shown["structures"]!.AsArray())
                counts[structure!["slug"]!.GetValue<string>()] = structure["records"]!.DeepClone();
            return new JsonObject
            {
                ["slug"] = slug, ["name"] = shown["name"]!.DeepClone(), ["description"] = shown["description"]!.DeepClone(), ["structures"] = counts,
            };
        }
        catch (Exception problem) when (problem is Rejected or SqliteException)
        {
            return new JsonObject { ["slug"] = slug, ["error"] = problem.Message };
        }
    }

    public JsonObject Create(string slug, JsonObject spec)
    {
        var path = PathOf(slug);
        Directory.CreateDirectory(home);
        try
        {
            using var claim = new FileStream(path, FileMode.CreateNew); // only one of two simultaneous creates gets the name
        }
        catch (IOException) when (File.Exists(path))
        {
            throw new Rejected("brain", $"brain '{slug}' already exists", "conflict");
        }

        try
        {
            using var brain = new Brain(slug, path, isNew: true);
            brain.Initialise(spec);
            return brain.Describe();
        }
        catch
        {
            File.Delete(path);
            throw;
        }
    }

    /// <summary>Moves the file to deleted/, so a mistake can be undone by moving it back.</summary>
    public JsonObject Delete(string slug)
    {
        Use(slug, b => b.Describe()); // refuses one that isn't there or can't be read
        Close(slug); // Windows can't move an open file
        var folder = Directory.CreateDirectory(Path.Combine(home, "deleted")).FullName;
        var target = Path.Combine(folder, $"{slug}-{DateTime.UtcNow.ToString("yyyyMMdd'T'HHmmssffffff", CultureInfo.InvariantCulture)}.db");
        File.Move(PathOf(slug), target);
        // Closing normally folds the log into the file. If something else had the file open, the log is still needed.
        if (File.Exists(PathOf(slug) + "-wal"))
            File.Move(PathOf(slug) + "-wal", target + "-wal");
        return new JsonObject { ["deleted"] = slug, ["movedTo"] = target };
    }
}
