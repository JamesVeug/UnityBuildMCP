using System.IO;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;

namespace UnityMcp.Control;

/// <summary>
/// Debug control server. Serves a localhost-only HTTP API from inside the game so a tool (the Inscryption_McpBridge MCP
/// server, or curl) can play Kaycee's Mod: the menu, a run's map, events and battles. Every action goes through the code a
/// player's click runs. Nothing is reachable from other machines: the listener binds to 127.0.0.1 only.
/// </summary>
[BepInPlugin(PLUGIN_GUID, PLUGIN_NAME, PLUGIN_VERSION)]
public class ControlPlugin : BaseUnityPlugin
{
    // BepInEx loads plugins in the order of their GUIDs: "a." puts this one before the mods, so the save's folder is moved
    // before any of them reads or writes (SaveIsolation)
    public const string PLUGIN_GUID = "a.inscryption.control";
    // Also the BepInEx log source: read_log filters on "Inscryption_Control"
    public const string PLUGIN_NAME = "Inscryption_Control";
    // Generated at build time from <Version> in Inscryption_Control.csproj (BepInEx.PluginInfoProps)
    public const string PLUGIN_VERSION = Inscryption_Control.PluginInfo.PLUGIN_VERSION;

    public const int DefaultPort = 8795;

    internal static ManualLogSource Log;

    private HttpServer m_Server;

    private void Awake()
    {
        Log = Logger;
        JsonWithoutEmit.Apply();

        ConfigEntry<bool> enabled = Config.Bind("Server", "Enabled", true, "Serve the control API on localhost.");
        ConfigEntry<int> port = Config.Bind("Server", "Port", DefaultPort,
            "First port to try. If it is taken (a second game instance), the next nine are tried in turn. " +
            "The environment variable INSCRYPTION_CONTROL_PORT overrides this.");
        ConfigEntry<bool> runInBackground = Config.Bind("Server", "Run In Background", true,
            "Keep the game updating when its window is not focused, so it can be driven while you use other windows.");
        ConfigEntry<string> saveFolder = Config.Bind("Save", "Folder", "",
            "Where this copy of the game keeps its save. Empty: a folder named Save beside the BepInEx folder. The player's own save in the game folder is never used.");
        ConfigEntry<bool> achievements = Config.Bind("Save", "Achievements", false,
            "Let achievements reach Steam. Off: the game thinks they are unlocked, Steam is not told.");

        // First, and before the server: a copy that would write the player's save must not run at all
        Harmony harmony = new(PLUGIN_GUID);
        string folder = saveFolder.Value.Trim();
        if (folder.Length == 0)
        {
            // BepInEx -> Save, BepInEx_P2 -> Save_P2: two copies at once do not share a save
            string root = Path.GetFullPath(Paths.BepInExRootPath).TrimEnd('\\', '/');
            folder = Path.Combine(Path.GetDirectoryName(root), "Save" + Path.GetFileName(root).Substring("BepInEx".Length));
        }

        if (!SaveIsolation.Apply(harmony, folder, achievements.Value))
        {
            return;
        }

        if (!enabled.Value)
        {
            Log.LogInfo("Control server disabled in config");
            return;
        }

        if (runInBackground.Value)
        {
            Application.runInBackground = true;
            MainThread.EachFrame += () => Application.runInBackground = true; // the start screen sets the player's option again
        }

        if (Sound.IsMuted)
        {
            Sound.Mute();
            MainThread.EachFrame += Sound.Mute; // the game sets the volume of the player's options again
        }

        harmony.PatchAll(typeof(ControlPlugin).Assembly);

        // Own object, not the BepInEx manager object: some games destroy that one after the chainloader runs.
        GameObject host = new("Inscryption_Control");
        host.hideFlags = HideFlags.HideAndDontSave;
        DontDestroyOnLoad(host);
        // What this game runs at the start of every frame, before the queue (the core's seam, UNITY_BUILD_MCP README)
        MainThread.EachFrame += Speed.Update;
        MainThread.EachFrame += Dialogue.Update;
        MainThread.EachFrame += Flow.Update;
        MainThread.EachFrame += Events.Update;
        Dialogue.Configure(Config);
        Commentary.Configure(Config, host.transform);
        MainThread.EachFrame += Commentary.Update;
        MainThread mainThread = host.AddComponent<MainThread>();
        host.AddComponent<ModTools>(); // CoreRoutes.Register reads ModTools.Instance: other plugins' tools

        Router router = new();
        CoreRoutes.Register(router, mainThread, PLUGIN_NAME, PLUGIN_VERSION); // the core's routes (UNITY_BUILD_MCP main)
        Api.Register(router, mainThread);

        int first = port.Value;
        string env = System.Environment.GetEnvironmentVariable("INSCRYPTION_CONTROL_PORT");
        if (!string.IsNullOrEmpty(env) && int.TryParse(env, out int envPort))
        {
            first = envPort;
        }

        m_Server = new HttpServer(router, mainThread);
        int bound = m_Server.Start(first, 10);
        if (bound > 0)
        {
            Log.LogInfo($"Control server listening on http://127.0.0.1:{bound}/");
        }
        else
        {
            Log.LogError($"Control server could not bind any port in {first}..{first + 9}");
        }
    }

    private void OnApplicationQuit()
    {
        m_Server?.Stop();
    }
}
