using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;

namespace UnityMcp.Control;

/// <summary>
/// Debug control server. Serves a localhost-only HTTP API from inside the game so a tool (the TOTS_McpBridge
/// MCP server, or curl) can read the game's state, load a save, move the player and take screenshots.
/// Nothing is reachable from other machines: the listener binds to 127.0.0.1 only.
/// </summary>
[BepInPlugin(PLUGIN_GUID, PLUGIN_NAME, PLUGIN_VERSION)]
public class ControlPlugin : BaseUnityPlugin
{
    public const string PLUGIN_GUID = "TOTS.Control";
    // Also the BepInEx log source: read_log filters on "TOTS_Control"
    public const string PLUGIN_NAME = "TOTS_Control";
    // Generated at build time from <Version> in TOTS_Control.csproj (BepInEx.PluginInfoProps)
    public const string PLUGIN_VERSION = TOTS_Control.PluginInfo.PLUGIN_VERSION;

    internal static ManualLogSource Log;

    private ConfigEntry<bool> m_Enabled;
    private ConfigEntry<int> m_Port;
    private ConfigEntry<bool> m_RunInBackground;

    private HttpServer m_Server;

    private void Awake()
    {
        Log = Logger;

        m_Enabled = Config.Bind("Server", "Enabled", true, "Serve the control API on localhost.");
        m_Port = Config.Bind("Server", "Port", 8765,
            "First port to try. If it is taken (a second game instance), the next nine are tried in turn. " +
            "The environment variable TOTS_CONTROL_PORT overrides this.");
        m_RunInBackground = Config.Bind("Server", "Run In Background", true,
            "Keep the game updating when its window is not focused, so it can be driven while you use other windows.");

        if (!m_Enabled.Value)
        {
            Log.LogInfo("Control server disabled in config");
            return;
        }

        if (m_RunInBackground.Value)
        {
            Application.runInBackground = true;
        }

        Harmony.CreateAndPatchAll(typeof(ControlPlugin).Assembly, PLUGIN_GUID);

        // Own object, not the BepInEx manager object: some games destroy that one after the chainloader runs.
        GameObject host = new GameObject("TOTS_Control");
        host.hideFlags = HideFlags.HideAndDontSave;
        DontDestroyOnLoad(host);
        MainThread mainThread = host.AddComponent<MainThread>();
        host.AddComponent<Autopilot>();
        host.AddComponent<Approach>();
        host.AddComponent<VirtualGamepad>(); // Api.Register reads VirtualGamepad.Instance
        host.AddComponent<QuestWatch>();
        host.AddComponent<InventoryWatch>();
        host.AddComponent<CookJob>(); // Api.Register reads CookJob.Instance
        host.AddComponent<DayWatch>();
        host.AddComponent<SleepJob>(); // Api.Register reads SleepJob.Instance
        host.AddComponent<FishingWatch>();
        host.AddComponent<FishJob>(); // Api.Register reads FishJob.Instance
        host.AddComponent<ForageWatch>();
        host.AddComponent<GatherJob>(); // Api.Register reads GatherJob.Instance
        host.AddComponent<StorySkipJob>(); // Api.Register reads StorySkipJob.Instance
        host.AddComponent<CutsceneWatch>();
        host.AddComponent<MailEvents>();
        host.AddComponent<DecorateWatch>();
        host.AddComponent<GardenJob>(); // Api.Register reads GardenJob.Instance lazily
        host.AddComponent<ShopJob>();
        host.AddComponent<DecorateJob>(); // Api.Register reads DecorateJob.Instance lazily
        host.AddComponent<SharedMealJob>();
        host.AddComponent<ModTools>(); // CoreRoutes.Register reads ModTools.Instance: other plugins' tools

        Router router = new Router();
        CoreRoutes.Register(router, mainThread, PLUGIN_NAME, PLUGIN_VERSION); // the core's routes (UNITY_BUILD_MCP main)
        Api.Register(router, mainThread);

        int port = m_Port.Value;
        string env = System.Environment.GetEnvironmentVariable("TOTS_CONTROL_PORT");
        if (!string.IsNullOrEmpty(env) && int.TryParse(env, out int envPort))
        {
            port = envPort;
        }

        m_Server = new HttpServer(router, mainThread);
        int bound = m_Server.Start(port, 10);
        if (bound > 0)
        {
            Log.LogInfo($"Control server listening on http://127.0.0.1:{bound}/");
        }
        else
        {
            Log.LogError($"Control server could not bind any port in {port}..{port + 9}");
        }
    }

    private void OnApplicationQuit()
    {
        m_Server?.Stop();
    }
}
