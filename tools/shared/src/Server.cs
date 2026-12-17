using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;

namespace Arr;

/// <summary>A command line for one tool. Build: the client's build of that tool, if it wants a server of the same build.</summary>
public record Request(string[] Args, string? Actor, string? Build = null);

/// <summary>
/// Body is the result when Exit is 0, else the list of errors. Again: it wasn't run, because the server is stopping.
/// Stale: it wasn't run, because the server is another build of the tool than the one asking.
/// </summary>
public record Response(int Exit, JsonNode? Body, bool Again = false, bool Stale = false);

/// <summary>The queue stopped taking work before this was added to it.</summary>
public class QueueClosed : Exception;

/// <summary>
/// One brain's commands, run strictly one at a time in the order they arrived. The ConcurrentQueue keeps the order;
/// having a single thread empty it is what stops two from overlapping.
/// </summary>
public sealed class BrainQueue
{
    private readonly BlockingCollection<Action> waiting = new(new ConcurrentQueue<Action>());
    private readonly TaskCompletionSource finished = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public BrainQueue(string brain) => new Thread(Work) { IsBackground = true, Name = $"brain {brain}" }.Start();

    public Task<T> Add<T>(Func<T> work)
    {
        var reply = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            waiting.Add(() =>
            {
                try
                {
                    reply.SetResult(work());
                }
                catch (Exception problem)
                {
                    reply.SetException(problem);
                }
            });
        }
        catch (InvalidOperationException)
        {
            throw new QueueClosed();
        }
        return reply.Task;
    }

    /// <summary>How many commands are waiting, not counting the one running.</summary>
    public int Waiting => waiting.Count;

    /// <summary>Takes no more work; completes when everything already queued is done.</summary>
    public Task Finish()
    {
        waiting.CompleteAdding();
        return finished.Task;
    }

    private void Work()
    {
        foreach (var work in waiting.GetConsumingEnumerable())
            work();
        finished.SetResult();
    }
}

/// <summary>What goes over HTTP, and how.</summary>
public static class Wire
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);

    public static bool IsLoopbackName(string? host)
    {
        if (host is null)
            return false;
        var name = host.StartsWith('[') ? host[1..host.IndexOf(']')] : host.Split(':')[0];
        return name.Equals("localhost", StringComparison.OrdinalIgnoreCase) || (IPAddress.TryParse(name, out var address) && IPAddress.IsLoopback(address));
    }

    public static bool IsJson(HttpListenerRequest request) => request.ContentType?.StartsWith("application/json", StringComparison.OrdinalIgnoreCase) == true;

    public static async Task<string> Read(HttpListenerRequest request)
    {
        using var reader = new StreamReader(request.InputStream, Encoding.UTF8);
        return await reader.ReadToEndAsync();
    }

    public static Task Json(HttpListenerResponse response, int status, object body) =>
        Send(response, status, "application/json", body is JsonNode node ? node.ToJsonString() : JsonSerializer.Serialize(body, Options));

    public static async Task Send(HttpListenerResponse response, int status, string type, string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        response.StatusCode = status;
        response.ContentType = type.StartsWith("text/") || type == "application/json" ? type + "; charset=utf-8" : type;
        response.ContentLength64 = bytes.Length;
        await response.OutputStream.WriteAsync(bytes);
        response.Close();
    }

    public static string Error(string message) => new JsonObject { ["errors"] = new JsonArray(new JsonObject { ["message"] = message }) }.ToJsonString();
}

