using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace UnityMcp.Bridge;

/// <summary>
/// The tools other BepInEx mods register with the game's control plugin (its <c>GET /mods</c>), turned into MCP tools while the game runs.
/// The set changes when the game starts or quits, or another instance is selected: <see cref="Poll"/> notices and says so.
/// </summary>
public sealed class ModTools(Game game)
{
    public sealed record Tool(string Name, string Plugin, string Route, string Description, JsonObject InputSchema, bool ReadOnly);

    private sealed record Set(IReadOnlyDictionary<string, Tool> Tools, string Signature, JsonNode? Listing);

    private static readonly Set Empty = new(new Dictionary<string, Tool>(), "", null);

    private volatile Set m_Set = Empty;

    // What the client was last given by tools/list (null until it asks), and the last set it was told about
    private volatile string? m_ListedSignature;
    private volatile string? m_NotifiedSignature;

    /// <summary>The tools as last fetched (empty while the game is not running).</summary>
    public IReadOnlyDictionary<string, Tool> Current => m_Set.Tools;

    /// <summary>The tools as last fetched, recorded as what the client now has (for tools/list).</summary>
    public IReadOnlyDictionary<string, Tool> TakeForListing()
    {
        Set set = m_Set;
        m_ListedSignature = set.Signature;
        m_NotifiedSignature = null;
        return set.Tools;
    }

    /// <summary>The last <c>GET /mods</c> answer, or null.</summary>
    public JsonNode? Listing => m_Set.Listing;

    /// <summary>Fetches <c>GET /mods</c>. Returns true when the set of tools changed. An unreachable game is an empty set.</summary>
    public async Task<bool> Refresh(TimeSpan timeout)
    {
        Set fresh = Empty;
        try
        {
            if (!game.IsRunning)
            {
                throw new GameUnreachableException("not running"); // skip the connect attempt, which takes ~2 s to be refused on Windows
            }

            using CancellationTokenSource cancel = new(timeout);
            Game.Reply reply = await game.Call("GET", "/mods", cancel: cancel.Token);
            if (reply.Ok && reply.Json is JsonObject listing)
            {
                fresh = Parse(listing);
            }
            else if (reply.Status != 404) // 404: a control plugin from before /mods
            {
                return false; // a passing failure: keep what we have
            }
        }
        catch (GameUnreachableException)
        {
            // the game is not running: no mod tools
        }
        catch (OperationCanceledException)
        {
            return false; // slow to answer: keep what we have
        }

        Set old = m_Set;
        m_Set = fresh;
        return old.Signature != fresh.Signature;
    }

    /// <summary>
    /// Refreshes every <paramref name="interval"/> and calls <paramref name="changed"/> once when the set differs from what the
    /// client was last given by tools/list. Nothing before the client's first tools/list: it gets the current set then. Runs until cancelled.
    /// </summary>
    public async Task Poll(TimeSpan interval, Func<Task> changed, CancellationToken cancel)
    {
        while (!cancel.IsCancellationRequested)
        {
            try
            {
                await Refresh(TimeSpan.FromSeconds(3));
                string current = m_Set.Signature;
                string? listed = m_ListedSignature;
                if (listed != null && current == listed)
                {
                    m_NotifiedSignature = null; // back to what the client has
                }
                else if (listed != null && current != m_NotifiedSignature)
                {
                    m_NotifiedSignature = current;
                    await changed();
                }
            }
            catch (Exception e)
            {
                Console.Error.WriteLine($"[{GameInfo.ServerName}-mcp] mod tool poll failed: {e.Message}");
            }

            try
            {
                await Task.Delay(interval, cancel);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    private static Set Parse(JsonObject listing)
    {
        Dictionary<string, Tool> tools = new();
        foreach (JsonNode? node in listing["tools"] as JsonArray ?? [])
        {
            if (node is not JsonObject t || t["name"]?.GetValue<string>() is not { Length: > 0 } name || t["route"]?.GetValue<string>() is not { } route)
            {
                continue;
            }

            tools[name] = new Tool(
                name,
                t["plugin"]?.GetValue<string>() ?? "?",
                route,
                t["description"]?.GetValue<string>() ?? "",
                t["inputSchema"] as JsonObject is { } schema ? (JsonObject)schema.DeepClone() : new JsonObject { ["type"] = "object", ["properties"] = new JsonObject() },
                t["readOnly"]?.GetValue<bool>() == true);
        }

        // What a client sees of a tool: when this changes, the list did
        string canonical = string.Join("\n", tools.Values.OrderBy(t => t.Name, StringComparer.Ordinal)
            .Select(t => $"{t.Name}|{t.Route}|{t.ReadOnly}|{t.Description}|{t.InputSchema.ToJsonString()}"));
        string signature = tools.Count == 0 ? "" : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));
        return new Set(tools, signature, listing);
    }
}
