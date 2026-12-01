using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using BepInEx;
using BepInEx.Bootstrap;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace UnityMcp.Control;

/// <summary>
/// Tools that other BepInEx plugins add to the control API, so an agent can drive their features too.
/// Each is served at <c>/mods/{mod}/{tool}</c> and listed by <c>GET /mods</c>, from which the MCP bridge makes tools.
/// <para>
/// The convention uses BCL types only, so a mod needs no reference to this plugin, builds without it and runs without it.
/// Its plugin class (the <see cref="BaseUnityPlugin"/>) declares a method, any visibility, static or instance:
/// <code>void RegisterControlTools(Action&lt;IDictionary&lt;string, object&gt;&gt; addTool)</code>
/// This class finds it through the BepInEx chainloader and calls it once, on the main thread, after the plugin has loaded.
/// The method calls <c>addTool</c> once per tool with these keys:
/// </para>
/// <list type="bullet">
/// <item><c>name</c>: string, required. Lower case, digits and '_'. The agent sees <c>{mod}_{name}</c>, where {mod} is the plugin's name in lower case.</item>
/// <item><c>description</c>: string, required. What the agent reads to decide when to call it.</item>
/// <item><c>handler</c>: <c>Func&lt;string, string&gt;</c> or <c>Func&lt;string, Task&lt;string&gt;&gt;</c>, required. Called on Unity's main thread
/// with the arguments as a JSON object; returns JSON. Throw <see cref="ArgumentException"/> for bad arguments (400) or
/// <see cref="InvalidOperationException"/> when it cannot be done now (409); anything else is a 500 with the exception logged.
/// A task must finish within 30 s (the server's limit for every request).</item>
/// <item><c>inputSchema</c>: string, optional. The JSON Schema of the arguments, an object schema. Default: no arguments.</item>
/// <item><c>readOnly</c>: bool, optional. The tool changes nothing: it is also served on GET, and the bridge marks it read-only.</item>
/// </list>
/// </summary>
internal sealed class ModTools : MonoBehaviour
{
    public const string RegisterMethodName = "RegisterControlTools";
    public const string RoutePrefix = "/mods/";

    public static ModTools Instance { get; private set; }

    private sealed class Mod
    {
        public string Slug;
        public string Guid;
        public string Name;
        public string Version;
        public List<Tool> Tools = new();
        public List<string> Problems = new();
    }

    private sealed class Tool
    {
        public Mod Mod;
        public string Name;
        public string FullName;
        public string Route;
        public string Description;
        public JObject InputSchema;
        public bool ReadOnly;
        public Func<string, string> Sync;
        public Func<string, Task<string>> Async;
    }

    /// <summary>What the HTTP threads read. Replaced whole, never changed, so it needs no lock.</summary>
    private sealed class Snapshot
    {
        public List<Mod> Mods = new();
        public Dictionary<string, Tool> ByRoute = new(StringComparer.OrdinalIgnoreCase);
        public int Generation;
    }

    private static readonly Regex ToolName = new("^[a-z][a-z0-9_]{0,39}$");
    private static readonly string[] KnownKeys = ["name", "description", "handler", "inputSchema", "readOnly"];

    private volatile Snapshot m_Snapshot = new();

    // Main thread only
    private readonly List<Mod> m_Mods = new();
    private readonly HashSet<string> m_Scanned = new();
    private float m_NextScan;

    private void Awake()
    {
        Instance = this;
    }

    private void Start()
    {
        // Start runs after the chainloader has created every plugin (they are all added in one frame)
        Scan();
    }

    private void Update()
    {
        // Plugins loaded later (rare) are picked up within a couple of seconds
        if (Time.realtimeSinceStartup >= m_NextScan)
        {
            m_NextScan = Time.realtimeSinceStartup + 2f;
            Scan();
        }
    }

