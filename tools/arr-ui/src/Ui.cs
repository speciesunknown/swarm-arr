using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using Arr;

namespace ArrUi;

/// <summary>
/// arr-ui: the web view. Serves the built page from the ui folder beside the program, on this machine only, passes its
/// GraphQL on to the server (starting a local one if need be), and opens it in the browser. It only reads.
/// </summary>
public static class Ui
{
    /// <summary>It ends this long after the last request: the page asks every few seconds while it's open.</summary>
    private static readonly TimeSpan EndAfter = TimeSpan.FromMinutes(10);

    private static readonly HttpClient Http = new(new SocketsHttpHandler { ConnectTimeout = TimeSpan.FromSeconds(5) }) { Timeout = TimeSpan.FromMinutes(2) };

    private static long lastRequest = Stopwatch.GetTimestamp();

    public static async Task<int> Run(string[] args)
    {
        args = Places.Take(args);
        if (args.Any(a => a is "--help" or "-h" or "help"))
        {
            Console.WriteLine("""
                arr-ui: the web view of the agents and their memories. Serves the page, opens it in the browser, and passes its
                questions on to the server, starting the local one if it isn't running. Ends 10 minutes after the page is closed.

                  arr-ui [--server URL] [--dev] [--port N] [--no-browser]

                  --server URL    the server (default: $ARR_SERVER, else this machine's)
                  --dev           the development set: separate brains, folders and ports
                  --port N        the page's port (default: uiPort in the server's settings.json, 7745; 7755 with --dev)
                  --no-browser    don't open the browser
                """);
            return 0;
        }
        Uri server;
        int port;
        var browse = true;
        try
        {
            server = Places.Server;
            port = Settings.Read().UiPort;
            for (var i = 0; i < args.Length; i++)
            {
                var value = args[i] == "--port" && i + 1 < args.Length ? args[++i] : args[i].StartsWith("--port=") ? args[i]["--port=".Length..] : null;
                if (args[i] == "--no-browser")
                    browse = false;
                else if (value is null || !int.TryParse(value, out port) || port is < 1 or > 65535)
                    throw new Usage("arr-ui takes --server URL, --dev, --port N (1 to 65535) and --no-browser");
            }
        }
        catch (Usage problem)
        {
            return App.Fail([Rejected.Error("", problem.Message, rule: "usage")], 2);
        }
        catch (IOException problem)
        {
            return App.Fail([Rejected.Error("", problem.Message, rule: "settings")], 1);
        }

        var page = Places.Local(port);
        using var listener = new HttpListener();
        listener.Prefixes.Add(page.ToString());
        try
        {
            listener.Start();
        }
        catch (HttpListenerException problem)
        {
            // Perhaps it's already showing: then show that.
            if (await Showing(page) is { } shown && shown == server.ToString())
            {
                Console.WriteLine($"arr-ui: already at {page}");
                if (browse)
                    Open(page);
                return 0;
            }
            return App.Fail([Rejected.Error("port", $"can't listen on port {port}: {problem.Message}", rule: "port")], 1);
        }
        Console.WriteLine($"arr-ui: {page} showing {server}{(Places.Dev ? " (dev)" : "")}, until Ctrl+C");
        if (!Directory.Exists(Built))
            Console.WriteLine("the page isn't built, so only /graphql answers: run python tools/build.py");
        _ = new Remote(server).Ensure(); // so it's ready by the time the page asks
        if (browse)
            Open(page);
        _ = Task.Run(async () =>
        {
            while (Stopwatch.GetElapsedTime(Interlocked.Read(ref lastRequest)) < EndAfter)
                await Task.Delay(TimeSpan.FromSeconds(5));
            listener.Stop();
        });
        while (listener.IsListening)
        {
            HttpListenerContext context;
            try
            {
                context = await listener.GetContextAsync();
            }
            catch (Exception problem) when (problem is HttpListenerException or ObjectDisposedException or InvalidOperationException)
            {
                break; // ended for being idle
            }
            Interlocked.Exchange(ref lastRequest, Stopwatch.GetTimestamp());
            _ = Task.Run(() => Answer(context, page, server));
        }
        return 0;
    }

    private static string Built => Path.Combine(AppContext.BaseDirectory, "ui");

