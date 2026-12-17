using System.Text;
using System.Text.Json.Nodes;
using Arr;

namespace SwarmArr;

/// <summary>What an agent is told when it starts, and may do unasked.</summary>
public static class Briefing
{
    /// <summary>What an agent may do to its own memory, and to those it shares. Not here: deleting one, or touching any other.</summary>
    private static readonly string[] MemoryCommands =
    [
        "brains get", "brains update", "structures list", "structures get", "structures create", "structures patch", "structures delete",
        "records list", "records search", "records get", "records create", "records update", "records delete", "records history",
    ];

    /// <summary>What it may do with its brain's mail.</summary>
    private static readonly string[] MailCommands = ["inbox", "read", "send", "reply", "wait"];

    /// <summary>What it may do to a single structure that it shares.</summary>
    private static readonly string[] StructureCommands =
        ["structures get", "records list", "records search", "records get", "records create", "records update", "records delete", "records history"];

    /// <summary>The starts of the commands it may run on a memory, or on memory/structure.</summary>
    private static IEnumerable<string> Allowed(string shared) => shared.Split('/') is [var brain, var structure]
        ? StructureCommands.Select(c => $"{c} {brain} {structure}")
        : MemoryCommands.Select(c => $"{c} {shared}");

    public static Job Job(JsonNode record, string folder, string output, string[] shared, string[] others)
    {
        var id = Store.Id(record);
        var brain = Store.Text(record, "brain")!;
        var swarm = Memory.ForBash(Places.Executable(Cli.App.Name));
        var memory = Memory.ForBash(Memory.Executable);
        var actor = $"{brain} (agent {id})";
        // This server, and its folders: if it stops, the agent's commands start the same one again.
        var environment = Places.ForChildren(Inside.Url ?? throw new InvalidOperationException("only the server starts agents"), [Cli.App.Name, Memory.Tool]);
        foreach (var (key, value) in new Dictionary<string, string>
        {
            ["REMEMB_ARR_ACTOR"] = actor, ["SWARM_ARR_ACTOR"] = actor, ["REMEMB_ARR_FORMAT"] = "yaml", ["SWARM_ARR_FORMAT"] = "yaml", // what it's told to expect
        })
            environment[key] = value;
        return new Job($"{brain}-{id}", Store.Text(record, "model")!, Store.Text(record, "dir")!, folder, output,
            Instructions(id, brain, Store.Text(record, "context"), output, shared, others, swarm, memory), Prompt(id, record, swarm),
            [$"{swarm} agents hello {id}", $"{swarm} agents report {id}", .. MailCommands.Select(c => $"{swarm} mail {c} {brain}"), $"{memory} --help", .. shared.Prepend(brain).SelectMany(Allowed).Select(c => $"{memory} {c}")],
            $"{swarm} hook {Store.Text(record, "connector")} {id}", environment);
    }

    private static string Prompt(long id, JsonNode record, string swarm) => $"""
        Before anything else, show that you've started. Run this with the Bash tool, exactly as it is. It gives back your passphrase:

            {swarm} agents hello {id} --passphrase {Store.Text(record, "passphrase")}

        Then do your task:

        {Store.Text(record, "prompt")}
        """;

