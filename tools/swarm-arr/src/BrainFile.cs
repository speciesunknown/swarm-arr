using System.Text.Json.Nodes;
using Arr;

namespace SwarmArr;

/// <summary>
/// A YAML file that describes a brain. It's only another way to write the options of brains create and brains configure, and
/// it's read in the client. Paths in it are relative to it, so it works from any folder.
/// </summary>
public static class BrainFile
{
    public const string Option = "--file";

    private const string FileSuffix = "-file";
    private static readonly string[] Keys = ["name", "connector", "model", "dir", "output", "shared", "description", "description-file", "context", "context-file"];

    /// <summary>The arguments with --file replaced by what it holds. Options on the command line win over the file's.</summary>
    public static string[] Expand(string[] args)
    {
        var at = Array.FindIndex(args, a => a.StartsWith(Option + "="));
        if (at < 0)
            return args; // or it has no value, which the server reports
        var rest = args.Where((_, i) => i != at).ToList();
        if (rest.Any(a => a.StartsWith(Option + "=")))
            throw new Usage($"give {Option} once");
        return [.. rest.Take(2), .. Read(args[at][(Option.Length + 1)..]), .. rest.Skip(2)];
    }

    private static IEnumerable<string> Read(string path)
    {
        if (Yaml.Read(Text(path)) is not JsonObject given)
            throw new Usage($"{path} should hold a brain's settings, such as name: poet");
        if (given.FirstOrDefault(g => given.ContainsKey(g.Key + FileSuffix)).Key is { } twice)
            throw new Usage($"{path} has both {twice} and {twice}{FileSuffix}: use one");

        var folder = Path.GetDirectoryName(path)!;
        var options = new List<string>();
        foreach (var (key, node) in given)
        {
            if (!Keys.Contains(key))
                throw new Usage($"{path} has an unknown key '{key}': use {string.Join(", ", Keys)}");
            if (key == "shared" && node is JsonArray names && names.All(n => n is JsonValue))
            {
                options.Add($"--shared={string.Join(' ', names)}");
                continue;
            }
            if (node is JsonObject or JsonArray)
                throw new Usage($"{path}: {key} should be text");
            var value = node?.ToString() ?? "";
            options.Add(key switch
            {
                _ when key.EndsWith(FileSuffix) => value == ""
                    ? throw new Usage($"{path}: {key} needs a path")
                    : $"--{key[..^FileSuffix.Length]}={Text(Path.GetFullPath(value, folder))}",
                "dir" or "output" when value != "" => $"--{key}={Path.GetFullPath(value, folder)}",
                _ => $"--{key}={value}",
            });
        }
        return options;
    }

    private static string Text(string path)
    {
        try
        {
            return File.ReadAllText(path);
        }
        catch (Exception problem) when (problem is IOException or UnauthorizedAccessException)
        {
            throw new Usage($"can't read {path}: {problem.Message}");
        }
    }
}
