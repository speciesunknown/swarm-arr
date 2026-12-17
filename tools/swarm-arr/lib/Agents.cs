using System.Collections.Concurrent;
using System.ComponentModel;
using System.Text.Json.Nodes;
using Arr;

namespace SwarmArr;

/// <summary>
/// The agents that were started. Each is a background session of its connector's program, which says what it's doing. So
/// agents don't depend on the server, which can stop and start while they work.
/// </summary>
public static class Agents
{
    // What's kept. What it's doing right now is asked for, not kept.
    private const string Starting = "starting";
    private const string Greeted = "greeted";
    private const string Stopped = "stopped";
    private const string Failed = "failed";

    /// <summary>An agent's own folder: its instructions and settings.</summary>
    public static string Folder(long id) => Path.Combine(Cli.App.Home, "agents", id.ToString());

    /// <summary>Touched whenever its hook runs.</summary>
    public static string ActiveFile(long id) => Path.Combine(Folder(id), "active");

    // --- for people, and agents in charge of others ---

    public static JsonNode Start(Brain store, Arguments a)
    {
        var name = a.One("--brain")!;
        var brain = Brains.Get(store, name);
        var dir = Store.Text(brain, "dir")!;
        if (!Directory.Exists(dir))
            throw new Rejected("values.dir", $"there's no folder {dir}", "not-found");
        var agent = store.CreateRecords("agent", [(new JsonObject
        {
            ["brain"] = name, ["connector"] = Store.Text(brain, "connector"), ["model"] = a.One("--model") ?? Store.Text(brain, "model"), ["dir"] = dir, ["context"] = Store.Text(brain, "context"),
            ["prompt"] = Store.Needed(a, "--prompt"), ["passphrase"] = Guid.NewGuid().ToString(), ["state"] = Starting,
        }, Store.NoText)], a.Actor)[0]!;
        var id = Store.Id(agent);
        try
        {
            var session = Connectors.Make(Store.Text(agent, "connector")!).Start(Briefing.Job(agent, Directory.CreateDirectory(Folder(id)).FullName, Directory.CreateDirectory(Brains.Output(brain)).FullName, Brains.Shared(brain),
                [.. Store.Find(store, "brain", "name").Select(b => Store.Text(b, "name")!).Where(b => b != name)]));
            return Show(Save(store, id, a.Actor, ("session", session)), new Looks());
        }
        catch (Exception problem) when (problem is Win32Exception or IOException or UnauthorizedAccessException or Rejected)
        {
            Save(store, id, a.Actor, ("state", Failed), ("problem", problem.Message));
            throw new Rejected("agent", $"can't start it: {problem.Message}", "start");
        }
    }

    public static JsonNode List(Brain store, Arguments a)
    {
        var looks = new Looks();
        var filters = a.One("--brain") is { } brain ? new[] { new Filter("brain", "eq", brain) } : [];
        return new JsonArray([.. Store.Find(store, "agent", "-id", filters).Where(r => a.Has("--all") || IsRunning(r, looks)).Select(r => (JsonNode)new JsonObject
        {
            ["agent"] = Store.Id(r), ["brain"] = Store.Text(r, "brain"), ["model"] = Store.Text(r, "model"), ["state"] = State(r, looks), ["status"] = Store.Text(r, "status"),
            ["started"] = (string?)r["created"], ["lastActive"] = LastActive(r),
        })]);
    }

    public static JsonNode GetOne(Brain store, Arguments a) => Show(Get(store, a.Id(0)), new Looks());

    /// <summary>The session to open. The client opens it, because it has the terminal.</summary>
    public static JsonNode Attach(Brain store, Arguments a)
    {
        var looks = new Looks();
        JsonNode agent;
        if (a.Whole("--agent") is { } id)
        {
            agent = Get(store, id);
            if (a.One("--brain") is { } brain && brain != Store.Text(agent, "brain"))
                throw new Rejected("agent", $"agent {id} isn't one of {brain}'s", "not-found");
        }
        else
        {
            var name = a.One("--brain") ?? throw new Usage("this needs --brain, or --agent");
            Brains.Get(store, name);
            var running = Store.Find(store, "agent", "id", new Filter("brain", "eq", name)).Where(r => IsRunning(r, looks)).ToList();
            agent = running.Count switch
            {
                1 => running[0],
                0 => throw new Rejected("brain", $"{name} has no running agent: use agents start", "not-found"),
                _ => throw new Rejected("brain", $"{name} has several running agents: choose one with --agent, from {string.Join(", ", running.Select(Store.Id))}", "ambiguous"),
            };
        }
        if (!IsRunning(agent, looks))
            throw new Rejected("agent", $"agent {Store.Id(agent)} isn't running", "ended");
        return new JsonObject { ["agent"] = Store.Id(agent), ["connector"] = Store.Text(agent, "connector"), ["session"] = Store.Text(agent, "session") };
    }

