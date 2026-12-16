using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json.Nodes;

namespace Arr;

/// <summary>The command line itself is wrong.</summary>
public class Usage(string message) : Exception(message);

/// <summary>Positionals and options are space-separated. It runs in the server. Without Help, it's only for the tool's own use.</summary>
public sealed record Command(string Name, string Positionals, string Options, string Help, Func<Library, Arguments, JsonNode> Run)
{
    /// <summary>An option it can't do without, if any. Leaving it out shows the command's help.</summary>
    public string? Needs { get; init; }

    public bool Lacks(IEnumerable<string> args) => Needs is not null && !args.Any(a => a == Needs || (a.StartsWith(Needs + "=") && a.Length > Needs.Length + 1));
}

/// <summary>A command's parsed arguments.</summary>
public class Arguments(IReadOnlyList<string> positionals, ILookup<string, string> options, string? actor)
{
    public int Count => positionals.Count;

    public string this[int index] => positionals[index];

    public string? One(string option) => options[option].LastOrDefault();

    public List<string> All(string option) => options[option].ToList();

    public bool Has(string option) => options.Contains(option);

    public long Id(int index) =>
        long.TryParse(positionals[index], NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? id : throw new Usage($"expected a record ID, not '{positionals[index]}'");

    public int? Whole(string option) =>
        One(option) is not { } text ? null
        : int.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number) ? number
        : throw new Usage($"{option} takes a whole number, not '{text}'");

    /// <summary>Who is doing this, for the history.</summary>
    public string? Actor => One("--by") ?? actor;
}

/// <summary>
/// A command-line tool whose work is done by a server that starts and stops by itself. Every one has the commands serve,
/// stop and status, the option --format, and the variables NAME_HOME, NAME_ACTOR, NAME_FORMAT and NAME_IDLE_SECONDS.
/// </summary>
public sealed class App
{
    /// <summary>Also the name of its executable, and of its folder in the user's home.</summary>
    public required string Name { get; init; }

    public required string About { get; init; }

    public required IReadOnlyList<Command> Commands { get; init; }

    public required IReadOnlyDictionary<string, string> OptionHelp { get; init; }

    /// <summary>The end of the help text.</summary>
    public required string Notes { get; init; }

    /// <summary>The queue a command waits in, one for each brain file it may use. Null: the server's list of brains.</summary>
    public required Func<Arguments, string?> QueueFor { get; init; }

    /// <summary>Options whose value may be @file, or - for standard input.</summary>
    public string[] FileOptions { get; init; } = [];

    /// <summary>
    /// Options whose value is always taken as it is. Each also has a twin, such as --context-file for --context, which takes
    /// the path of a file that holds the value, or - for standard input.
    /// </summary>
    public string[] TextOptions { get; init; } = [];

    /// <summary>Options without a value.</summary>
    public string[] Flags { get; init; } = ["--yes"];

    /// <summary>Options whose value is a path, relative to where the command is run.</summary>
    public string[] PathOptions { get; init; } = [];

    /// <summary>Changes the arguments in the client, once files are read and paths are absolute.</summary>
    public Func<string[], string[]> Expand { get; init; } = args => args;

    /// <summary>Other names for commands.</summary>
    public IReadOnlyDictionary<string, string> Aliases { get; init; } = new Dictionary<string, string>();

    /// <summary>Identifies this build, so a client never talks to a server built from other source.</summary>
    public string Build { get; } = string.Concat(new[] { Assembly.GetEntryAssembly(), typeof(App).Assembly }.Select(a => a?.ManifestModule.ModuleVersionId.ToString("N")));

    public string Variable(string suffix) => $"{Name.ToUpperInvariant().Replace('-', '_')}_{suffix}";

    private string? Setting(string suffix) => Environment.GetEnvironmentVariable(Variable(suffix)) is { Length: > 0 } value ? value : null;