    private static void Open(Uri page)
    {
        try
        {
            Process.Start(new ProcessStartInfo(page.ToString()) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception problem) when (problem is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Console.WriteLine($"can't open a browser: {problem.Message}; go to {page}");
        }
    }

    /// <summary>The server an arr-ui already at this address shows, if one is there.</summary>
    private static async Task<string?> Showing(Uri page)
    {
        try
        {
            return (string?)JsonNode.Parse(await Http.GetStringAsync(new Uri(page, "ui.json")))?["server"];
        }
        catch (Exception problem) when (problem is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            return null;
        }
    }

    private static async Task Answer(HttpListenerContext context, Uri page, Uri server)
    {
        var (request, response) = (context.Request, context.Response);
        try
        {
            // Only pages from here may ask: not another site the browser has open, even by a name that leads here.
            if (request.Headers["Host"] is not { } host || (host != $"localhost:{page.Port}" && host != $"127.0.0.1:{page.Port}"))
                await Wire.Send(response, 403, "text/plain", "only from localhost");
            else if (request.Url!.AbsolutePath == "/graphql")
                await Pass(request, response, server);
            else if (request.Url.AbsolutePath == "/ui.json")
                await Wire.Json(response, 200, new JsonObject { ["server"] = server.ToString(), ["dev"] = Places.Dev });
            else if (request.Url.AbsolutePath == "/api/status")
                await Wire.Json(response, 200, await new Remote(server).Status());
            else if (request.HttpMethod is "GET" or "HEAD")
                await File(request.Url.AbsolutePath, response);
            else
                await Wire.Send(response, 405, "text/plain", "not here");
        }
        catch (Exception problem)
        {
            try
            {
                await Wire.Send(response, 500, "text/plain", problem.Message);
            }
            catch (Exception)
            {
                // the browser has gone
            }
        }
    }

    /// <summary>Passes a GraphQL request on to the server, as it is, and its answer back.</summary>
    private static async Task Pass(HttpListenerRequest request, HttpListenerResponse response, Uri server)
    {
        if (request.HttpMethod != "POST" || !Wire.IsJson(request))
        {
            await Wire.Send(response, 415, "text/plain", "POST a GraphQL request as application/json");
            return;
        }
        var body = await Wire.Read(request);
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                using var answer = await Http.PostAsync(new Uri(server, "graphql"), new StringContent(body, Encoding.UTF8, new MediaTypeHeaderValue("application/json")));
                await Wire.Send(response, (int)answer.StatusCode, answer.Content.Headers.ContentType?.MediaType ?? "application/json", await answer.Content.ReadAsStringAsync());
                return;
            }
            catch (HttpRequestException problem) when (problem.HttpRequestError == HttpRequestError.ConnectionError)
            {
                if (attempt > 0 || !await new Remote(server).Ensure())
                {
                    await Wire.Send(response, 502, "application/json", Wire.Error($"can't reach the server at {server}: {problem.Message}"));
                    return;
                }
            }
        }
    }

    private static async Task File(string path, HttpListenerResponse response)
    {
        var root = Path.GetFullPath(Built);
        if (!Directory.Exists(root))
        {
            await Wire.Send(response, 404, "text/plain", "The page isn't built: run python tools/build.py. /graphql works without it.");
            return;
        }
        var wanted = Path.GetFullPath(Path.Combine(root, Uri.UnescapeDataString(path).TrimStart('/')));
        if (!wanted.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) || !System.IO.File.Exists(wanted))
            wanted = Path.Combine(root, "index.html"); // the page finds its own way from there
        var type = Path.GetExtension(wanted).ToLowerInvariant() switch
        {
            ".html" => "text/html", ".js" => "text/javascript", ".css" => "text/css",
            ".svg" => "image/svg+xml", ".png" => "image/png", ".ico" => "image/x-icon", ".json" => "application/json", _ => "application/octet-stream",
        };
        response.StatusCode = 200;
        response.ContentType = type.StartsWith("text/") ? type + "; charset=utf-8" : type;
        var bytes = await System.IO.File.ReadAllBytesAsync(wanted);
        response.ContentLength64 = bytes.Length;
        await response.OutputStream.WriteAsync(bytes);
        response.Close();
    }
}
