using System.Net;
using GraphQL;
using GraphQL.SystemTextJson;
using GraphQL.Transport;
using Arr;

namespace ArrServer;

/// <summary>POST /graphql: the agents and memories, read only. The server has already checked that the caller is local.</summary>
public static class GraphQl
{
    private static readonly GraphQLSerializer Serializer = new();
    private static readonly DocumentExecuter Executer = new();
    private static readonly SemaphoreSlim Making = new(1, 1);
    private static (Graph Graph, DateTime At)? made;

    /// <summary>How long a schema is used before it's made again, in case a structure has changed.</summary>
    private static readonly TimeSpan Fresh = TimeSpan.FromSeconds(5);

    /// <summary>Answers if it's the GraphQL path; false if not.</summary>
    public static async Task<bool> Handle(HttpListenerContext context)
    {
        var (request, response) = (context.Request, context.Response);
        if (request.Url!.AbsolutePath != "/graphql")
            return false;
        // Only JSON: a page on another site can't send that without asking first, and it's never answered.
        if (request.HttpMethod != "POST" || !Wire.IsJson(request))
        {
            await Wire.Send(response, 415, "text/plain", "POST a GraphQL request as application/json");
            return true;
        }
        GraphQLRequest? asked;
        try
        {
            asked = Serializer.Deserialize<GraphQLRequest>(await Wire.Read(request));
        }
        catch (Exception problem)
        {
            await Wire.Send(response, 400, "application/json", Wire.Error(problem.Message));
            return true;
        }
        if (asked?.Query is not { Length: > 0 })
        {
            await Wire.Send(response, 400, "application/json", Wire.Error("no query"));
            return true;
        }
        Graph graph;
        try
        {
            graph = await Schema();
        }
        catch (Exception problem) when (problem is IOException or Rejected)
        {
            await Wire.Send(response, 503, "application/json", Wire.Error($"can't read the memories: {problem.Message}"));
            return true;
        }
        var result = await Executer.ExecuteAsync(options =>
        {
            options.Schema = graph.Schema;
            options.Query = asked.Query;
            options.Variables = asked.Variables;
            options.OperationName = asked.OperationName;
            options.UserContext = new Dictionary<string, object?> { ["reader"] = new Graph.Reader(graph) };
            options.UnhandledExceptionDelegate = failed =>
            {
                failed.ErrorMessage = failed.OriginalException is Rejected rejected
                    ? string.Join("; ", rejected.Errors.Select(e => (string?)e["message"]))
                    : failed.OriginalException.Message;
                return Task.CompletedTask;
            };
        });
        await Wire.Send(response, 200, "application/json", Serializer.Serialize(result));
        return true;
    }

    /// <summary>The schema, made again once it's a few seconds old, so that new memories and structures show.</summary>
    private static async Task<Graph> Schema()
    {
        await Making.WaitAsync();
        try
        {
            if (made is not { } last || DateTime.UtcNow - last.At > Fresh)
                made = (await Task.Run(Graph.Make), DateTime.UtcNow);
            return made.Value.Graph;
        }
        finally
        {
            Making.Release();
        }
    }
}