    public string Home => Setting("HOME") is { } set
        ? Path.GetFullPath(set)
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "." + Name);

    /// <summary>How long the server waits with nothing to do before it ends.</summary>
    public TimeSpan EndAfter => TimeSpan.FromSeconds(int.TryParse(Setting("IDLE_SECONDS"), out var seconds) && seconds > 0 ? seconds : 300);

    // --- running ---

    /// <summary>The whole program. Returns its exit code: 0 done, 1 refused, 2 wrong usage.</summary>
    public async Task<int> Run(string[] args)
    {
        try
        {
            Console.OutputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        }
        catch (IOException)
        {
            // No console to set it on; redirected output is UTF-8 already.
        }

        try
        {
            (args, var format) = TakeFormat(args);
            if (args.Length == 0 || args.Any(a => a is "--help" or "-h") || args[0] == "help")
            {
                Console.WriteLine(Help([.. args.TakeWhile(a => !a.StartsWith('-') && a != "help")]));
                return 0;
            }
            if (args is ["serve"] or ["serve", "--detached"])
            {
                IDisposable[] signals = args.Length == 2 ? Client.IgnoreTerminal() : [];
                var served = await Server.Run(this, Home);
                foreach (var signal in signals)
                    signal.Dispose();
                return served ? 0 : Fail([Rejected.Error("", $"{Home} already has a server", rule: "server")], 1);
            }

            var client = new Client(this, Home);
            if (args is ["stop"])
                return Print(new JsonObject { ["stopped"] = await client.Stop() }, format);
            if (args is ["status"])
                return Print(await client.Status(), format);
            args = Expand(Localise(args));
            if (Find(args)?.Lacks(args) == true)
                Console.WriteLine(Help(args[..2])); // the server says what's wrong
            var response = await client.Ask(new Request(args, Setting("ACTOR")));
            return response.Exit == 0
                ? Print(response.Body!, format)
                : Fail(response.Body!.AsArray().Select(e => e!.DeepClone().AsObject()), response.Exit);
        }
        catch (Usage problem)
        {
            return Fail([Rejected.Error("", problem.Message, rule: "usage")], 2);
        }
        catch (Exception problem) when (problem is IOException or UnauthorizedAccessException or TimeoutException or Win32Exception)
        {
            return Fail([Rejected.Error("", problem.Message, rule: "server")], 1);
        }
    }

    private static int Fail(IEnumerable<JsonObject> errors, int code)
    {
        Console.Error.Write(Formats.Write(new JsonObject { ["errors"] = new JsonArray([.. errors]) }, Format.Json));
        return code;
    }

    private static int Print(JsonNode result, Format format)
    {
        Console.Out.Write(Formats.Write(result, format));
        if (format == Format.Tsv && Tsv.Note(result) is { } note)
            Console.Error.WriteLine(note);
        return 0;
    }

    /// <summary>
    /// Starts another copy of this program that outlives this one. It mustn't inherit our output: whoever is reading that
    /// would wait for it to end.
    /// </summary>
    public Process StartDetached(string home, string arguments)
    {
        Environment.SetEnvironmentVariable(Variable("HOME"), home);
        var windows = OperatingSystem.IsWindows();
        return Process.Start(new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, windows ? Name + ".exe" : Name), arguments)
        {
            WorkingDirectory = home, // not the caller's folder, which it would keep in use
            UseShellExecute = windows, // on Windows, this is what stops it inheriting our output
            WindowStyle = ProcessWindowStyle.Hidden,
            RedirectStandardInput = !windows,
            RedirectStandardOutput = !windows,
            RedirectStandardError = !windows,
        }) ?? throw new IOException($"can't start {Name}");
    }

    // --- in the client ---

    /// <summary>The arguments without --format, and the format it names (else $NAME_FORMAT, else YAML).</summary>
    private (string[] Args, Format Format) TakeFormat(string[] args)
    {
        const string option = "--format";
        var name = Setting("FORMAT") ?? "yaml";
        var rest = new List<string>();
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i].StartsWith(option + "="))
                name = args[i][(option.Length + 1)..];
            else if (args[i] == option)
                name = ++i < args.Length ? args[i] : throw new Usage("--format needs a value: yaml, json or tsv");
            else
                rest.Add(args[i]);
        }
        return ([.. rest], Formats.Parse(name));
    }

    /// <summary>
    /// The same arguments with whatever depends on the caller settled, because the server has another working folder and no
    /// standard input: @file and - become what they hold, paths become absolute, and --yaml becomes --json.
    /// </summary>
    private string[] Localise(string[] args)
    {
        var result = new List<string>();
        var requests = 0;
        var twins = TextOptions.Select(o => o + FileSuffix).ToList();
        foreach (var text in TextOptions)
        {
            if (Gives(args, text) && Gives(args, text + FileSuffix))
                throw new Usage($"give {text} or {text}{FileSuffix}, not both");
        }
        for (var i = 0; i < args.Length; i++)
        {
            var option = FileOptions.Concat(PathOptions).Concat(TextOptions).Concat(twins).FirstOrDefault(o => args[i] == o || args[i].StartsWith(o + "="));
            var alone = args[i] == option && (i + 1 == args.Length || args[i + 1].StartsWith("--"));
            if (alone && twins.Contains(option!))
                throw new Usage($"{option} needs the path of a file, or - for standard input");
            if (option is null || alone) // if its value is missing, the server reports that
            {
                result.Add(args[i]);
                continue;
            }
            var value = args[i] == option ? args[i + 1] : args[i][(option.Length + 1)..];
            if (args[i] == option)
                i++;
            if (option is "--json" or "--yaml" && ++requests > 1)
                throw new Usage("give --json or --yaml once");
            if (twins.Contains(option))
            {
                value = ReadFile(value == "-" ? value : "@" + value);
                option = option[..^FileSuffix.Length];
            }
            else if (PathOptions.Contains(option))
                value = value == "" ? "" : FullPath(option, value); // blank clears it
            else if (FileOptions.Contains(option) && (value == "-" || value.StartsWith('@')))
                value = ReadFile(value);
            result.Add(option == "--yaml" ? $"--json={Yaml.Read(value)?.ToJsonString() ?? "null"}" : $"{option}={value}");
        }
        return [.. result];
    }

    private const string FileSuffix = "-file";

    private static bool Gives(string[] args, string option) => args.Any(a => a == option || a.StartsWith(option + "="));

    private static string FullPath(string option, string path)
    {
        try
        {
            return Path.GetFullPath(path);
        }
        catch (ArgumentException)
        {
            throw new Usage($"{option} takes a path, not '{path}'");
        }
    }

    private static string ReadFile(string source)
    {
        try
        {
            if (source != "-")
                return File.ReadAllText(source[1..]);
            using var input = new StreamReader(Console.OpenStandardInput(), Encoding.UTF8);
            return input.ReadToEnd();
        }
        catch (Exception problem) when (problem is ArgumentException or IOException or UnauthorizedAccessException)
        {
            throw new Usage($"can't read {source.TrimStart('@')}: {problem.Message}");
        }
    }

    // --- in the server ---

    /// <summary>Checks a command line. Returns the queue to run it in (null: the list of brains) and the work to do.</summary>
    public (string? Queue, Func<Library, JsonNode> Run) Plan(string[] args, string? actor)
    {
        var name = string.Join(' ', args.Take(2));
        var command = Find(args)
            ?? throw new Usage($"unknown command '{name}': use one of {string.Join(", ", Shown.Select(c => c.Name))}, or --help");
        var allowed = Words(command.Options);
        var positionals = new List<string>();
        var options = new List<(string Name, string Value)>();
        for (var i = 2; i < args.Length; i++)
        {
            if (!args[i].StartsWith("--"))
            {
                positionals.Add(args[i]);
                continue;
            }
            var equals = args[i].IndexOf('=');
            var option = equals < 0 ? args[i] : args[i][..equals];
            if (!allowed.Contains(option))
                throw new Usage($"'{command.Name}' has no option {option}" + (allowed.Length == 0 ? "" : $": use {string.Join(", ", allowed)}"));
            if (Flags.Contains(option))
                options.Add((option, ""));
            else if (equals >= 0)
                options.Add((option, args[i][(equals + 1)..]));
            else if (i + 1 < args.Length && !args[i + 1].StartsWith("--"))
                options.Add((option, args[++i]));
            else
                throw new Usage($"{option} needs a value (one that starts with -- goes after =, as {option}=value)");
        }
        if (command.Lacks(args))
            throw new Usage($"'{command.Name}' needs {command.Needs}");
        var expected = Words(command.Positionals);
        if (positionals.Count != expected.Length)
            throw new Usage($"usage: {Name} {command.Name} {string.Join(' ', expected.Select(p => $"<{p}>"))}{(allowed.Length > 0 ? " [options]" : "")}, but got {positionals.Count} of {expected.Length} arguments");
        var arguments = new Arguments(positionals, options.ToLookup(o => o.Name, o => o.Value), actor);
        return (QueueFor(arguments), library => command.Run(library, arguments));
    }

    private Command? Find(string[] args)
    {
        var name = string.Join(' ', args.Take(2));
        return Commands.FirstOrDefault(c => c.Name == Aliases.GetValueOrDefault(name, name));
    }

    private IEnumerable<Command> Shown => Commands.Where(c => c.Help.Length > 0);

    private static string[] Words(string text) => text.Split(' ', StringSplitOptions.RemoveEmptyEntries);

    // --- help ---

    public string Help(string[] about)
    {
        var name = string.Join(' ', about.Take(2));
        var chosen = Shown.Where(c => name == "" || c.Name == name || c.Name.StartsWith(name + " ")).ToList();
        if (chosen.Count == 0)
            chosen = [.. Shown];
        var help = new StringBuilder($"{Name}: {About}\n\n");
        foreach (var command in chosen)
            help.Append($"  {string.Join(' ', [command.Name, .. Words(command.Positionals).Select(p => $"<{p}>"), .. command.Needs is { } needs ? new[] { needs, $"<{Words(OptionHelp[needs])[0].ToLowerInvariant()}>" } : []]),-46} {command.Help}\n");
        if (chosen.Count == Shown.Count())
            help.Append("""

                  status                                         whether the server is running, and the memory it uses
                  stop                                           finish what's queued and stop the server

                The server starts by itself when a command needs it, and stops after 5 minutes without one.

                """);
        help.Append("\noptions:\n");
        foreach (var option in chosen.SelectMany(c => Words(c.Options)).Distinct())
        {
            help.Append($"  {option} {OptionHelp[option]}\n");
            if (TextOptions.Contains(option))
                help.Append($"  {option + FileSuffix + " FILE",-20} the same, from a file; - for standard input\n");
        }
        help.Append($"  --format yaml|json|tsv  how to print the result, on any command (default: ${Variable("FORMAT")}, else yaml)\n");
        return help.Append('\n').Append(Notes).ToString();
    }
}
