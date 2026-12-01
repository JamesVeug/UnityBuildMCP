using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace UnityMcp.Bridge;

/// <summary>
/// A stdio MCP server (newline-delimited JSON-RPC 2.0). Only the parts of the protocol Claude Code uses for
/// tools are implemented: initialize, ping, tools/list, tools/call, and the notifications/tools/list_changed this
/// server sends when mods' tools appear or go. Anything written to stdout must be a protocol message, so
/// diagnostics go to stderr.
/// </summary>
public static class Program
{
    // The game's name for its MCP server, and what it tells the client, come from its branch (GameInfo)
    private static string ServerName => GameInfo.ServerName;
    private const string ServerVersion = "0.1.0";
    private static readonly string[] SupportedProtocolVersions = ["2025-06-18", "2025-03-26", "2024-11-05"];

    private static string Instructions => GameInfo.Instructions;

    private static readonly SemaphoreSlim StdoutLock = new(1, 1);

    public static async Task Main()
    {
        Console.InputEncoding = new UTF8Encoding(false);
        Stream stdout = Console.OpenStandardOutput();
        using StreamReader stdin = new(Console.OpenStandardInput(), new UTF8Encoding(false));

        Game game = new();
        Tools tools = new(game);
        List<Task> pending = new();

        // Mods' tools come and go with the game: once the client is initialized, watch GET /mods and tell it when they change
        using CancellationTokenSource stop = new();
        Task? poll = null;
        void StartPolling()
        {
            poll ??= tools.Mods.Poll(TimeSpan.FromSeconds(5), () => Send(stdout, new JsonObject
            {
                ["jsonrpc"] = "2.0",
                ["method"] = "notifications/tools/list_changed",
            }), stop.Token);
        }

        string? line;
        while ((line = await stdin.ReadLineAsync()) != null)
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            JsonNode? message;
            try
            {
                message = JsonNode.Parse(line);
            }
            catch (JsonException e)
            {
                await Send(stdout, Error(null, -32700, "parse error: " + e.Message));
                continue;
            }

            if (message is not JsonObject request)
            {
                continue;
            }

            if (request["method"]?.GetValue<string>() == "notifications/initialized")
            {
                StartPolling();
                continue;
            }

            // Tool calls can take minutes (walking, loading); run each request on its own so ping still answers
            Task task = Task.Run(async () =>
            {
                JsonObject? response = await Handle(request, tools);
                if (response != null)
                {
                    await Send(stdout, response);
                }
            });

            lock (pending)
            {
                pending.RemoveAll(t => t.IsCompleted);
                pending.Add(task);
            }
        }

        // stdin closed: let requests already in flight answer before exiting
        Task[] remaining;
        lock (pending)
        {
            remaining = pending.ToArray();
        }

        await Task.WhenAll(remaining);
        stop.Cancel();
        if (poll != null)
        {
            await poll;
        }
    }

    private static async Task<JsonObject?> Handle(JsonObject request, Tools tools)
    {
        JsonNode? id = request["id"]?.DeepClone();
        string method = request["method"]?.GetValue<string>() ?? "";
        bool isNotification = id == null;

        try
        {
            switch (method)
            {
                case "initialize":
                {
                    string requested = request["params"]?["protocolVersion"]?.GetValue<string>() ?? SupportedProtocolVersions[0];
                    string version = SupportedProtocolVersions.Contains(requested) ? requested : SupportedProtocolVersions[0];
                    return Result(id, new JsonObject
                    {
                        ["protocolVersion"] = version,
                        // listChanged: mods' tools appear when the game starts and go when it quits (ModTools)
                        ["capabilities"] = new JsonObject { ["tools"] = new JsonObject { ["listChanged"] = true } },
                        ["serverInfo"] = new JsonObject { ["name"] = ServerName, ["version"] = ServerVersion },
                        ["instructions"] = Instructions,
                    });
                }
                case "ping":
                    return Result(id, new JsonObject());
                case "tools/list":
                    return Result(id, new JsonObject { ["tools"] = await tools.List() });
                case "tools/call":
                {
                    string name = request["params"]?["name"]?.GetValue<string>() ?? "";
                    JsonObject args = request["params"]?["arguments"] as JsonObject ?? new JsonObject();
                    return Result(id, await tools.Call(name, args));
                }
                default:
                    return isNotification ? null : Error(id, -32601, $"method not found: {method}");
            }
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"[{ServerName}-mcp] {method} failed: {e}");
            return isNotification ? null : Error(id, -32603, e.Message);
        }
    }

    private static JsonObject Result(JsonNode? id, JsonNode result) => new()
    {
        ["jsonrpc"] = "2.0",
        ["id"] = id,
        ["result"] = result,
    };

    private static JsonObject Error(JsonNode? id, int code, string message) => new()
    {
        ["jsonrpc"] = "2.0",
        ["id"] = id,
        ["error"] = new JsonObject { ["code"] = code, ["message"] = message },
    };

    private static async Task Send(Stream stdout, JsonObject message)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(message.ToJsonString() + "\n");
        await StdoutLock.WaitAsync();
        try
        {
            await stdout.WriteAsync(bytes);
            await stdout.FlushAsync();
        }
        finally
        {
            StdoutLock.Release();
        }
    }
}
