using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;

namespace Arr;

/// <summary>What the server says first. Again: it's stopping, so ask its successor.</summary>
public record Hello(string Build, int Pid, bool Again);

public record Request(string[] Args, string? Actor);

/// <summary>Body is the result when Exit is 0, else the list of errors. Again: it wasn't run, because the server is stopping.</summary>
public record Response(int Exit, JsonNode? Body, bool Again = false);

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

/// <summary>Messages on the pipe: a four-byte length, then JSON.</summary>
public static class Wire
{
    private const int MaxLength = 256 * 1024 * 1024;

    /// <summary>One pipe per folder of brains. Short, because macOS limits how long a pipe's path can be.</summary>
    public static string PipeName(App app, string home)
    {
        var path = Path.TrimEndingDirectorySeparator(home);
        if (OperatingSystem.IsWindows())
            path = path.ToLowerInvariant();
        return $"{app.Name}-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path)))[..16];
    }

    public static async Task Send<T>(Stream stream, T message, CancellationToken stop = default)
    {
        var body = JsonSerializer.SerializeToUtf8Bytes(message);
        var bytes = new byte[4 + body.Length];
        BinaryPrimitives.WriteInt32LittleEndian(bytes, body.Length);
        body.CopyTo(bytes, 4);
        await stream.WriteAsync(bytes, stop);
        await stream.FlushAsync(stop);
    }

    public static async Task<T> Receive<T>(Stream stream, CancellationToken stop = default)
    {
        var header = new byte[4];
        await stream.ReadExactlyAsync(header, stop);
        var length = BinaryPrimitives.ReadInt32LittleEndian(header);
        if (length is < 0 or > MaxLength)
            throw new IOException("the message is too long");
        var body = new byte[length];
        await stream.ReadExactlyAsync(body, stop);
        return JsonSerializer.Deserialize<T>(body) ?? throw new IOException("the message is empty");
    }
}

/// <summary>
/// The persistent server: the only process that opens the brains in its folder. Every command that names a brain, reads
/// included, goes through that brain's queue. Different brains run side by side. It ends after five minutes with nothing
/// to do (App.EndAfter).
/// </summary>
public sealed class Server
{
    private const int Listeners = 8;

    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    /// <summary>How long after the last command to hand unused memory back.</summary>
    private static readonly TimeSpan TrimAfter = TimeSpan.FromSeconds(5);

    private readonly App app;
    private readonly TimeSpan endAfter;
    private readonly string home;
    private readonly Library library;
    private readonly ConcurrentDictionary<string, Lazy<BrainQueue>> queues = new();
    private readonly ConcurrentDictionary<long, Task> conversations = new();
    private readonly TaskCompletionSource stopped = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Stopwatch uptime = Stopwatch.StartNew();
    private long lastConversation;
    private long commands;
    private long lastCommand = Stopwatch.GetTimestamp();
    private volatile bool stopping;

    private Server(App app, string home)
    {
        this.app = app;
        endAfter = app.EndAfter;
        this.home = home;
        library = new Library(home);
    }

