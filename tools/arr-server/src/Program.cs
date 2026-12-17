using System.Text.Json.Nodes;
using Arr;
using ArrServer;

// arr-server: does the work of rememb-arr and swarm-arr, and answers GraphQL, over HTTP on this machine.
args = Places.Take(args);
if (args.Any(a => a is "--help" or "-h" or "help"))
{
    Console.WriteLine($"""
        {Places.ServerName}: the server behind rememb-arr and swarm-arr. Their commands start it when they need it; the tray watches it.

          arr-server [--port N] [--dev]    serve until Ctrl+C, stop, or idleSeconds without a command
          arr-server status | stop         ask the one running (--server URL for another)
          arr-server where                 its folders, settings and address, without starting it

          --port N      the port (default: port in settings.json)
          --dev         the development set: separate brains, folders and ports
          --detached    keep running when the terminal closes (how the commands start it)

        settings.json, in its folder: port ({Settings.Defaults.Port}), uiPort ({Settings.Defaults.UiPort}), idleSeconds (3600; 0 never stops).
        HTTP, from this machine only: POST /api/rememb-arr and /api/swarm-arr run a command, GET /api/status, POST /api/stop,
        POST /graphql.
        """);
    return 0;
}

try
{
    if (args is ["where"])
    {
        Console.WriteLine(new JsonObject
        {
            ["dev"] = Places.Dev, ["url"] = Places.Server.ToString(), ["settings"] = Settings.FilePath,
            ["homes"] = new JsonObject { [Places.ServerName] = Places.ServerHome, [RemembArr.Cli.App.Name] = RemembArr.Cli.App.Home, [SwarmArr.Cli.App.Name] = SwarmArr.Cli.App.Home },
        }.ToJsonString(new() { WriteIndented = true }));
        return 0;
    }
    if (args is ["status"])
    {
        Console.WriteLine((await new Remote(Places.Server).Status()).ToJsonString(new() { WriteIndented = true }));
        return 0;
    }
    if (args is ["stop"])
    {
        Console.WriteLine(new JsonObject { ["stopped"] = await new Remote(Places.Server).Stop() }.ToJsonString());
        return 0;
    }

    int? port = null;
    var detached = false;
    for (var i = 0; i < args.Length; i++)
    {
        var value = args[i] == "--port" && i + 1 < args.Length ? args[++i] : args[i].StartsWith("--port=") ? args[i]["--port=".Length..] : null;
        if (args[i] == "--detached")
            detached = true;
        else if (value is not null && int.TryParse(value, out var n) && n is >= 1 and <= 65535)
            port = n;
        else
            throw new Usage($"unknown argument '{args[i]}': arr-server takes --port N (1 to 65535), --dev, --detached, status, stop or where; --help says more");
    }
    IDisposable[] signals = detached ? Remote.IgnoreTerminal() : [];
    try
    {
        return await Server.Run([RemembArr.Cli.App, SwarmArr.Cli.App], port, GraphQl.Handle, quiet: detached);
    }
    finally
    {
        foreach (var signal in signals)
            signal.Dispose();
    }
}
catch (Usage problem)
{
    return App.Fail([Rejected.Error("", problem.Message, rule: "usage")], 2);
}
catch (IOException problem)
{
    return App.Fail([Rejected.Error("", problem.Message, rule: "server")], 1);
}