    /// <summary>Calls the registration method of every plugin loaded since the last scan. Main thread.</summary>
    public void Scan()
    {
        bool changed = false;
        foreach (BepInEx.PluginInfo info in Chainloader.PluginInfos.Values.ToList())
        {
            string guid = info?.Metadata?.GUID;
            if (guid == null || info.Instance == null || m_Scanned.Contains(guid))
            {
                continue; // a plugin that failed to load keeps a null Instance: looked at again next time, cheaply
            }

            m_Scanned.Add(guid);
            Type type = info.Instance.GetType();
            MethodInfo[] candidates = type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static)
                .Where(m => m.Name == RegisterMethodName).ToArray();
            if (candidates.Length == 0)
            {
                continue;
            }

            m_Mods.Add(Register(info, candidates));
            changed = true;
        }

        if (changed)
        {
            Snapshot snapshot = new() { Mods = m_Mods.ToList(), Generation = m_Snapshot.Generation + 1 };
            foreach (Tool tool in m_Mods.SelectMany(m => m.Tools))
            {
                snapshot.ByRoute[tool.Route] = tool;
            }

            m_Snapshot = snapshot;
        }
    }

    private Mod Register(BepInEx.PluginInfo info, MethodInfo[] candidates)
    {
        Mod mod = new()
        {
            Guid = info.Metadata.GUID,
            Name = info.Metadata.Name,
            Version = info.Metadata.Version?.ToString(),
            Slug = UniqueSlug(info.Metadata.Name, info.Metadata.GUID),
        };

        MethodInfo method = candidates.FirstOrDefault(m =>
        {
            ParameterInfo[] parameters = m.GetParameters();
            return parameters.Length == 1 && parameters[0].ParameterType == typeof(Action<IDictionary<string, object>>);
        });
        if (method == null)
        {
            mod.Problems.Add($"{RegisterMethodName} has the wrong parameters: expected one Action<IDictionary<string, object>>");
            ControlPlugin.Log.LogWarning($"Mod tools: {mod.Name}: {mod.Problems[0]}");
            return mod;
        }

        List<Tool> tools = new();
        bool open = true;
        void AddTool(IDictionary<string, object> descriptor)
        {
            if (!open)
            {
                throw new InvalidOperationException($"add tools from inside {RegisterMethodName}; it is called once");
            }

            try
            {
                Tool tool = Validate(mod, descriptor, tools);
                tools.Add(tool);
            }
            catch (ArgumentException e)
            {
                mod.Problems.Add(e.Message);
            }
        }

        try
        {
            method.Invoke(method.IsStatic ? null : info.Instance, [(Action<IDictionary<string, object>>)AddTool]);
        }
        catch (Exception e)
        {
            Exception inner = e is TargetInvocationException { InnerException: not null } ? e.InnerException : e;
            mod.Problems.Add($"{RegisterMethodName} threw {inner.GetType().Name}: {inner.Message}; none of its tools were added");
            ControlPlugin.Log.LogError($"Mod tools: {mod.Name}.{RegisterMethodName} threw: {inner}");
            tools.Clear();
        }
        finally
        {
            open = false;
        }

        mod.Tools = tools;
        ControlPlugin.Log.LogInfo($"Mod tools: {mod.Name} {mod.Version} added {tools.Count} under {RoutePrefix}{mod.Slug}/: {string.Join(", ", tools.Select(t => t.Name))}");
        foreach (string problem in mod.Problems)
        {
            ControlPlugin.Log.LogWarning($"Mod tools: {mod.Name}: {problem}");
        }

        return mod;
    }

    private static Tool Validate(Mod mod, IDictionary<string, object> descriptor, List<Tool> added)
    {
        if (descriptor == null)
        {
            throw new ArgumentException("a tool descriptor was null");
        }

        string name = descriptor.TryGetValue("name", out object n) ? n as string : null;
        if (name == null || !ToolName.IsMatch(name))
        {
            throw new ArgumentException($"tool name '{name}' must be 1-40 characters of a-z, 0-9 and '_', starting with a letter");
        }

        string label = $"tool '{name}'";
        if (added.Any(t => t.Name == name))
        {
            throw new ArgumentException($"{label} was added twice");
        }

        string fullName = mod.Slug + "_" + name;
        if (fullName.Length > 64)
        {
            throw new ArgumentException($"{label}: '{fullName}' is longer than 64 characters (MCP's limit for a tool name)");
        }

        string description = descriptor.TryGetValue("description", out object d) ? d as string : null;
        if (string.IsNullOrWhiteSpace(description))
        {
            throw new ArgumentException($"{label} has no description");
        }

        Tool tool = new()
        {
            Mod = mod,
            Name = name,
            FullName = fullName,
            Route = RoutePrefix + mod.Slug + "/" + name,
            Description = description.Trim(),
        };

        descriptor.TryGetValue("handler", out object handler);
        switch (handler)
        {
            case Func<string, string> sync:
                tool.Sync = sync;
                break;
            case Func<string, Task<string>> async:
                tool.Async = async;
                break;
            default:
                throw new ArgumentException($"{label}: 'handler' must be a Func<string, string> or Func<string, Task<string>>, not {handler?.GetType().Name ?? "missing"}");
        }

        object schema = descriptor.TryGetValue("inputSchema", out object s) ? s : null;
        if (schema == null)
        {
            tool.InputSchema = new JObject { ["type"] = "object", ["properties"] = new JObject() };
        }
        else if (schema is string text)
        {
            try
            {
                tool.InputSchema = JObject.Parse(text);
            }
            catch (JsonException e)
            {
                throw new ArgumentException($"{label}: 'inputSchema' is not a JSON object: {e.Message}");
            }

            tool.InputSchema["type"] ??= "object";
            tool.InputSchema["properties"] ??= new JObject();
            if ((string)tool.InputSchema["type"] != "object")
            {
                throw new ArgumentException($"{label}: 'inputSchema' must have type object");
            }
        }
        else
        {
            throw new ArgumentException($"{label}: 'inputSchema' must be a string holding JSON, not {schema.GetType().Name}");
        }

        if (descriptor.TryGetValue("readOnly", out object r) && r != null)
        {
            tool.ReadOnly = r is bool b ? b : throw new ArgumentException($"{label}: 'readOnly' must be a bool");
        }

        foreach (string key in descriptor.Keys.Where(k => !KnownKeys.Contains(k)))
        {
            mod.Problems.Add($"{label}: unknown key '{key}' ignored (known: {string.Join(", ", KnownKeys)})");
        }

        return tool;
    }

    private string UniqueSlug(string name, string guid)
    {
        string slug = Slug(name);
        if (slug.Length == 0 || m_Mods.Any(m => m.Slug == slug))
        {
            slug = Slug(guid);
        }

        string unique = slug;
        for (int i = 2; m_Mods.Any(m => m.Slug == unique); i++)
        {
            unique = slug + i;
        }

        return unique;
    }

    private static string Slug(string text) => Regex.Replace((text ?? "").ToLowerInvariant(), "[^a-z0-9]+", "_").Trim('_');

    // ---- serving ----

    /// <summary><c>GET /mods</c>. Thread-safe: reads the snapshot only, so it answers even while the main thread is busy.</summary>
    public object Describe()
    {
        Snapshot snapshot = m_Snapshot;
        return new
        {
            generation = snapshot.Generation,
            convention = $"A BepInEx plugin class declares {RegisterMethodName}(Action<IDictionary<string, object>> addTool) and adds each tool with " +
                         "name, description, handler (Func<string, string> or Func<string, Task<string>>: JSON in, JSON out), inputSchema (JSON string) and readOnly. See README 'Extending'.",
            mods = snapshot.Mods.Select(m => new
            {
                mod = m.Slug,
                plugin = m.Name,
                guid = m.Guid,
                version = m.Version,
                tools = m.Tools.Count,
                problems = m.Problems,
            }),
            tools = snapshot.Mods.SelectMany(m => m.Tools).Select(t => new
            {
                name = t.FullName,
                mod = t.Mod.Slug,
                plugin = t.Mod.Name,
                tool = t.Name,
                route = t.Route,
                methods = t.ReadOnly ? new[] { "POST", "GET" } : new[] { "POST" },
                readOnly = t.ReadOnly,
                description = t.Description,
                inputSchema = t.InputSchema,
            }),
        };
    }

    /// <summary>The <c>/mods/{mod}/{tool}</c> prefix route. Main thread.</summary>
    public void Handle(HttpRequest request, Action<HttpResponse> respond)
    {
        if (!m_Snapshot.ByRoute.TryGetValue(request.Path, out Tool tool))
        {
            Scan(); // a request that came in before the first scan
            if (!m_Snapshot.ByRoute.TryGetValue(request.Path, out tool))
            {
                respond(HttpResponse.Error(404, $"no mod tool at {request.Path}; GET /mods lists them"));
                return;
            }
        }

        if (request.Method == "GET" && !tool.ReadOnly)
        {
            respond(HttpResponse.Error(405, $"{tool.FullName} changes the game: use POST"));
            return;
        }

        string arguments = request.Json.ToString(Formatting.None);
        Invoke(tool, arguments, respond);
    }

    /// <summary>
    /// The JSON of a read-only, synchronous mod tool, for embedding in another report (GET /state).
    /// Null when no such tool is registered. Main thread; the tool's exceptions reach the caller.
    /// </summary>
    public JToken CallReadOnly(string route)
    {
        if (!m_Snapshot.ByRoute.TryGetValue(route, out Tool tool) || !tool.ReadOnly || tool.Sync == null)
        {
            return null;
        }

        string json = tool.Sync("{}");
        return json == null ? JValue.CreateNull() : JToken.Parse(json);
    }

    /// <summary>
    /// Calls a synchronous mod tool with these arguments (read-only or not) and returns its JSON, or null when no such tool is
    /// registered. Main thread; the tool's exceptions reach the caller.
    /// </summary>
    public JToken CallSync(string route, string arguments)
    {
        if (!m_Snapshot.ByRoute.TryGetValue(route, out Tool tool) || tool.Sync == null)
        {
            return null;
        }

        string json = tool.Sync(arguments ?? "{}");
        return json == null ? JValue.CreateNull() : JToken.Parse(json);
    }

    private static void Invoke(Tool tool, string arguments, Action<HttpResponse> respond)
    {
        Task<string> task;
        try
        {
            if (tool.Sync != null)
            {
                respond(Answer(tool, tool.Sync(arguments)));
                return;
            }

            task = tool.Async(arguments);
        }
        catch (Exception e)
        {
            respond(Failure(tool, e));
            return;
        }

        if (task == null)
        {
            respond(Failure(tool, new Exception("the handler returned no task")));
            return;
        }

        // respond is thread-safe; the continuation only parses the mod's JSON
        task.ContinueWith(t =>
        {
            if (t.IsFaulted)
            {
                respond(Failure(tool, t.Exception));
            }
            else if (t.IsCanceled)
            {
                respond(Failure(tool, new TaskCanceledException("the handler's task was cancelled")));
            }
            else
            {
                respond(Answer(tool, t.Result));
            }
        }, TaskScheduler.Default);
    }

    private static HttpResponse Answer(Tool tool, string json)
    {
        JToken value;
        try
        {
            value = json == null ? JValue.CreateNull() : JToken.Parse(json);
        }
        catch (JsonException e)
        {
            ControlPlugin.Log.LogError($"{tool.FullName} ({tool.Mod.Name}) returned text that is not JSON: {e.Message}");
            return HttpResponse.Json(new { error = $"{tool.FullName} returned text that is not JSON ({e.Message})", tool = tool.FullName, mod = tool.Mod.Name }, 500);
        }

        return new HttpResponse
        {
            ContentType = "application/json",
            Body = Encoding.UTF8.GetBytes(value.ToString(Formatting.Indented)),
        };
    }

    private static HttpResponse Failure(Tool tool, Exception e)
    {
        while (e is TargetInvocationException or AggregateException && e.InnerException != null)
        {
            e = e.InnerException;
        }

        int status = e switch
        {
            ArgumentException => 400,
            InvalidOperationException or NotSupportedException => 409,
            TimeoutException => 504,
            _ => 500,
        };

        if (status == 500)
        {
            ControlPlugin.Log.LogError($"{tool.FullName} ({tool.Mod.Name}) failed: {e}");
        }

        return HttpResponse.Json(new
        {
            error = e.Message,
            tool = tool.FullName,
            mod = tool.Mod.Name,
            exception = status == 500 ? e.GetType().FullName : null,
        }, status);
    }
}
