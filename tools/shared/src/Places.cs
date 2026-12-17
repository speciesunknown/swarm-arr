using System.Text.Json;
using System.Text.Json.Nodes;

namespace Arr;

/// <summary>
/// Where everything is: the folders of brains, the server's address, its settings, and the other programs of the suite.
/// --dev (or $ARR_DEV=1) moves every folder and port to a separate set, so a development build never touches the real brains.
/// </summary>
public static class Places
{
    public const string ServerName = "arr-server";

    private static bool? dev;
    private static Uri? given;
    private static string? problem;

    public static bool Dev => dev ??= Environment.GetEnvironmentVariable("ARR_DEV") is "1" or "true";

    /// <summary>Takes --dev and --server URL out of the arguments, wherever they are. A bad URL is reported when it's used.</summary>
    public static string[] Take(string[] args)
    {
        var rest = new List<string>();
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] == "--dev")
            {
                dev = true;
                continue;
            }
            var url = args[i] == "--server" ? (i + 1 < args.Length ? args[++i] : "") : args[i].StartsWith("--server=") ? args[i]["--server=".Length..] : null;
            if (url is null)
                rest.Add(args[i]);
            else
                given = Parse(url, "--server", out problem);
        }
        return [.. rest];
    }

    /// <summary>The server to ask: --server, else $ARR_SERVER, else this machine's, on the port its settings give.</summary>
    public static Uri Server => problem is not null ? throw new Usage(problem)
        : given ?? (Environment.GetEnvironmentVariable("ARR_SERVER") is { Length: > 0 } set
            ? Parse(set, "$ARR_SERVER", out var bad) ?? throw new Usage(bad!)
            : Local(Settings.Read().Port));

    public static Uri Local(int port) => new($"http://localhost:{port}/");

    private static Uri? Parse(string text, string from, out string? problem)
    {
        problem = null;
        if (Uri.TryCreate(text, UriKind.Absolute, out var url) && url.Scheme is "http" or "https" && url.Query == "" && url.Fragment == "")
            return url.AbsolutePath.EndsWith('/') ? url : new Uri(url + "/");
        problem = $"{from} takes the server's address, such as http://localhost:7744/, not '{text}'";
        return null;
    }

    /// <summary>A tool's folder: $NAME_HOME, else ~/.NAME, or ~/.NAME-dev.</summary>
    public static string Home(string name) => Environment.GetEnvironmentVariable(Variable(name, "HOME")) is { Length: > 0 } set
        ? Path.GetFullPath(set)
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "." + name + (Dev ? "-dev" : ""));

    public static string ServerHome => Home(ServerName);

    public static string Variable(string name, string suffix) => $"{name.ToUpperInvariant().Replace('-', '_')}_{suffix}";

    /// <summary>
    /// Another program of the suite: $NAME_EXE, else its copy beside this one's tool folder, published beside published and
    /// built beside built: tools/arr-server/dist goes with tools/rememb-arr/dist, and so on.
    /// </summary>
    public static string Executable(string name)
    {
        var file = OperatingSystem.IsWindows() ? name + ".exe" : name;
        if (Environment.GetEnvironmentVariable(Variable(name, "EXE")) is { Length: > 0 } set)
            return Path.GetFullPath(set);
        var here = new DirectoryInfo(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory));
        if (File.Exists(Path.Combine(here.FullName, file)))
            return Path.Combine(here.FullName, file);
        for (var folder = here; folder.Parent is { } tools; folder = tools)
        {
            var found = Path.Combine(tools.FullName, name, Path.GetRelativePath(folder.FullName, here.FullName), file);
            if (File.Exists(found))
                return Path.GetFullPath(found);
        }
        throw new IOException($"can't find {name}: build it, or set ${Variable(name, "EXE")} to its path");
    }

    /// <summary>What a program started by the server needs, to reach the same server and folders, even after it restarts.</summary>
    public static Dictionary<string, string> ForChildren(Uri server, IEnumerable<string> tools)
    {
        var environment = new Dictionary<string, string> { ["ARR_SERVER"] = server.ToString(), [Variable(ServerName, "HOME")] = ServerHome };
        foreach (var tool in tools)
            environment[Variable(tool, "HOME")] = Home(tool);
        if (Dev)
            environment["ARR_DEV"] = "1";
        return environment;
    }
}

/// <summary>The server's settings, in settings.json in its folder. Any left out have their defaults.</summary>
public sealed record Settings(int Port, int UiPort, int IdleSeconds)
{
    public static Settings Defaults => new(Places.Dev ? 7754 : 7744, Places.Dev ? 7755 : 7745, 3600);

    public static string FilePath => Path.Combine(Places.ServerHome, "settings.json");

    public static Settings Read()
    {
        var defaults = Defaults;
        string text;
        try
        {
            text = File.ReadAllText(FilePath);
        }
        catch (Exception problem) when (problem is FileNotFoundException or DirectoryNotFoundException)
        {
            return defaults;
        }
        try
        {
            var read = JsonNode.Parse(text) as JsonObject ?? throw new JsonException("it should hold an object");
            int Number(string key, int fallback, int least, int most) => read[key] is not { } node ? fallback
                : node is JsonValue value && value.TryGetValue<int>(out var n) && n >= least && n <= most ? n
                : throw new JsonException($"{key} should be a whole number from {least} to {most}");
            foreach (var key in read.Select(p => p.Key))
            {
                if (key is not ("port" or "uiPort" or "idleSeconds"))
                    throw new JsonException($"unknown setting '{key}': use port, uiPort or idleSeconds");
            }
            return new Settings(Number("port", defaults.Port, 1, 65535), Number("uiPort", defaults.UiPort, 1, 65535), Number("idleSeconds", defaults.IdleSeconds, 0, int.MaxValue));
        }
        catch (JsonException problem)
        {
            throw new IOException($"{FilePath} is wrong: {problem.Message}");
        }
    }

    /// <summary>Writes the defaults if there's no file yet, so there's something to edit. Returns its path.</summary>
    public static string Ensure()
    {
        if (!File.Exists(FilePath))
        {
            Directory.CreateDirectory(Places.ServerHome);
            var defaults = Defaults;
            File.WriteAllText(FilePath, new JsonObject
            {
                ["port"] = defaults.Port, ["uiPort"] = defaults.UiPort, ["idleSeconds"] = defaults.IdleSeconds,
            }.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n");
        }
        return FilePath;
    }
}

/// <summary>Asking the server from inside it: how one tool uses another without a round trip. The server sets it up.</summary>
public static class Inside
{
    public static Func<string, Request, Task<Response>>? Answer { get; set; }

    public static Func<string, string>? Help { get; set; }

    /// <summary>The server's own address, as programs it starts should reach it.</summary>
    public static Uri? Url { get; set; }

    public static async Task<JsonNode> AskAsync(string tool, string? actor, params string[] args)
    {
        var answer = Answer ?? throw new InvalidOperationException("only the server can ask itself");
        var response = await answer(tool, new Request(args, actor));
        if (response.Again)
            throw new IOException("the server is stopping");
        // As it would arrive over HTTP: values as JSON has them, not as the brain made them (a decimal, say), and nothing shared.
        var body = JsonNode.Parse(response.Body?.ToJsonString() ?? "null");
        // Each error is detached from the array, so the caller's answer can hold it.
        return response.Exit == 0 ? body! : throw new Rejected([.. body!.AsArray().Select(e => e!.DeepClone().AsObject())]);
    }

    public static JsonNode Ask(string tool, string? actor, params string[] args) => AskAsync(tool, actor, args).GetAwaiter().GetResult();
}
