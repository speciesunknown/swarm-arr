using System.Text;
using System.Text.Json.Nodes;
using Arr;
using Process = System.Diagnostics.Process;

namespace SwarmArr;

/// <summary>The work that isn't done by the server: what an agent's hook does, and opening its session.</summary>
public static class Local
{
    /// <summary>Waits while the agent is paused, then passes on any message.</summary>
    public static async Task<int> Hook(string connector, string agent, string moment)
    {
        try
        {
            File.WriteAllText(Agents.ActiveFile(long.Parse(agent)), "");
            while (true)
            {
                var answer = await Ask("agents", "check", agent, $"--moment={moment}");
                if ((bool)answer["wait"]!)
                {
                    await Task.Delay(1000);
                    continue;
                }
                if ((string?)answer["tell"] is { } message)
                {
                    await using var output = Console.OpenStandardOutput();
                    await output.WriteAsync(Encoding.UTF8.GetBytes(Connectors.Make(connector).Tell(Enum.Parse<Moment>(moment), message)));
                }
                return 0;
            }
        }
        catch (Exception problem) when (problem is IOException or UnauthorizedAccessException or Usage)
        {
            Console.Error.WriteLine(problem.Message);
            return 1; // the agent carries on: better than stopping it because this failed
        }
    }

    /// <summary>Opens an agent's session in this terminal, until the user leaves it. Its server must be on this machine.</summary>
    public static async Task<int> Attach(string[] args)
    {
        Response response;
        try
        {
            response = await new Remote(Places.Server).Ask(Cli.App.Name, new Request(args, null, Cli.App.Build));
        }
        catch (Usage)
        {
            return await Cli.App.Run(args); // it's refused again, and this time that's shown
        }
        if (response.Exit != 0)
            return await Cli.App.Run(args); // it's refused again, and this time that's shown
        Console.CancelKeyPress += (_, pressed) => pressed.Cancel = true; // Ctrl+C is for the session
        using var session = Process.Start(Connectors.Make((string)response.Body!["connector"]!).Attach((string)response.Body["session"]!))!;
        await session.WaitForExitAsync();
        return session.ExitCode;
    }

    /// <summary>Waits until the brain has unread mail, or the time is up, then shows its inbox. Its waiting costs an agent nothing.</summary>
    public static async Task<int> Wait(string[] args)
    {
        var seconds = 110;
        var rest = new List<string>();
        for (var i = 0; i < args.Length; i++)
        {
            var value = args[i] == "--timeout" && i + 1 < args.Length ? args[++i] : args[i].StartsWith("--timeout=") ? args[i]["--timeout=".Length..] : null;
            if (value is null)
                rest.Add(args[i]);
            else if (!int.TryParse(value, out seconds) || seconds < 0)
                return await Cli.App.Run(args); // refused there
        }
        rest[1] = "inbox";
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        while (rest.Count > 2 && DateTime.UtcNow < deadline)
        {
            try
            {
                if ((await Ask("mail", "inbox", rest[2])).AsArray().Count > 0)
                    break;
            }
            catch (Exception problem) when (problem is IOException or Usage)
            {
                break; // shown below
            }
            await Task.Delay(1000);
        }
        return await Cli.App.Run([.. rest]);
    }

    /// <summary>One of swarm-arr's own commands, through the server.</summary>
    public static async Task<JsonNode> Ask(params string[] args)
    {
        var response = await new Remote(Places.Server).Ask(Cli.App.Name, new Request(args, "swarm-arr", Cli.App.Build));
        return response.Exit == 0 ? response.Body! : throw new IOException(string.Join("; ", response.Body!.AsArray().Select(e => (string?)e!["message"])));
    }
}

/// <summary>Shows the running agents, again whenever anything changes.</summary>
public static class Watcher
{
    public static async Task<int> Run()
    {
        var live = !Console.IsOutputRedirected;
        Console.OutputEncoding = Encoding.UTF8;
        string? shown = null;
        while (true)
        {
            string table;
            try
            {
                table = Table((await Local.Ask("agents", "list")).AsArray(), live);
            }
            catch (Exception problem) when (problem is IOException or Usage)
            {
                table = problem.Message;
            }
            if (table != shown)
            {
                if (live)
                    Console.Clear();
                Console.WriteLine(table);
                shown = table;
            }
            await Task.Delay(2000);
        }
    }

    private static string Table(JsonArray agents, bool withTimes)
    {
        if (agents.Count == 0)
            return "no agents are running";
        List<string[]> rows = [withTimes ? ["agent", "brain", "model", "state", "running", "quiet", "status"] : ["agent", "brain", "model", "state", "status"]];
        foreach (var a in agents)
        {
            string[] who = [$"{a!["agent"]}", $"{a["brain"]}", $"{a["model"]}", $"{a["state"]}"];
            var status = ((string?)a["status"] ?? "").ReplaceLineEndings(" ");
            rows.Add([.. who, .. withTimes ? new[] { Since(a["started"]), Since(a["lastActive"]) } : [], status.Length > 80 ? status[..79] + "…" : status]);
        }
        var widths = Enumerable.Range(0, rows[0].Length).Select(i => rows.Max(r => r[i].Length)).ToList();
        return string.Join('\n', rows.Select(r => string.Join("  ", r.Select((cell, i) => cell.PadRight(widths[i]))).TrimEnd()));
    }

    private static string Since(JsonNode? time)
    {
        if (time is null)
            return "";
        var passed = DateTime.UtcNow - DateTimeOffset.Parse((string)time!).UtcDateTime;
        return passed.TotalMinutes < 1 ? $"{Math.Max(0, (int)passed.TotalSeconds)}s" : passed.TotalHours < 1 ? $"{(int)passed.TotalMinutes}m" : $"{(int)passed.TotalHours}h{passed.Minutes:00}m";
    }
}
