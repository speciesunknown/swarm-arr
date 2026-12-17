using System.Text;
using System.Text.Json.Nodes;
using Arr;

namespace SwarmArr;

/// <summary>
/// Mail between brains. Each brain has an inbox of threads; a thread is between two brains, and either may reply in it.
/// Every message has a summary, which is what an inbox shows, and may have a detail, which only reading the thread shows.
/// </summary>
public static class Mail
{
    public static JsonNode Send(Brain store, Arguments a)
    {
        var from = Party(store, a[0]);
        var to = Party(store, Store.Needed(a, "--to"));
        if (from == to)
            throw new Rejected("to", "a brain can't send mail to itself");
        var summary = Summary(a);
        var thread = Store.Id(store.CreateRecords("thread", [(new JsonObject { ["from"] = from, ["to"] = to, ["summary"] = summary }, Store.NoText)], a.Actor)[0]!);
        Post(store, thread, from, to, summary, a);
        return Show(store, GetThread(store, thread), from, mark: false);
    }

    /// <summary>Answers in a thread: it goes to the other brain in it. What the replier was sent counts as read.</summary>
    public static JsonNode Reply(Brain store, Arguments a)
    {
        var brain = Party(store, a[0]);
        var thread = GetThread(store, a.Id(1));
        var other = Other(thread, brain);
        Post(store, Store.Id(thread), brain, other, Summary(a), a);
        return Show(store, thread, brain, mark: true, a.Actor);
    }

    /// <summary>A brain's threads, newest first, summaries only: by default only those with mail it hasn't read.</summary>
    public static JsonNode Inbox(Brain store, Arguments a)
    {
        var brain = Party(store, a[0]);
        a.Whole("--timeout"); // only mail wait takes it, and it must be a number
        var threads = Store.Find(store, "thread", "id", new Filter("from", "eq", brain))
            .Concat(Store.Find(store, "thread", "id", new Filter("to", "eq", brain)));
        var shown = new List<(long Last, JsonNode Entry)>();
        foreach (var thread in threads)
        {
            var messages = Messages(store, Store.Id(thread));
            var unread = messages.Count(m => IsUnread(m, brain));
            if (unread == 0 && !a.Has("--all"))
                continue;
            var last = messages[^1];
            shown.Add((Store.Id(last), new JsonObject
            {
                ["thread"] = Store.Id(thread), ["with"] = Other(thread, brain), ["summary"] = Store.Text(thread, "summary"),
                ["messages"] = messages.Count, ["unread"] = unread,
                ["last"] = new JsonObject { ["from"] = Store.Text(last, "from"), ["summary"] = Store.Text(last, "summary"), ["at"] = (string?)last["created"] },
            }));
        }
        return new JsonArray([.. shown.OrderByDescending(s => s.Last).Select(s => s.Entry)]);
    }

    /// <summary>A whole thread, with every detail. It counts as read by this brain, unless --peek.</summary>
    public static JsonNode Read(Brain store, Arguments a)
    {
        var brain = Party(store, a[0]);
        var thread = GetThread(store, a.Id(1));
        Other(thread, brain);
        return Show(store, thread, brain, mark: !a.Has("--peek"), a.Actor);
    }

    /// <summary>What a running agent of this brain hasn't been told about yet: unread mail after the last it was told of.</summary>
    public static (string? Tell, long? Last) News(Brain store, string brain, long? told)
    {
        var filters = new List<Filter> { new("to", "eq", brain), new("read", "eq", "false") };
        if (told is { } after)
            filters.Add(new Filter("id", "gt", after.ToString()));
        var news = Store.Find(store, "message", "id", [.. filters]);
        if (news.Count == 0)
            return (null, told);
        var swarm = Memory.ForBash(Places.Executable(Cli.App.Name));
        var text = new StringBuilder($"New mail for {brain}:\n");
        foreach (var message in news)
            text.Append($"- thread {message["values"]!["thread"]} from {Store.Text(message, "from")}: {Store.Text(message, "summary")}\n");
        text.Append($"Read a thread with: {swarm} mail read {brain} THREAD");
        return (text.ToString(), Store.Id(news[^1]));
    }

    // ---

    private static void Post(Brain store, long thread, string from, string to, string summary, Arguments a) =>
        store.CreateRecords("message", [(new JsonObject
        {
            ["thread"] = thread, ["from"] = from, ["to"] = to, ["summary"] = summary, ["detail"] = a.One("--detail") is { Length: > 0 } detail ? detail : null, ["read"] = false,
        }, Store.NoText)], a.Actor);

    private static JsonNode Show(Brain store, JsonNode thread, string brain, bool mark, string? actor = null)
    {
        var messages = Messages(store, Store.Id(thread));
        var shown = new JsonObject
        {
            ["thread"] = Store.Id(thread), ["between"] = new JsonArray(Store.Text(thread, "from"), Store.Text(thread, "to")), ["summary"] = Store.Text(thread, "summary"),
            ["messages"] = new JsonArray([.. messages.Select(m => (JsonNode)new JsonObject
            {
                ["from"] = Store.Text(m, "from"), ["at"] = (string?)m["created"], ["new"] = IsUnread(m, brain),
                ["summary"] = Store.Text(m, "summary"), ["detail"] = Store.Text(m, "detail"),
            })]),
        };
        if (mark)
        {
            foreach (var message in messages.Where(m => IsUnread(m, brain)))
                store.UpdateRecord("message", Store.Id(message), new JsonObject { ["read"] = true }, Store.NoText, null, actor);
        }
        return shown;
    }

    private static List<JsonNode> Messages(Brain store, long thread) => Store.Find(store, "message", "id", new Filter("thread", "eq", thread.ToString()));

    private static bool IsUnread(JsonNode message, string brain) => Store.Text(message, "to") == brain && !Store.Is(message, "read");

    private static JsonNode GetThread(Brain store, long id)
    {
        try
        {
            return store.GetRecord("thread", id);
        }
        catch (Rejected)
        {
            throw new Rejected("thread", $"there's no thread {id}", "not-found");
        }
    }

    /// <summary>The other brain in a thread; refuses a brain that isn't in it.</summary>
    private static string Other(JsonNode thread, string brain) =>
        Store.Text(thread, "from") == brain ? Store.Text(thread, "to")!
        : Store.Text(thread, "to") == brain ? Store.Text(thread, "from")!
        : throw new Rejected("thread", $"thread {Store.Id(thread)} is between {Store.Text(thread, "from")} and {Store.Text(thread, "to")}, not {brain}", "not-found");

    private static string Party(Brain store, string name)
    {
        Brains.Get(store, name);
        return name;
    }

    private static string Summary(Arguments a)
    {
        var summary = Store.Needed(a, "--summary").Trim();
        return summary.Contains('\n') ? throw new Rejected("summary", "a summary is one line: put the rest in --detail") : summary;
    }
}