    /// <summary>Serves until told to stop. Returns false at once if this folder already has a server.</summary>
    public static async Task<bool> Run(App app, string home)
    {
        Directory.CreateDirectory(home);
        FileStream only;
        try
        {
            only = new FileStream(Path.Combine(home, "server.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException)
        {
            return false;
        }
        using (only)
            await new Server(app, home).Serve();
        return true;
    }

    private async Task Serve()
    {
        using var closing = new CancellationTokenSource();
        var listeners = Enumerable.Range(0, Listeners).Select(_ => Task.Run(() => Listen(closing.Token))).ToList();
        // Neither a listener nor the idle watch ends early except by failing, and that ends the server.
        await await Task.WhenAny(listeners.Append(stopped.Task).Append(WatchForIdle(closing.Token)));
        closing.Cancel();
        await Task.WhenAny(Task.WhenAll(listeners), Task.Delay(Patience)); // now nothing can be added to conversations
        await Task.WhenAny(Task.WhenAll(conversations.Values), Task.Delay(Patience));
        var finished = Task.WhenAll(queues.Values.Select(q => q.Value.Finish()));
        if (await Task.WhenAny(finished, Task.Delay(Patience)) == finished)
            library.Dispose(); // before the lock goes, so the next server finds the brains closed
    }

    /// <summary>Hands memory back soon after the last command, and ends the server long after it.</summary>
    private async Task WatchForIdle(CancellationToken closing)
    {
        var trimmedAt = 0L; // the command count when memory was last handed back
        var every = TimeSpan.FromSeconds(Math.Clamp(endAfter.TotalSeconds / 10, 0.1, 1));
        while (true)
        {
            await Task.Delay(every, closing);
            var quiet = Stopwatch.GetElapsedTime(Interlocked.Read(ref lastCommand));
            if (!conversations.IsEmpty)
                continue;
            if (quiet >= endAfter)
            {
                // Anyone connecting from here on is told to ask again, and starts a new server.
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

    private async Task Listen(CancellationToken closing)
    {
        while (!closing.IsCancellationRequested)
        {
            var pipe = new NamedPipeServerStream(Wire.PipeName(app, home), PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
                PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            try
            {
                await pipe.WaitForConnectionAsync(closing);
            }
            catch (Exception problem) when (problem is IOException or OperationCanceledException)
            {
                await pipe.DisposeAsync(); // the caller left again, or we're closing
                continue;
            }
            var id = Interlocked.Increment(ref lastConversation);
            var conversation = Task.Run(() => Converse(pipe), CancellationToken.None);
            conversations[id] = conversation;
            _ = conversation.ContinueWith(_ => conversations.TryRemove(id, out Task? _), TaskScheduler.Default);
        }
    }

    private async Task Converse(NamedPipeServerStream pipe)
    {
        await using (pipe)
        {
            try
            {
                var again = stopping;
                await Wire.Send(pipe, new Hello(app.Build, Environment.ProcessId, again));
                if (!again)
                {
                    var request = await Wire.Receive<Request>(pipe);
                    if (request.Args is ["stop"])
                        await Stop(pipe);
                    else if (request.Args is ["status"])
                        await Wire.Send(pipe, new Response(0, Status())); // doesn't count as a command, so watching doesn't keep it alive
                    else
                    {
                        var response = await Answer(request);
                        Interlocked.Increment(ref commands);
                        Interlocked.Exchange(ref lastCommand, Stopwatch.GetTimestamp());
                        await Wire.Send(pipe, response);
                    }
                }
                // Let the caller read the answer and hang up first.
                using var patience = new CancellationTokenSource(Patience);
                await pipe.ReadAtLeastAsync(new byte[1], 1, throwOnEndOfStream: false, patience.Token);
            }
            catch (Exception problem) when (problem is IOException or OperationCanceledException or JsonException)
            {
                // The caller has gone. Anything it queued still runs.
            }
        }
    }

    private JsonObject Status()
    {
        using var process = Process.GetCurrentProcess();
        return new JsonObject
        {
            ["running"] = true,
            ["pid"] = Environment.ProcessId,
            ["uptimeSeconds"] = (long)uptime.Elapsed.TotalSeconds,
            ["commands"] = Interlocked.Read(ref commands),
            ["queued"] = queues.Values.Sum(q => q.Value.Waiting),
            ["workingSetBytes"] = process.WorkingSet64,
            ["privateBytes"] = process.PrivateMemorySize64,
            ["heapBytes"] = GC.GetTotalMemory(forceFullCollection: false),
        };
    }

    /// <summary>Finishes what's queued, then ends the server.</summary>
    private async Task Stop(Stream pipe)
    {
        stopping = true;
        await Task.WhenAll(queues.Values.Select(q => q.Value.Finish()));
        try
        {
            await Wire.Send(pipe, new Response(0, new JsonObject { ["stopped"] = true }));
        }
        finally
        {
            stopped.TrySetResult();
        }
    }

    private async Task<Response> Answer(Request request)
    {
        try
        {
            var (brain, run) = app.Plan(request.Args, request.Actor);
            return new Response(0, brain is null ? await ListBrains() : await Queue(brain, () => run(library)));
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

    private static Response Failed(int exit, params JsonObject[] errors) => new(exit, new JsonArray([.. errors]));

    private Task<T> Queue<T>(string brain, Func<T> work)
    {
        library.PathOf(brain); // refuses a name that can't be a brain, before it gets a queue
        return queues.GetOrAdd(brain, name => new Lazy<BrainQueue>(() => new BrainQueue(name))).Value.Add(work);
    }

    private async Task<JsonNode> ListBrains()
    {
        var result = new JsonArray();
        foreach (var brain in library.Slugs())
        {
            if (await Queue(brain, () => library.Summary(brain)) is { } summary)
                result.Add(summary);
        }
        return result;
    }
}

/// <summary>The command line's side: finds the server, starting it if need be, and asks it.</summary>
public sealed class Client(App app, string home)
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    public async Task<Response> Ask(Request request)
    {
        Directory.CreateDirectory(home);
        var clock = Stopwatch.StartNew();
        Process? starting = null;
        while (clock.Elapsed < Patience)
        {
            await using var pipe = await Connect(300);
            if (pipe is null)
            {
                // Ours ends at once if another server has the folder, perhaps one that's just stopping. Then try again.
                if (starting is null || starting.HasExited)
                {
                    starting?.Dispose();
                    starting = app.StartDetached(home, "serve --detached"); // server.lock lets one of them through
                }
                continue;
            }
            if (await Greeting(pipe) is not { Again: false } hello)
            {
                await Task.Delay(50); // it's stopping
                continue;
            }
            if (hello.Build != app.Build)
            {
                await pipe.DisposeAsync(); // a server waits for its callers to hang up before it ends
                await Stop();
                continue;
            }
            try
            {
                await Wire.Send(pipe, request);
                var response = await Wire.Receive<Response>(pipe); // however long the queue is
                if (!response.Again)
                    return response;
            }
            catch (IOException)
            {
                return new Response(1, new JsonArray(Rejected.Error("",
                    "the server stopped before it answered, so this may or may not have been done: check before trying again", rule: "unknown-outcome")));
            }
        }
        return new Response(1, new JsonArray(Rejected.Error("", $"can't reach or start the server for {home}", rule: "server")));
    }

    /// <summary>How the server is doing. Doesn't start one.</summary>
    public async Task<JsonNode> Status()
    {
        await using var pipe = await Connect(1000);
        if (pipe is null || await Greeting(pipe) is not { Again: false })
            return new JsonObject { ["running"] = false };
        await Wire.Send(pipe, new Request(["status"], null));
        return (await Wire.Receive<Response>(pipe)).Body!;
    }

    /// <summary>Stops the server and waits for its process to end. False if there isn't one.</summary>
    public async Task<bool> Stop()
    {
        await using var pipe = await Connect(1000);
        if (pipe is null || await Greeting(pipe) is not { } hello)
            return false;
        Process? server = null;
        try
        {
            server = Process.GetProcessById(hello.Pid);
            if (!hello.Again)
            {
                await Wire.Send(pipe, new Request(["stop"], null));
                await Wire.Receive<Response>(pipe);
            }
        }
        catch (Exception problem) when (problem is IOException or ArgumentException)
        {
            // It has already gone.
        }
        await pipe.DisposeAsync(); // hang up, so it can end
        using (server)
        {
            if (server is not null)
                await server.WaitForExitAsync().WaitAsync(Patience);
        }
        return true;
    }

    private async Task<NamedPipeClientStream?> Connect(int milliseconds)
    {
        var pipe = new NamedPipeClientStream(".", Wire.PipeName(app, home), PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        try
        {
            await pipe.ConnectAsync(milliseconds);
            return pipe;
        }
        catch (Exception problem) when (problem is TimeoutException or IOException)
        {
            await pipe.DisposeAsync();
            return null;
        }
    }

    private static async Task<Hello?> Greeting(Stream pipe)
    {
        try
        {
            return await Wire.Receive<Hello>(pipe);
        }
        catch (IOException)
        {
            return null; // it ended as we connected; nothing has been asked yet, so asking again is safe
        }
    }

    /// <summary>Keeps a detached process running when the terminal it was started from closes, or gets Ctrl+C.</summary>
    public static IDisposable[] IgnoreTerminal() =>
    [
        PosixSignalRegistration.Create(PosixSignal.SIGHUP, signal => signal.Cancel = true),
        PosixSignalRegistration.Create(PosixSignal.SIGINT, signal => signal.Cancel = true),
    ];
}