    /// <summary>How its state, status and signals changed. Leaves out its passphrase.</summary>
    public static JsonNode History(Brain store, long id)
    {
        var result = new JsonArray();
        foreach (var entry in store.History("agent", id))
        {
            var shown = new JsonObject { ["at"] = (string?)entry!["at"], ["by"] = (string?)entry["by"] };
            foreach (var change in entry["changes"]!.AsArray())
            {
                if ((string?)change!["field"] is "state" or "status" or "paused" or "held" or "inbox" or "problem")
                    shown[(string)change["field"]!] = change["to"]?.DeepClone();
            }
            if (shown.Count > 2)
                result.Add(shown);
        }
        return result;
    }

    public static JsonNode Signal(Brain store, Arguments a)
    {
        var signal = a[0];
        if (signal is not ("pause" or "resume" or "stop" or "note"))
            throw new Usage($"unknown signal '{signal}': use pause, resume, stop or note");
        var message = signal == "note" ? Store.Needed(a, "--message") : a.One("--message");
        if (signal == "stop" && message is not null)
            throw new Usage("stop takes no --message: the agent ends before it could read it");
        var filters = new List<Filter>();
        if (a.Whole("--agent") is { } only)
            filters.Add(new Filter("id", "eq", only.ToString()));
        if (a.One("--brain") is { } brain)
            filters.Add(new Filter("brain", "eq", brain));
        var looks = new Looks();
        var agents = Store.Find(store, "agent", "id", [.. filters]).Where(r => IsRunning(r, looks)).ToList();
        if (agents.Count == 0 && filters.Count > 0)
            throw new Rejected("agent", "no running agent matches", "not-found");
        if (signal == "stop")
            return Stop(store, agents, a.Actor);

        foreach (var agent in agents)
        {
            var changes = new List<(string, JsonNode?)>();
            if (signal is "pause" or "resume")
                changes.Add(("paused", signal == "pause"));
            if (!string.IsNullOrWhiteSpace(message))
                changes.Add(("inbox", string.Join('\n', new[] { Store.Text(agent, "inbox"), $"Message from {a.Actor ?? "the person in charge"}: {message}" }.Where(t => t is not null))));
            Save(store, Store.Id(agent), a.Actor, [.. changes]);
        }
        return Signalled(signal, agents);
    }

    private static JsonNode Stop(Brain store, List<JsonNode> agents, string? actor)
    {
        var problems = new ConcurrentDictionary<long, string>();
        Parallel.ForEach(agents, agent =>
        {
            try
            {
                Connectors.Make(Store.Text(agent, "connector")!).Stop(Store.Text(agent, "session")!);
            }
            catch (Exception problem) when (problem is IOException or Win32Exception)
            {
                problems[Store.Id(agent)] = problem.Message;
            }
        });
        foreach (var agent in agents.Where(r => !problems.ContainsKey(Store.Id(r))))
            Save(store, Store.Id(agent), actor, ("state", Stopped), ("paused", null), ("held", null));
        return problems.IsEmpty ? Signalled("stop", agents)
            : throw new Rejected([.. problems.OrderBy(p => p.Key).Select(p => Rejected.Error("agent", $"agent {p.Key} may still be running: {p.Value}", rule: "stop"))]);
    }

    private static JsonObject Signalled(string signal, List<JsonNode> agents) =>
        new() { ["signal"] = signal, ["agents"] = new JsonArray([.. agents.Select(r => (JsonNode)Store.Id(r))]) };

    // --- for the agent ---

    public static JsonNode Hello(Brain store, Arguments a)
    {
        var agent = Get(store, a.Id(0));
        if (!string.Equals(Store.Needed(a, "--passphrase").Trim(), Store.Text(agent, "passphrase"), StringComparison.OrdinalIgnoreCase))
            throw new Rejected("passphrase", "that isn't this agent's passphrase", "passphrase");
        CheckNotEnded(agent);
        Save(store, a.Id(0), a.Actor, ("state", Greeted));
        return new JsonObject { ["agent"] = a.Id(0), ["state"] = "working" };
    }

    public static JsonNode Report(Brain store, Arguments a)
    {
        var agent = Get(store, a.Id(0));
        CheckNotEnded(agent);
        if (Store.Text(agent, "state") == Starting)
            throw new Rejected("agent", "say hello first, with the passphrase", "state");
        var status = Store.Needed(a, "--status").Trim();
        Save(store, a.Id(0), a.Actor, ("status", status));
        return new JsonObject { ["agent"] = a.Id(0), ["status"] = status };
    }

