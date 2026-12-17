using System.Diagnostics;
using System.Text;
using Arr;

namespace SwarmArr;

/// <summary>What a connector needs to start an agent.</summary>
/// <param name="Name">What to call its session, for people to see.</param>
/// <param name="Folder">The agent's own folder, for any files the connector needs.</param>
/// <param name="Output">Where it puts the files it makes. It must be allowed to write there unasked.</param>
/// <param name="Instructions">What it must know throughout.</param>
/// <param name="Prompt">Its first prompt.</param>
/// <param name="Commands">The starts of the shell commands it must be allowed to run unasked, whatever follows them.</param>
/// <param name="Hook">
/// A shell command to run, followed by a <see cref="Moment"/>, at each of those moments. Before a tool call, it waits while
/// the agent is paused. It prints what <see cref="IConnector.Tell"/> makes of any message.
/// </param>
public sealed record Job(string Name, string Model, string Dir, string Folder, string Output, string Instructions, string Prompt, IReadOnlyList<string> Commands, string Hook,
    IReadOnlyDictionary<string, string> Environment);

public enum Moment { Prompt, Tool, TurnEnd }

public enum Activity { Working, Waiting, Idle, Ended }

/// <param name="WaitingFor">What it needs a person for, if it's waiting.</param>
public sealed record Look(Activity Activity, string? WaitingFor = null);

/// <summary>
/// A kind of program that can be an agent, such as Claude Code. It must be able to run a session in the background that
/// people can join and leave. Everything that depends on which program it is belongs in its connector; nothing else in
/// swarm-arr may know.
/// </summary>
public interface IConnector
{
    /// <summary>Starts a session in the background, and returns its ID.</summary>
    string Start(Job job);

    /// <summary>What every session is doing, by ID. One that's missing has ended.</summary>
    IReadOnlyDictionary<string, Look> Look();

    /// <summary>Ends a session at once, with everything it started.</summary>
    void Stop(string session);

    /// <summary>How to open a session in this terminal.</summary>
    ProcessStartInfo Attach(string session);

    /// <summary>What the hook prints for the agent to be told something.</summary>
    string Tell(Moment moment, string message);
}

/// <summary>Makes connectors by name. To add one, write it and list it here.</summary>
public static class Connectors
{
    public const string Default = "claude";

    private static readonly Dictionary<string, Func<IConnector>> Known = new()
    {
        ["claude"] = () => new ClaudeConnector(),
    };

    public static IConnector Make(string name) => Known.TryGetValue(name, out var make) ? make()
        : throw new Rejected("values.connector", $"unknown connector '{name}': use one of {string.Join(", ", Known.Keys)}", "unknown");
}

public static class Programs
{
    /// <summary>Runs a program to its end, with no window and nothing on its standard input.</summary>
    public static (int Exit, string Output, string Errors) Run(ProcessStartInfo start)
    {
        start.RedirectStandardInput = start.RedirectStandardOutput = start.RedirectStandardError = start.CreateNoWindow = true;
        start.StandardOutputEncoding = start.StandardErrorEncoding = Encoding.UTF8;
        using var process = Process.Start(start) ?? throw new IOException($"can't start {start.FileName}");
        process.StandardInput.Close();
        var errors = process.StandardError.ReadToEndAsync();
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, output, errors.Result);
    }
}
