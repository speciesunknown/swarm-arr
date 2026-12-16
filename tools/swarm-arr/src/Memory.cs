using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Arr;

namespace SwarmArr;

/// <summary>
/// The brains' memories, through the rememb-arr command. Not directly: only rememb-arr's server may open those files.
/// </summary>
public static partial class Memory
{
    /// <summary>$SWARM_ARR_REMEMB_ARR, or the copy next to this one: published beside published, built beside built.</summary>
    public static string Executable { get; } = Find();

    private static string Find()
    {
        if (Environment.GetEnvironmentVariable("SWARM_ARR_REMEMB_ARR") is { Length: > 0 } set)
            return Path.GetFullPath(set);
        var here = new DirectoryInfo(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory));
        for (var folder = here; folder is not null; folder = folder.Parent)
        {
            if (folder.Name == "swarm-arr" && folder.Parent is { } tools)
            {
                var same = Path.GetRelativePath(folder.FullName, here.FullName);
                var found = Path.Combine(tools.FullName, "rememb-arr", same, OperatingSystem.IsWindows() ? "rememb-arr.exe" : "rememb-arr");
                if (File.Exists(found))
                    return found;
            }
        }
        throw new IOException("can't find rememb-arr: publish it, or set $SWARM_ARR_REMEMB_ARR to its path");
    }

    /// <summary>Makes an empty memory for a brain unless there is one. True if it's new.</summary>
    public static bool Ensure(string brain, string? description, string? actor)
    {
        try
        {
            Ask(actor, "brains", "get", brain);
            return false;
        }
        catch (Rejected rejected) when ((string?)rejected.Errors[0]["rule"] == "not-found")
        {
            Ask(actor, ["brains", "create", brain, .. description is null ? Array.Empty<string>() : [$"--description={description}"]]);
            return true;
        }
    }

    public static JsonNode Ask(string? actor, params string[] args)
    {
        var (exit, output, errors) = Run(actor, args);
        if (exit == 0)
            return JsonNode.Parse(output)!;
        try
        {
            throw new Rejected([.. JsonNode.Parse(errors)!["errors"]!.AsArray().Select(e => e!.DeepClone().AsObject())]);
        }
        catch (JsonException)
        {
            throw new IOException($"rememb-arr failed: {errors}");
        }
    }

    public static string Help() => Run(null, "--help").Output;

    private static (int Exit, string Output, string Errors) Run(string? actor, params string[] args)
    {
        var start = new ProcessStartInfo(Executable, args);
        start.Environment["REMEMB_ARR_FORMAT"] = "json";
        if (actor is not null)
            start.Environment["REMEMB_ARR_ACTOR"] = actor;
        return Programs.Run(start);
    }

    [GeneratedRegex(@"\A[A-Za-z0-9_/.:-]+\z")]
    private static partial Regex Bare();

    /// <summary>A program's path as it's written in Bash, on Windows too.</summary>
    public static string ForBash(string path)
    {
        path = path.Replace('\\', '/');
        return Bare().IsMatch(path) ? path : "'" + path.Replace("'", "'\\''") + "'";
    }
}