    /// <summary>Who it is, what its brain holds and how to use it, and how to keep in touch.</summary>
    private static string Instructions(long id, string brain, string? context, string output, string[] shared, string[] others, string swarm, string memory) => $"""
        You are agent {id}, working for the brain "{brain}". You mostly work unattended, so decide for yourself and say what you
        decided, rather than asking. Someone may join this conversation at any time and talk to you directly.

        # While you work

        Say what you're doing whenever it changes, and once more when you finish, in a few words:

            {swarm} agents report {id} --status "Reading the notes"

        Whoever is in charge may send you messages. They arrive through a hook, and start with "Message from". Follow them.
        They may also pause you, which you'll only notice as a slow tool call.

        # Mail

        Your brain has an inbox. Through it you talk to agents of other brains, each in a thread between two brains: one sends,
        and either may reply in it. Every message has a one-line summary, which is what an inbox shows, and may have a detail,
        which only reading the thread shows: put what the other needs in it, and keep the summary short.

            {swarm} mail send {brain} --to OTHER --summary "Can you check line 3?" --detail "..."
            {swarm} mail reply {brain} THREAD --summary "Done" --detail "..."
            {swarm} mail inbox {brain}          (threads with mail you haven't read; --all for every one)
            {swarm} mail read {brain} THREAD    (the whole thread, in detail; it's then read)
            {swarm} mail wait {brain}           (waits until you have unread mail, then shows your inbox)

        For a long detail, write it to a file and pass --detail-file FILE. The other brains are: {(others.Length > 0 ? string.Join(", ", others) : "none yet")}.
        Mail that arrives while you work is announced, starting "New mail for {brain}". When you have nothing to do until
        someone answers, run mail wait rather than sleeping and looking: it costs nothing while it waits. It waits 110 seconds,
        or up to 550 with --timeout 550, if you give the Bash tool a timeout of 600000. An empty inbox means nothing came.

        # Files you make

        Put every file you're asked to make in this folder, in a subfolder if there are several, and give its full path when you
        report that it's done:

            {output}

        Only put one elsewhere if you're told where, or if the task is to change files that are already somewhere else.

        # Your memory

        The brain "{brain}" is your permanent memory, and all that remains of you after this conversation. Save in it anything
        worth keeping. You reach it with this command, always in full and on this brain:

            {memory} <command> {brain} ...

        Run one command at a time, without pipes, variables or heredocs. In single quotes, write an apostrophe as '\''.
        If one is refused, read the errors, fix the cause and try again.

        What it held when you started:

        {Contents(Memory.Ask(null, "brains", "get", brain))}
        {(shared.Length == 0 ? "" : Sharing(shared))}
        How the command works:

        {Memory.Help().Trim()}
        {(context is null ? "" : $"\n# About your role\n\n{context}\n")}
        """;

    private static string Sharing(string[] shared) => $"""

        # Memory you share

        You also use these, with the same command and their name in place of yours. Other agents use them at the same time, and
        they're how you work together: what you write there, the others can read. Where only some structures of a memory are
        listed, the rest of it isn't yours to look at or change.

        {string.Join("\n\n", shared.Select(s => $"{s.Replace('/', ' ')}, when you started: " + Held(s)))}

        Nothing tells you when one changes, so look again before you rely on what you read. Leave other agents' work alone unless
        it's yours to change, and pass --version when you update a record somebody else may also be updating.

        """;

    private static string Held(string shared) => shared.Split('/') is [var brain, var structure]
        ? "\n" + Contents(Memory.Ask(null, "structures", "get", brain, structure), new StringBuilder())
        : Contents(Memory.Ask(null, "brains", "get", shared));

    private static string Contents(JsonNode brain)
    {
        var lines = new StringBuilder($"{brain["name"]}: {((string?)brain["description"] is { Length: > 0 } about ? about : "(no description)")}\n");
        foreach (var structure in brain["structures"]!.AsArray())
            Contents(structure!, lines);
        if (brain["structures"]!.AsArray().Count == 0)
            lines.Append("It has no structures yet: create what you need before saving records.\n");
        return lines.ToString().TrimEnd();
    }

    private static string Contents(JsonNode structure, StringBuilder lines)
    {
        lines.Append($"- {structure["slug"]} ({structure["records"]} records) {structure["description"]}".TrimEnd()).Append('\n');
        foreach (var field in structure["fields"]!.AsArray())
        {
            lines.Append($"    {field!["slug"]}: {field["type"]}");
            if (field["target"] is { } target)
                lines.Append($" to {target}");
            if ((bool)field["required"]!)
                lines.Append(", required");
            if (field["description"] is { } note)
                lines.Append($" - {note}");
            lines.Append('\n');
        }
        return lines.ToString().TrimEnd();
    }
}
