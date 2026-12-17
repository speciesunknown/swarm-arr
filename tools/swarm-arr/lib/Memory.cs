using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Arr;

namespace SwarmArr;

/// <summary>
/// The brains' memories, which rememb-arr keeps. The server hosts both, so they're asked in the same process, through
/// rememb-arr's own queues; agents reach them with the rememb-arr command.
/// </summary>
public static partial class Memory
{
    public const string Tool = "rememb-arr";

    /// <summary>The rememb-arr command, for agents to run.</summary>
    public static string Executable => Places.Executable(Tool);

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

    public static JsonNode Ask(string? actor, params string[] args) => Inside.Ask(Tool, actor, args);

    public static Task<JsonNode> AskAsync(string? actor, params string[] args) => Inside.AskAsync(Tool, actor, args);

    public static string Help() => (Inside.Help ?? throw new InvalidOperationException("only the server knows rememb-arr's help"))(Tool);

    [GeneratedRegex(@"\A[A-Za-z0-9_/.:-]+\z")]
    private static partial Regex Bare();

    /// <summary>A program's path as it's written in Bash, on Windows too.</summary>
    public static string ForBash(string path)
    {
        path = path.Replace('\\', '/');
        return Bare().IsMatch(path) ? path : "'" + path.Replace("'", "'\\''") + "'";
    }
}
