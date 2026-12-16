using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace SwarmArr;

/// <summary>
/// Claude Code's background sessions. They're ordinary ones, listed by claude agents too. Each keeps the settings, hooks and
/// CLAUDE.md files of the folder it starts in, which the user must have trusted, and asks for permission as those say.
/// </summary>
public sealed partial class ClaudeConnector : IConnector
{
    /// <summary>The hook's limit in seconds. Claude Code's own is 10 minutes, after which a paused agent would carry on.</summary>
    private const int LongestPause = 7 * 24 * 60 * 60;

    /// <summary>Windows allows 32,767 characters for a whole command line.</summary>
    private const int LongestPrompt = 20_000;

    [GeneratedRegex(@"^backgrounded\W+([0-9a-f]+)\b", RegexOptions.Multiline)]
    private static partial Regex Started();

    public string Start(Job job)
    {
        if (job.Prompt.Length > LongestPrompt)
            throw new IOException($"the prompt is over {LongestPrompt} characters: put it in a file, and ask the agent to read that");
        var instructions = Path.Combine(job.Folder, "instructions.md");
        File.WriteAllText(instructions, job.Instructions);
        var settings = Path.Combine(job.Folder, "settings.json");
        JsonArray Hook(Moment moment) =>
            new(new JsonObject { ["hooks"] = new JsonArray(new JsonObject { ["type"] = "command", ["command"] = $"{job.Hook} {moment}", ["timeout"] = LongestPause }) });
        File.WriteAllText(settings, new JsonObject
        {
            // Here, not in the environment of the command below: a background session may get the one an earlier session was started with.
            ["env"] = new JsonObject(job.Environment.Select(e => KeyValuePair.Create(e.Key, (JsonNode?)e.Value))),
            ["hooks"] = new JsonObject { ["UserPromptSubmit"] = Hook(Moment.Prompt), ["PreToolUse"] = Hook(Moment.Tool), ["Stop"] = Hook(Moment.TurnEnd) },
        }.ToJsonString());

        var path = job.Output.Replace('\\', '/');
        var output = path.Length > 1 && path[1] == ':' ? $"//{char.ToLowerInvariant(path[0])}{path[2..]}" : "/" + path; // how a rule writes a full path. Not --add-dir, which the user would have to trust first
        var start = Command(["--bg", "--name", job.Name, "--model", job.Model, "--append-system-prompt-file", instructions, "--settings", settings,
            "--allowedTools", $"Read({output}/**)", $"Edit({output}/**)", .. job.Commands.SelectMany(c => new[] { $"Bash({c})", $"Bash({c} *)" }), "--", job.Prompt]);
        start.WorkingDirectory = job.Dir;
        var said = Run(start);
        return Started().Match(said) is { Success: true } match ? match.Groups[1].Value : throw new IOException($"claude didn't say which session it started: {said.Trim()}");
    }

    public IReadOnlyDictionary<string, Look> Look()
    {
        var output = Run(Command("agents", "--json", "--all"));
        try
        {
            return JsonNode.Parse(output)!.AsArray().Where(s => s!["id"] is not null).ToDictionary(s => (string)s!["id"]!, s => s!["pid"] is null
                ? new Look(Activity.Ended)
                : (string?)s["status"] switch
                {
                    "idle" => new Look(Activity.Idle),
                    "waiting" => new Look(Activity.Waiting, (string?)s["waitingFor"]),
                    _ => new Look(Activity.Working),
                });
        }
        catch (Exception problem) when (problem is JsonException or InvalidOperationException)
        {
            throw new IOException($"can't read claude's list of sessions: {problem.Message}");
        }
    }

    public void Stop(string session) => Run(Command("stop", session));

    public ProcessStartInfo Attach(string session) => Command("attach", session);

    public string Tell(Moment moment, string message) => (moment == Moment.TurnEnd
        ? new JsonObject { ["decision"] = "block", ["reason"] = message } // it carries on, with this as the reason
        : new JsonObject
        {
            ["hookSpecificOutput"] = new JsonObject { ["hookEventName"] = moment == Moment.Prompt ? "UserPromptSubmit" : "PreToolUse", ["additionalContext"] = message },
        }).ToJsonString();

    private static string Run(ProcessStartInfo start)
    {
        var (exit, output, errors) = Programs.Run(start);
        return exit == 0 ? output : throw new IOException($"claude refused: {(errors.Trim() is { Length: > 0 } text ? text : output.Trim())}");
    }

    /// <summary>$SWARM_ARR_CLAUDE (a path, or a command as a JSON list), or claude on the PATH.</summary>
    private static ProcessStartInfo Command(params string[] args)
    {
        string[] command;
        if (Environment.GetEnvironmentVariable("SWARM_ARR_CLAUDE") is { Length: > 0 } set)
            command = set.StartsWith('[') ? JsonSerializer.Deserialize<string[]>(set)! : [set];
        else
        {
            // Not claude.cmd: a batch file can't be given a prompt of several lines.
            var name = OperatingSystem.IsWindows() ? "claude.exe" : "claude";
            command = [(Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
                .Select(folder => Path.Combine(folder, name)).FirstOrDefault(File.Exists)
                ?? throw new IOException($"can't find {name} on the PATH: install Claude Code, or set $SWARM_ARR_CLAUDE to its path")];
        }
        return new ProcessStartInfo(command[0], [.. command[1..], .. args]);
    }
}
