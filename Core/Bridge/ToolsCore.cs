using System.Text.Json.Nodes;

namespace UnityMcp.Bridge;

/// <summary>
/// The core's half of <c>Tools</c>, the same for every game: the tool list and its dispatch (mods' tools included), the helpers
/// a game's tools are written with (<c>Add</c>, <c>Prop</c>, <c>Get</c>, <c>Post</c>, <c>Pick</c>...), and the implementations of
/// the generic tools a game registers (<c>Status</c>, <c>Quit</c>, <c>SelectInstance</c>, <c>ReadLog</c>, <c>Screenshot</c>,
/// <c>ModList</c>, <c>ModCall</c>, <c>Raw</c>). A game branch's constructor sets <c>m_Game</c> and <c>Mods</c>, adds its
/// tools and ends with <c>AddCoreTools()</c> (README, The seams a game supplies).
/// </summary>
public sealed partial class Tools
{
    private sealed record Tool(string Name, string Description, JsonObject Schema, Func<JsonObject, Task<JsonObject>> Run);

    private sealed record Prop(string Name, string Type, string Description, bool Required = false, string[]? Enum = null, string ItemType = "string");

    private readonly Game m_Game;

    private readonly Dictionary<string, Tool> m_Tools = new();

    /// <summary>The tools mods register with the control plugin. Program polls it and tells the client when the set changes.</summary>
    public ModTools Mods { get; }

    /// <summary>The built-in tools, then the mods' tools (fetched fresh; a mod tool named like a built-in one is left out, mod_call reaches it).</summary>
    public async Task<JsonArray> List()
    {
        JsonArray list = new();
        foreach (Tool tool in m_Tools.Values)
        {
            list.Add(new JsonObject
            {
                ["name"] = tool.Name,
                ["description"] = tool.Description,
                ["inputSchema"] = tool.Schema.DeepClone(),
            });
        }

        await Mods.Refresh(TimeSpan.FromSeconds(2));
        foreach (ModTools.Tool tool in Mods.TakeForListing().Values.Where(t => !m_Tools.ContainsKey(t.Name)).OrderBy(t => t.Name, StringComparer.Ordinal))
        {
            JsonObject entry = new()
            {
                ["name"] = tool.Name,
                ["description"] = $"[{tool.Plugin} mod] {tool.Description}",
                ["inputSchema"] = tool.InputSchema.DeepClone(),
            };
            if (tool.ReadOnly)
            {
                entry["annotations"] = new JsonObject { ["readOnlyHint"] = true };
            }

            list.Add(entry);
        }

        return list;
    }