    private static void CheckNotEnded(JsonNode agent)
    {
        if (Store.Text(agent, "state") is Stopped or Failed)
            throw new Rejected("agent", "this agent has ended", "ended");
    }

    // --- for its hook ---

    /// <summary>Must it wait, and is there something to tell it? Only a tool call can be held.</summary>
    public static JsonNode Check(Brain store, Arguments a)
    {
        var agent = Get(store, a.Id(0));
        if (Store.Is(agent, "paused"))
        {
            var wait = a.One("--moment") == nameof(Moment.Tool);
            if (wait && !Store.Is(agent, "held"))
                Save(store, a.Id(0), null, ("held", true));
            return new JsonObject { ["wait"] = wait };
        }
        var (held, inbox) = (Store.Is(agent, "held"), Store.Text(agent, "inbox"));
        var told = (long?)agent["values"]!["told"];
        var (mail, last) = Mail.News(store, Store.Text(agent, "brain")!, told);
        if (held || inbox is not null || last != told)
            Save(store, a.Id(0), null, ("held", false), ("inbox", null), ("told", last));
        var tell = string.Join("\n\n", new[] { inbox, mail }.Where(t => t is not null));
        return new JsonObject { ["wait"] = false, ["tell"] = tell.Length > 0 ? tell : null };
    }

    // ---

    /// <summary>What the sessions are doing, asked once for each connector, and only if it matters.</summary>
    private sealed class Looks
    {
        private readonly Dictionary<string, IReadOnlyDictionary<string, Look>> known = [];

        public Look Of(JsonNode r)
        {
            if (Store.Text(r, "state") is Stopped or Failed || Store.Text(r, "session") is not { } session)
                return new Look(Activity.Ended);
            var connector = Store.Text(r, "connector")!;
            if (!known.TryGetValue(connector, out var looks))
                known[connector] = looks = Connectors.Make(connector).Look();
            var look = looks.TryGetValue(session, out var listed) ? listed : new Look(Activity.Ended);
            // Its connector may not list it yet, or list it before its process is running.
            return look.Activity == Activity.Ended && JustStarted(r) ? new Look(Activity.Working) : look;
        }

        /// <summary>Started moments ago and hasn't said hello: too soon to call it ended.</summary>
        private static bool JustStarted(JsonNode r) =>
            Store.Text(r, "state") == Starting && (string?)r["created"] is { } created && DateTime.UtcNow - DateTime.Parse(created, null, System.Globalization.DateTimeStyles.RoundtripKind) < TimeSpan.FromSeconds(30);
    }

    private static JsonNode Get(Brain store, long id) => store.GetRecord("agent", id);

    private static JsonNode Show(JsonNode r, Looks looks) => new JsonObject
    {
        ["agent"] = Store.Id(r), ["brain"] = Store.Text(r, "brain"), ["connector"] = Store.Text(r, "connector"), ["model"] = Store.Text(r, "model"), ["dir"] = Store.Text(r, "dir"),
        ["state"] = State(r, looks), ["waitingFor"] = looks.Of(r).WaitingFor, ["status"] = Store.Text(r, "status"), ["prompt"] = Store.Text(r, "prompt"), ["untold"] = Store.Text(r, "inbox"),
        ["started"] = (string?)r["created"], ["startedBy"] = (string?)r["createdBy"], ["lastActive"] = LastActive(r),
        ["session"] = Store.Text(r, "session"), ["problem"] = Store.Text(r, "problem"),
    };

    private static JsonObject Save(Brain store, long id, string? actor, params (string Field, JsonNode? Value)[] changes)
    {
        var given = new JsonObject();
        foreach (var (field, value) in changes)
            given[field] = value;
        return store.UpdateRecord("agent", id, given, Store.NoText, null, actor);
    }

    private static string State(JsonNode r, Looks looks)
    {
        var kept = Store.Text(r, "state")!;
        var activity = looks.Of(r).Activity;
        return kept is Stopped or Failed ? kept
            : activity == Activity.Ended ? "ended"
            : Store.Is(r, "held") || (Store.Is(r, "paused") && activity == Activity.Idle) ? "paused"
            : activity == Activity.Waiting ? "waiting"
            : Store.Is(r, "paused") ? "pausing"
            : activity == Activity.Idle && kept != Starting ? "idle"
            : activity == Activity.Idle && LastActive(r) is not null ? "silent" // else it has yet to begin
            : kept == Starting ? Starting : "working";
    }

    private static bool IsRunning(JsonNode r, Looks looks) => looks.Of(r).Activity != Activity.Ended;

    private static string? LastActive(JsonNode r) =>
        File.Exists(ActiveFile(Store.Id(r))) ? Values.Timestamp(File.GetLastWriteTimeUtc(ActiveFile(Store.Id(r)))) : null;
}