/// <summary>
/// The server: the only process that opens the brains, of every tool it hosts. Every command that names a brain, reads
/// included, goes through that brain's queue. Different brains run side by side. It answers on this machine only, over
/// HTTP: POST /api/TOOL runs a command, GET /api/status and POST /api/stop are what they say, and anything else may be
/// answered by the host program (GraphQL, for one). It ends after the settings' idleSeconds with nothing to do.
/// </summary>
public sealed class Server
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    /// <summary>How long after the last command to hand unused memory back.</summary>
    private static readonly TimeSpan TrimAfter = TimeSpan.FromSeconds(5);

    private readonly Dictionary<string, (App App, Library Library)> tools;
    private readonly Func<HttpListenerContext, Task<bool>>? more;
    private readonly HttpListener listener = new();
    private readonly ConcurrentDictionary<string, Lazy<BrainQueue>> queues = new();
    private readonly ConcurrentDictionary<long, Task> conversations = new();
    private readonly TaskCompletionSource stopped = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Stopwatch uptime = Stopwatch.StartNew();
    private long lastConversation;
    private long commands;
    private long lastCommand = Stopwatch.GetTimestamp();
    private volatile bool stopping;

    public Uri Url { get; }

    private Server(IEnumerable<App> apps, int port, Func<HttpListenerContext, Task<bool>>? more)
    {
        tools = apps.ToDictionary(a => a.Name, a => (a, new Library(Directory.CreateDirectory(a.Home).FullName)));
        this.more = more;
        Url = Places.Local(port);
        listener.Prefixes.Add(Url.ToString());
    }

    /// <summary>Serves until told to stop. Returns the exit code: 1 if the folder already has a server, or the port is taken.</summary>
    public static async Task<int> Run(IReadOnlyList<App> apps, int? port, Func<HttpListenerContext, Task<bool>>? more = null, bool quiet = false)
    {
        var home = Directory.CreateDirectory(Places.ServerHome).FullName;
        FileStream only;
        try
        {
            only = new FileStream(Path.Combine(home, "server.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException)
        {
            return Fail($"{home} already has a server", "server");
        }
        using (only)
        {
            Server server;
            try
            {
                server = new Server(apps, port ?? Settings.Read().Port, more);
                server.listener.Start();
            }
            catch (Exception problem) when (problem is IOException or HttpListenerException or UnauthorizedAccessException)
            {
                return Fail($"can't serve: {problem.Message}", "server");
            }
            Inside.Answer = server.Answer;
            Inside.Help = tool => server.tools[tool].App.Help([]);
            Inside.Url = server.Url;
            if (!quiet)
                Console.WriteLine($"{Places.ServerName}: {server.Url}{(Places.Dev ? " (dev)" : "")}, brains in {string.Join(" and ", server.tools.Values.Select(t => t.App.Home))}; until Ctrl+C or stop");
            Console.CancelKeyPress += (_, pressed) =>
            {
                pressed.Cancel = true;
                server.stopping = true;
                server.stopped.TrySetResult();
            };
            // Says where it's listening, now that it is: clients here wait for this rather than knock on a closed port.
            server.said = Path.Combine(home, Remote.Listening);
            File.WriteAllText(server.said, new JsonObject { ["url"] = server.Url.ToString(), ["pid"] = Environment.ProcessId }.ToJsonString());
            try
            {
                await server.Serve();
            }
            finally
            {
                File.Delete(server.said);
            }
        }
        return 0;
    }

    private string? said;

    private static int Fail(string message, string rule)
    {
        Console.Error.Write(Formats.Write(new JsonObject { ["errors"] = new JsonArray(Rejected.Error("", message, rule: rule)) }, Format.Json));
        return 1;
    }

    private async Task Serve()
    {
        using var closing = new CancellationTokenSource();
        var listening = Task.Run(Listen, CancellationToken.None);
        // Neither the listener nor the idle watch ends early except by failing, and that ends the server.
        await await Task.WhenAny(listening, stopped.Task, WatchForIdle(closing.Token));
        stopping = true; // from here on, whoever asks is told to ask again, and starts a new server
        if (said is not null)
            File.Delete(said); // they wait for this server to end, rather than knock
        closing.Cancel();
        await Task.WhenAny(Task.WhenAll(conversations.Values), Task.Delay(Patience));
        var finished = Task.WhenAll(queues.Values.Select(q => q.Value.Finish()));
        var done = await Task.WhenAny(finished, Task.Delay(Patience)) == finished;
        listener.Close();
        if (done)
        {
            foreach (var (_, library) in tools.Values)
                library.Dispose(); // before the lock goes, so the next server finds the brains closed
        }
    }

    /// <summary>Hands memory back soon after the last command, and ends the server long after it.</summary>
    private async Task WatchForIdle(CancellationToken closing)
    {
        var trimmedAt = 0L; // the command count when memory was last handed back
        var endAfter = TimeSpan.Zero;
        while (true)
        {
            try
            {
                endAfter = TimeSpan.FromSeconds(Settings.Read().IdleSeconds); // a change applies at once
            }
            catch (IOException)
            {
                // the file is being edited: keep the last good value
            }
            var every = endAfter == TimeSpan.Zero ? TimeSpan.FromSeconds(1) : TimeSpan.FromSeconds(Math.Clamp(endAfter.TotalSeconds / 10, 0.1, 1));
            await Task.Delay(every, closing);
            var quiet = Stopwatch.GetElapsedTime(Interlocked.Read(ref lastCommand));
            if (!conversations.IsEmpty)
                continue;
            if (endAfter > TimeSpan.Zero && quiet >= endAfter)
            {
                stopping = true;
                stopped.TrySetResult();
                await Task.Delay(Timeout.Infinite, closing);
            }
            var count = Interlocked.Read(ref commands);
            if (quiet >= TrimAfter && count != trimmedAt)
            {
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
                trimmedAt = count;
            }
        }
    }

    private async Task Listen()
    {
        while (true)
        {
            HttpListenerContext context;
            try
            {
                context = await listener.GetContextAsync();
            }
            catch (Exception problem) when (problem is HttpListenerException or ObjectDisposedException or InvalidOperationException)
            {
                if (stopping)
                    await Task.Delay(Timeout.Infinite); // closed on purpose
                throw;
            }
            var id = Interlocked.Increment(ref lastConversation);
            var conversation = Task.Run(() => Converse(context), CancellationToken.None);
            if (context.Request.Url?.AbsolutePath != "/api/status")
                conversations[id] = conversation; // watching doesn't keep it alive
            _ = conversation.ContinueWith(_ => conversations.TryRemove(id, out Task? _), TaskScheduler.Default);
        }
    }

    private async Task Converse(HttpListenerContext context)
    {
        var (request, response) = (context.Request, context.Response);
        try
        {
            var path = request.Url!.AbsolutePath;
            // Only programs on this machine may ask: not a web page that reached here by some other name.
            if (!Wire.IsLoopbackName(request.Headers["Host"]))
                await Wire.Send(response, 403, "text/plain", "only from this machine");
            else if (path == "/api/status")
                await Wire.Json(response, 200, Status());
            else if (path.StartsWith("/api/"))
            {
                // Only JSON: a page on another site can't send that without asking first, and it's never answered.
                if (request.HttpMethod != "POST" || !Wire.IsJson(request))
                    await Wire.Send(response, 415, "text/plain", "POST JSON");
                else if (path == "/api/stop")
                    await Stop(response);
                else if (!tools.ContainsKey(path[5..]))
                    await Wire.Send(response, 404, "text/plain", $"no tool {path[5..]} here: {string.Join(", ", tools.Keys)}");
                else
                    await Command(path[5..], request, response);
            }
            else if (more is not null && await Counted(() => more(context)))
            {
                // answered
            }
            else
                await Wire.Send(response, 404, "text/plain", "not here");
        }
        catch (Exception problem) when (problem is HttpListenerException or IOException or ObjectDisposedException)
        {
            // The caller has gone. Anything it queued still runs.
        }
        catch (Exception problem) // a bug: answer anyway, or the caller waits for ever
        {
            try
            {
                await Wire.Send(response, 500, "text/plain", problem.ToString());
            }
            catch
            {
                response.Abort(); // the answer had begun: end it, so the caller at least sees that
            }
        }
    }

    private async Task<T> Counted<T>(Func<Task<T>> work)
    {
        try
        {
            return await work();
        }
        finally
        {
            Interlocked.Increment(ref commands);
            Interlocked.Exchange(ref lastCommand, Stopwatch.GetTimestamp());
        }
    }

    private async Task Command(string tool, HttpListenerRequest request, HttpListenerResponse response)
    {
        Request? asked;
        try
        {
            asked = JsonSerializer.Deserialize<Request>(await Wire.Read(request), Wire.Options);
        }
        catch (JsonException problem)
        {
            await Wire.Send(response, 400, "application/json", Wire.Error(problem.Message));
            return;
        }
        if (asked?.Args is null)
        {
            await Wire.Send(response, 400, "application/json", Wire.Error("no args"));
            return;
        }
        var answer = stopping ? new Response(1, null, Again: true)
            : asked.Build is { } build && build != tools[tool].App.Build ? new Response(1, null, Stale: true)
            : await Counted(() => Answer(tool, asked));
        await Wire.Json(response, 200, answer);
    }

    private JsonObject Status()
    {
        using var process = Process.GetCurrentProcess();
        return new JsonObject
        {
            ["running"] = true,
            ["url"] = Url.ToString(),
            ["dev"] = Places.Dev,
            ["pid"] = Environment.ProcessId,
            ["uptimeSeconds"] = (long)uptime.Elapsed.TotalSeconds,
            ["commands"] = Interlocked.Read(ref commands),
            ["queued"] = queues.Values.Sum(q => q.Value.Waiting),
            ["workingSetBytes"] = process.WorkingSet64,
            ["privateBytes"] = process.PrivateMemorySize64,
            ["heapBytes"] = GC.GetTotalMemory(forceFullCollection: false),
            ["homes"] = new JsonObject([new(Places.ServerName, Places.ServerHome), .. tools.Values.Select(t => KeyValuePair.Create(t.App.Name, (JsonNode?)t.App.Home))]),
            ["builds"] = new JsonObject(tools.Values.Select(t => KeyValuePair.Create(t.App.Name, (JsonNode?)t.App.Build))),
        };
    }

    /// <summary>Finishes what's queued, then ends the server.</summary>
    private async Task Stop(HttpListenerResponse response)
    {
        stopping = true;
        await Task.WhenAll(queues.Values.Select(q => q.Value.Finish()));
        try
        {
            await Wire.Json(response, 200, new JsonObject { ["stopped"] = true, ["pid"] = Environment.ProcessId });
        }
        finally
        {
            stopped.TrySetResult();
        }
    }

    /// <summary>Runs a command of one of its tools, from a client or from inside.</summary>
    public async Task<Response> Answer(string tool, Request request)
    {
        var (app, library) = tools[tool];
        try
        {
            var (brain, run) = app.Plan(request.Args, request.Actor);
            return new Response(0, brain is null ? await ListBrains(tool, library) : await Queue(tool, library, brain, () => run(library)));
        }
        catch (QueueClosed)
        {
            return new Response(1, null, Again: true);
        }
        catch (Usage problem)
        {
            return Failed(2, Rejected.Error("", problem.Message, rule: "usage"));
        }
        catch (Rejected rejected)
        {
            return Failed(1, [.. rejected.Errors]);
        }
        catch (Exception problem) when (problem is IOException or UnauthorizedAccessException or SqliteException)
        {
            return Failed(1, Rejected.Error("", problem.Message, rule: "storage"));
        }
        catch (Exception problem) // a bug: report it, and keep serving everyone else
        {
            return Failed(1, Rejected.Error("", problem.ToString(), rule: "internal"));
        }
    }

    private static Response Failed(int exit, params JsonObject[] errors) =>
        new(exit, new JsonArray([.. errors.Select(e => e.Parent is null ? e : e.DeepClone())]));

    private Task<T> Queue<T>(string tool, Library library, string brain, Func<T> work)
    {
        library.PathOf(brain); // refuses a name that can't be a brain, before it gets a queue
        return queues.GetOrAdd($"{tool}/{brain}", name => new Lazy<BrainQueue>(() => new BrainQueue(name))).Value.Add(work);
    }

    private async Task<JsonNode> ListBrains(string tool, Library library)
    {
        var result = new JsonArray();
        foreach (var brain in library.Slugs())
        {
            if (await Queue(tool, library, brain, () => library.Summary(brain)) is { } summary)
                result.Add(summary);
        }
        return result;
    }
}

/// <summary>A client's side: asks a server, and on this machine starts one if there's none.</summary>
public sealed class Remote(Uri url)
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    private static readonly HttpClient Http = new(new SocketsHttpHandler { ConnectTimeout = TimeSpan.FromSeconds(5) }) { Timeout = Timeout.InfiniteTimeSpan };

    public Uri Url => url;

    /// <summary>Only a server on this machine is started, or restarted for being another build.</summary>
    public bool IsLocal => url.IsLoopback;

    /// <summary>The file in the server's folder that says where it's listening, while it is.</summary>
    public const string Listening = "server.json";

    private enum Here { None, Busy, Ready, Elsewhere }

    /// <summary>
    /// What's known of this machine's server without knocking, which on Windows takes seconds when nothing's there: none, busy
    /// (starting or stopping), ready at this URL, or at another.
    /// </summary>
    private (Here Is, string? At) Look()
    {
        var home = Places.ServerHome;
        try
        {
            using var probe = new FileStream(Path.Combine(home, "server.lock"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            return (Here.None, null);
        }
        catch (Exception problem) when (problem is FileNotFoundException or DirectoryNotFoundException)
        {
            return (Here.None, null);
        }
        catch (Exception problem) when (problem is IOException or UnauthorizedAccessException)
        {
            // a server has it
        }
        try
        {
            var at = (string?)JsonNode.Parse(File.ReadAllText(Path.Combine(home, Listening)))?["url"];
            return at is not null && new Uri(at).Port == url.Port ? (Here.Ready, at) : (Here.Elsewhere, at);
        }
        catch (Exception problem) when (problem is IOException or UnauthorizedAccessException or JsonException or UriFormatException)
        {
            return (Here.Busy, null);
        }
    }

    /// <summary>On this machine, starts the server or waits for it until it's listening. Null when it is (or isn't on this machine), else why not.</summary>
    private async Task<string?> Ready(Stopwatch clock)
    {
        Process? starting = null;
        while (IsLocal && clock.Elapsed < Patience)
        {
            var (here, at) = Look();
            if (here == Here.Ready)
                return null;
            if (here == Here.Elsewhere)
                return $"the server for {Places.ServerHome} is at {at}, not {url}";
            // Ours ends at once if another server has the folder, perhaps one that's just stopping. Then try again.
            if (here == Here.None && (starting is null || starting.HasExited))
            {
                starting?.Dispose();
                starting = StartServer();
            }
            await Task.Delay(25);
        }
        return IsLocal ? $"can't start the server at {url}" : null;
    }

    public async Task<Response> Ask(string tool, Request request)
    {
        var clock = Stopwatch.StartNew();
        while (clock.Elapsed < Patience)
        {
            if (await Ready(clock) is { } why)
                return Failed(why, "server");
            HttpResponseMessage answer;
            try
            {
                answer = await Http.PostAsync(new Uri(url, $"api/{tool}"), Body(request));
            }
            catch (HttpRequestException problem) when (problem.HttpRequestError is HttpRequestError.ConnectionError or HttpRequestError.NameResolutionError)
            {
                if (!IsLocal)
                    return Failed($"can't reach the server at {url}: {problem.Message}", "server");
                await Task.Delay(50); // it has just stopped
                continue;
            }
            catch (TaskCanceledException)
            {
                return Failed($"can't reach the server at {url}: it didn't answer the connection", "server");
            }
            catch (HttpRequestException)
            {
                return Failed("the server stopped before it answered, so this may or may not have been done: check before trying again", "unknown-outcome");
            }
            using (answer)
            {
                if (!answer.IsSuccessStatusCode)
                    return Failed($"{url} answered {(int)answer.StatusCode} {answer.ReasonPhrase}: {(await answer.Content.ReadAsStringAsync()).Trim()}", "server");
                var response = JsonSerializer.Deserialize<Response>(await answer.Content.ReadAsStringAsync(), Wire.Options)!;
                if (response.Again)
                {
                    await Task.Delay(50); // it's stopping
                    continue;
                }
                if (response.Stale)
                {
                    if (IsLocal)
                        await Stop(); // and start ours
                    else
                        request = request with { Build = null }; // someone else's: use it as it is
                    continue;
                }
                return response;
            }
        }
        return Failed($"can't reach or start the server at {url}", "server");
    }

    private static Response Failed(string message, string rule) => new(1, new JsonArray(Rejected.Error("", message, rule: rule)));

    private static StringContent Body(object body) => new(body is JsonNode node ? node.ToJsonString() : JsonSerializer.Serialize(body, Wire.Options), Encoding.UTF8, new MediaTypeHeaderValue("application/json"));

    /// <summary>How the server is doing. Doesn't start one.</summary>
    public async Task<JsonObject> Status()
    {
        if (IsLocal && Look().Is != Here.Ready)
            return new JsonObject { ["running"] = false, ["url"] = url.ToString() };
        try
        {
            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            using var answer = await Http.GetAsync(new Uri(url, "api/status"), stop.Token);
            if (answer.IsSuccessStatusCode && JsonNode.Parse(await answer.Content.ReadAsStringAsync(stop.Token)) is JsonObject status)
                return status;
        }
        catch (Exception problem) when (problem is HttpRequestException or OperationCanceledException or JsonException)
        {
            // not there
        }
        return new JsonObject { ["running"] = false, ["url"] = url.ToString() };
    }

    /// <summary>Starts the server unless it's running; true once it answers.</summary>
    public async Task<bool> Ensure() => await Ready(Stopwatch.StartNew()) is null && (bool?)(await Status())["running"] == true;

    /// <summary>Stops the server, and on this machine waits for its process to end. False if there isn't one.</summary>
    public async Task<bool> Stop()
    {
        if (IsLocal && Look().Is == Here.None)
            return false;
        JsonNode? said;
        try
        {
            using var answer = await Http.PostAsync(new Uri(url, "api/stop"), Body(new JsonObject()));
            if (!answer.IsSuccessStatusCode)
                return false;
            said = JsonNode.Parse(await answer.Content.ReadAsStringAsync());
        }
        catch (HttpRequestException)
        {
            return false;
        }
        if (IsLocal && (int?)said?["pid"] is { } pid)
        {
            try
            {
                using var server = Process.GetProcessById(pid);
                await server.WaitForExitAsync().WaitAsync(Patience);
            }
            catch (ArgumentException)
            {
                // It has already gone.
            }
        }
        return true;
    }

    /// <summary>
    /// Starts the server on this URL's port, as a process that outlives this one. It mustn't inherit our output: whoever is
    /// reading that would wait for it to end. It gets our environment, so the same folders.
    /// </summary>
    private Process StartServer()
    {
        var home = Directory.CreateDirectory(Places.ServerHome).FullName;
        var windows = OperatingSystem.IsWindows();
        return Process.Start(new ProcessStartInfo(Places.Executable(Places.ServerName), $"--detached --port {url.Port}{(Places.Dev ? " --dev" : "")}")
        {
            WorkingDirectory = home, // not the caller's folder, which it would keep in use
            UseShellExecute = windows, // on Windows, this is what stops it inheriting our output
            WindowStyle = ProcessWindowStyle.Hidden,
            RedirectStandardInput = !windows,
            RedirectStandardOutput = !windows,
            RedirectStandardError = !windows,
        }) ?? throw new IOException($"can't start {Places.ServerName}");
    }

    /// <summary>Keeps a detached process running when the terminal it was started from closes, or gets Ctrl+C.</summary>
    public static IDisposable[] IgnoreTerminal() =>
    [
        PosixSignalRegistration.Create(PosixSignal.SIGHUP, signal => signal.Cancel = true),
        PosixSignalRegistration.Create(PosixSignal.SIGINT, signal => signal.Cancel = true),
    ];
}