    public async Task<JsonObject> Call(string name, JsonObject args)
    {
        Func<JsonObject, Task<JsonObject>> run;
        if (m_Tools.TryGetValue(name, out Tool? tool))
        {
            run = tool.Run;
        }
        else if (await FindModTool(name) is { } modTool)
        {
            run = a => CallModTool(modTool, a);
        }
        else
        {
            return Error($"unknown tool '{name}'" + (Mods.Current.Count == 0 ? ". Mods' tools exist only while the game runs with those mods." : ""));
        }

        try
        {
            return await run(args);
        }
        catch (ToolException e)
        {
            return Error(e.Message);
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"[{GameInfo.ServerName}-mcp] {name} failed: {e}");
            return Error($"{e.GetType().Name}: {e.Message}");
        }
    }

    private async Task<JsonObject> Quit(JsonObject args)
    {
        bool force = Bool(args, "force", false);
        int instance = Target(args);
        string name = InstanceName(instance);
        System.Diagnostics.Process[] processes = m_Game.ProcessesOf(instance);
        if (processes.Length == 0)
        {
            return Text($"{Capital(name)} is not running.{StillRunning()}");
        }

        foreach (System.Diagnostics.Process process in processes)
        {
            try
            {
                _ = process.Handle; // keep a handle from now, so the exit code can be read after it exits
            }
            catch (Exception)
            {
                // gone already
            }
        }

        string pids = string.Join(", ", processes.Select(p => p.Id));
        bool asked = false;
        try
        {
            asked = (await m_Game.Call(instance, "POST", "/game/quit")).Ok;
        }
        catch (GameUnreachableException)
        {
            // fall through to force
        }

        if (asked && await WaitFor(() => Task.FromResult(processes.All(Exited)), DateTime.UtcNow.AddSeconds(20)))
        {
            return Text($"{Capital(name)} quit (pid {pids}{ExitCodes(processes)}).{StillRunning()}");
        }

        if (!force)
        {
            return Error((asked
                ? $"Asked {name} to quit, but pid {pids} is still running after 20 s. Use force to kill it."
                : $"{Capital(name)}'s control server did not answer. Use force to kill pid {pids}.") + StillRunning());
        }

        int killed = m_Game.Kill(instance);
        return Text($"Killed {killed} process(es) of {name} (pid {pids}).{StillRunning()}");
    }

    private static bool Exited(System.Diagnostics.Process process)
    {
        try
        {
            return process.HasExited;
        }
        catch (Exception)
        {
            return true;
        }
    }

    private static string ExitCodes(System.Diagnostics.Process[] processes)
    {
        List<string> codes = new();
        foreach (System.Diagnostics.Process process in processes)
        {
            try
            {
                codes.Add(process.ExitCode.ToString());
            }
            catch (Exception)
            {
                // no handle from before it exited
            }
        }

        return codes.Count > 0 ? ", exit code " + string.Join(", ", codes) : "";
    }

    /// <summary>" Still running: instance 1 (pid 123)." or " No other copy of the game is running."</summary>
    private string StillRunning()
    {
        List<string> running = m_Game.ProcessesWithInstance()
            .GroupBy(p => p.Instance)
            .OrderBy(g => g.Key)
            .Select(g => $"instance {g.Key} (port {m_Game.PortOf(g.Key)}, pid {string.Join(", ", g.Select(p => p.Process.Id))})")
            .ToList();
        return running.Count > 0 ? " Still running: " + string.Join("; ", running) + "." : " No copy of the game is running now.";
    }

    private string Pids(int instance) => string.Join(", ", m_Game.ProcessesOf(instance).Select(p => p.Id));

    private static string InstanceName(int instance) => instance == 1 ? "the game (instance 1)" : $"instance {instance}";

    private static string Capital(string text) => text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];

    /// <summary>The instance a call names (instance, or port), else the selected one.</summary>
    private int Target(JsonObject args)
    {
        if (args["instance"] != null)
        {
            int instance = (int)Num(args, "instance", 0);
            return instance >= 1 ? instance : throw new ToolException("instance: give 1, 2, ...");
        }

        return args["port"] != null ? m_Game.InstanceOfPort((int)Num(args, "port", 0)) : m_Game.Selected;
    }

    private async Task<JsonObject> Status(JsonObject args)
    {
        int instance = Target(args);
        JsonArray instances = new();
        Dictionary<int, List<int>> pids = m_Game.ProcessesWithInstance()
            .GroupBy(p => p.Instance)
            .ToDictionary(g => g.Key, g => g.Select(p => p.Process.Id).ToList());
        foreach (int n in m_Game.KnownInstances())
        {
            List<int> ids = pids.GetValueOrDefault(n) ?? [];
            instances.Add(new JsonObject
            {
                ["instance"] = n,
                ["port"] = m_Game.PortOf(n),
                ["selected"] = n == m_Game.Selected,
                ["running"] = ids.Count > 0,
                ["pids"] = new JsonArray(ids.Select(id => (JsonNode)id).ToArray()),
                ["serverUp"] = ids.Count > 0 && await m_Game.IsServerUp(n),
                ["log"] = m_Game.LogPath(n),
            });
        }

        JsonObject result = new()
        {
            ["instance"] = instance,
            ["processRunning"] = pids.ContainsKey(instance),
            ["controlServer"] = m_Game.UrlOf(instance),
            ["instances"] = instances,
        };

        try
        {
            result["state"] = await m_Game.Json(instance, "GET", "/state");
        }
        catch (ToolException e)
        {
            result["state"] = null;
            result["error"] = e.Message;
        }

        return Json(result);
    }

    private Task<JsonObject> SelectInstance(JsonObject args)
    {
        if (args["instance"] == null && args["port"] == null)
        {
            throw new ToolException("give instance (1, 2, ...) or port");
        }

        int instance = Target(args);
        m_Game.Selected = instance;
        string pids = Pids(instance);
        return Task.FromResult(Text($"Now talking to {InstanceName(instance)} at {m_Game.BaseUrl} " +
                                    (pids.Length > 0 ? $"(pid {pids})." : "(not running: game_launch or game_quickstart starts it).")));
    }

    private Task<JsonObject> ReadLog(JsonObject args)
    {
        return Task.FromResult(Text(m_Game.ReadLog(Target(args), (int)Num(args, "lines", 80), Str(args, "filter"))));
    }

    private async Task<JsonObject> Screenshot(JsonObject args)
    {
        string format = Str(args, "format") ?? "jpg";
        string query = Query(Pick(args, "maxWidth", "format", "quality"));
        Game.Reply reply = await m_Game.Call("GET", "/screenshot" + query);
        if (!reply.Ok)
        {
            return Error($"screenshot failed: {reply.Status} {Game.ErrorText(reply)}");
        }

        string folder = Path.Combine(Path.GetTempPath(), $"{GameInfo.ServerName}-screenshots");
        Directory.CreateDirectory(folder);
        string file = Path.Combine(folder, $"{GameInfo.ServerName}-{DateTime.Now:yyyyMMdd-HHmmss-fff}.{(format == "png" ? "png" : "jpg")}");
        await File.WriteAllBytesAsync(file, reply.Body);

        return new JsonObject
        {
            ["content"] = new JsonArray
            {
                new JsonObject { ["type"] = "image", ["data"] = Convert.ToBase64String(reply.Body), ["mimeType"] = reply.ContentType },
                new JsonObject { ["type"] = "text", ["text"] = $"Saved to {file}" },
            },
        };
    }

    /// <summary>
    /// Two copies at once: a game built with Unity's Force Single Instance refuses a second copy while one holds its mutex, so
    /// every copy that runs is asked to close its own (the plugin's POST /game/single_instance/release) before another starts.
    /// A game's launch tool calls it. Says what it did.
    /// </summary>
    private async Task<List<string>> ReleaseSingleInstance(int starting)
    {
        List<string> steps = new();
        foreach (int other in m_Game.KnownInstances())
        {
            if (other == starting || !m_Game.IsInstanceRunning(other))
            {
                continue;
            }

            try
            {
                JsonNode? reply = await m_Game.Json(other, "POST", "/game/single_instance/release");
                bool released = reply?["released"]?.GetValue<bool>() ?? false;
                steps.Add(released
                    ? $"{InstanceName(other)} closed its single-instance mutex, so this copy can start beside it"
                    : $"{InstanceName(other)} holds no single-instance mutex (closed before)");
            }
            catch (Exception e)
            {
                steps.Add($"{InstanceName(other)} runs and could not be asked to allow another copy ({e.Message}): the game may refuse to start");
            }
        }

        return steps;
    }

    private async Task<ModTools.Tool?> FindModTool(string name)
    {
        if (Mods.Current.TryGetValue(name, out ModTools.Tool? tool))
        {
            return tool;
        }

        await Mods.Refresh(TimeSpan.FromSeconds(3)); // the game may have started since the last look
        return Mods.Current.GetValueOrDefault(name);
    }

    private async Task<JsonObject> CallModTool(ModTools.Tool tool, JsonObject args, int? instance = null)
    {
        Game.Reply reply = await m_Game.Call(instance ?? m_Game.Selected, "POST", tool.Route, args);
        if (!reply.Ok)
        {
            return Error($"{tool.Name} -> {reply.Status}: {Game.ErrorText(reply)}");
        }

        return Json(reply.Json);
    }

    private async Task<JsonObject> ModList(JsonObject args)
    {
        await Mods.Refresh(TimeSpan.FromSeconds(3));
        if (Mods.Listing == null)
        {
            return Text(m_Game.IsRunning
                ? $"No mod tools: the control server does not answer GET /mods (still starting, or a {GameInfo.ControlName} from before mod tools)."
                : "No mod tools: the game is not running (they are registered by mods inside the game).");
        }

        return Json(Mods.Listing);
    }

    private async Task<JsonObject> ModCall(JsonObject args)
    {
        string name = Str(args, "tool") ?? throw new ToolException("missing 'tool'");
        if (await FindModTool(name) is not { } tool)
        {
            string known = string.Join(", ", Mods.Current.Keys.OrderBy(k => k, StringComparer.Ordinal));
            return Error($"no mod tool '{name}'. " + (known.Length > 0 ? $"Registered: {known}." : "None are registered (is the game running?)."));
        }

        return await CallModTool(tool, args["args"] as JsonObject ?? new JsonObject(), Target(args));
    }

    private async Task<JsonObject> Raw(JsonObject args)
    {
        string method = (Str(args, "method") ?? "GET").ToUpperInvariant();
        string path = Str(args, "path") ?? "/";
        JsonObject? body = args["body"] as JsonObject;
        int instance = Target(args);

        Game.Reply reply = method == "GET"
            ? await m_Game.Call(instance, "GET", path + Query(body))
            : await m_Game.Call(instance, method, path, body);

        if (reply.ContentType.StartsWith("image/"))
        {
            return new JsonObject
            {
                ["content"] = new JsonArray { new JsonObject { ["type"] = "image", ["data"] = Convert.ToBase64String(reply.Body), ["mimeType"] = reply.ContentType } },
                ["isError"] = !reply.Ok,
            };
        }

        JsonObject result = Text($"{reply.Status}\n{reply.Text}");
        result["isError"] = !reply.Ok;
        return result;
    }

    private async Task<JsonObject> GetOn(int instance, string path, JsonObject? query = null) => Json(await m_Game.Json(instance, "GET", path + Query(query)));

    private void Add(string name, string description, Func<JsonObject, Task<JsonObject>> run, params Prop[] props)
    {
        JsonObject properties = new();
        JsonArray required = new();
        foreach (Prop prop in props)
        {
            JsonObject schema = new() { ["type"] = prop.Type, ["description"] = prop.Description };
            if (prop.Type == "array")
            {
                schema["items"] = new JsonObject { ["type"] = prop.ItemType };
            }
            if (prop.Enum != null)
            {
                schema["enum"] = new JsonArray(prop.Enum.Select(e => (JsonNode)e!).ToArray());
            }

            properties[prop.Name] = schema;
            if (prop.Required)
            {
                required.Add(prop.Name);
            }
        }

        JsonObject inputSchema = new() { ["type"] = "object", ["properties"] = properties };
        if (required.Count > 0)
        {
            inputSchema["required"] = required;
        }

        m_Tools[name] = new Tool(name, description, inputSchema, run);
    }

    private async Task<JsonObject> Get(string path, JsonObject? query = null) => Json(await m_Game.Json("GET", path + Query(query)));

    private async Task<JsonObject> Post(string path, JsonObject? body = null) => Json(await m_Game.Json("POST", path, body ?? new JsonObject()));

    private static string Query(JsonObject? values)
    {
        if (values == null || values.Count == 0)
        {
            return "";
        }

        return "?" + string.Join("&", values
            .Where(p => p.Value != null)
            .Select(p => Uri.EscapeDataString(p.Key) + "=" + Uri.EscapeDataString(p.Value is JsonValue v && v.TryGetValue(out string? s) ? s : p.Value!.ToJsonString())));
    }

    private static JsonObject Pick(JsonObject args, params string[] keys)
    {
        JsonObject picked = new();
        foreach (string key in keys)
        {
            if (args[key] != null)
            {
                picked[key] = args[key]!.DeepClone();
            }
        }

        return picked;
    }

    private static List<string>? Strings(JsonObject args, string key) =>
        args[key] is JsonArray array ? array.Select(n => n?.ToString() ?? "").Where(s => s.Length > 0).ToList() : null;

    private static string? Str(JsonObject args, string key) =>
        args[key] is JsonValue v ? (v.TryGetValue(out string? s) ? s : v.ToJsonString()) : null;

    private static bool Bool(JsonObject args, string key, bool fallback) =>
        args[key] is JsonValue v ? (v.TryGetValue(out bool b) ? b : v.TryGetValue(out string? s) && bool.TryParse(s, out b) ? b : fallback) : fallback;

    private static double Num(JsonObject args, string key, double fallback) =>
        args[key] is JsonValue v ? (v.TryGetValue(out double d) ? d : v.TryGetValue(out string? s) && double.TryParse(s, System.Globalization.CultureInfo.InvariantCulture, out d) ? d : fallback) : fallback;

    private static async Task<bool> WaitFor(Func<Task<bool>> condition, DateTime deadline, int pollMilliseconds = 500)
    {
        while (true)
        {
            try
            {
                if (await condition())
                {
                    return true;
                }
            }
            catch (GameUnreachableException)
            {
                // the server may still be starting, or restarting with the game
            }

            if (DateTime.UtcNow >= deadline)
            {
                return false;
            }

            await Task.Delay(pollMilliseconds);
        }
    }

    private static string Steps(List<string> steps, string failure) =>
        (steps.Count > 0 ? "Steps: " + string.Join("; ", steps) + ". " : "") + failure;

    private static JsonObject Text(string text) => new()
    {
        ["content"] = new JsonArray { new JsonObject { ["type"] = "text", ["text"] = text } },
    };

    /// <summary>Indented, with quotes and other scripts' letters as they are: the reader is a model, not a web page.</summary>
    private static readonly System.Text.Json.JsonSerializerOptions s_Readable = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static JsonObject Json(JsonNode? value) => Text(value?.ToJsonString(s_Readable) ?? "null");

    private static JsonObject Error(string message)
    {
        JsonObject result = Text(message);
        result["isError"] = true;
        return result;
    }
}
