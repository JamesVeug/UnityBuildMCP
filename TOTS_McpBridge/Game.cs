using System.Diagnostics;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace UnityMcp.Bridge;

/// <summary>
/// Talks to the TOTS_Control plugin over HTTP, and to the game's processes and log files directly. Several copies of the
/// game can run side by side (TOTS_Multiplayer's docs/TESTING.md): instance 1 is the normal install (BepInEx\, port 8765);
/// instance n &gt;= 2 has its own BepInEx root BepInEx_Pn\ (config and log; core, plugins and patchers are junctions to
/// instance 1's) and port 8764 + n. Calls without an instance go to the selected one.
/// </summary>
public sealed partial class Game
{
    public const string ProcessName = "TotS";

    /// <summary>The game's Steam app id; the DRM stub runs the game in place when Steam's launch environment names it.</summary>
    public const string SteamAppId = "2016460";

    /// <summary>The game folder (holds TotS.exe and BepInEx). Env TOTS_PATH.</summary>
    public string GamePath { get; } =
        Environment.GetEnvironmentVariable("TOTS_PATH") is { Length: > 0 } path ? path : @"C:\Program Files (x86)\Steam\steamapps\common\TOTS";

    /// <summary>Instance 1's control server port; instance n uses BasePort + n - 1. Env TOTS_CONTROL_PORT.</summary>
    public int BasePort { get; } =
        int.TryParse(Environment.GetEnvironmentVariable("TOTS_CONTROL_PORT"), out int port) ? port : 8765;

    /// <summary>Instance 1: GamePath\BepInEx. Instance n: GamePath\BepInEx_Pn.</summary>
    public string BepInExRoot(int instance) => Path.Combine(GamePath, instance == 1 ? "BepInEx" : $"BepInEx_P{instance}");

    // ---- HTTP ----

    // ---- processes ----

    /// <summary>
    /// Starts an instance. Instance 1 with no other copy running and no arguments starts the usual way (the DRM stub hands
    /// it to Steam, which drops arguments). Otherwise the process gets Steam's launch environment, so the stub runs the game
    /// in place and keeps the arguments, and Steam does not refuse a second copy; instance n &gt;= 2 also gets
    /// --doorstop-target-assembly pointing at its own BepInEx root. Returns the started process, or null when Steam starts it.
    /// </summary>
    public Process? Launch(int instance, string? extraArguments)
    {
        if (!File.Exists(ExePath))
        {
            throw new ToolException($"{ExePath} not found. Set TOTS_PATH to the game folder.");
        }

        bool otherRunning = ProcessesWithInstance().Any(p => p.Instance != instance);
        if (instance == 1 && !otherRunning && string.IsNullOrWhiteSpace(extraArguments))
        {
            Process.Start(new ProcessStartInfo(ExePath)
            {
                WorkingDirectory = GamePath,
                UseShellExecute = true,
            });
            return null;
        }

        string arguments = extraArguments ?? "";
        if (instance >= 2)
        {
            string preloader = Path.Combine(BepInExRoot(instance), "core", "BepInEx.Preloader.dll");
            arguments = $"--doorstop-target-assembly \"{preloader}\" {arguments}".TrimEnd();
        }

        return StartWithSteamEnvironment(arguments, PortOf(instance));
    }

    private static readonly string[] SteamEnvironment = ["SteamAppId", "SteamGameId", "SteamOverlayGameId", "SteamClientLaunch", "SteamEnv"];
    private const string PortVariable = "TOTS_CONTROL_PORT"; // TOTS_Control binds this port first, whatever its config says
    private static readonly Lock EnvironmentLock = new();

    private Process? StartWithSteamEnvironment(string arguments, int port)
    {
        // ShellExecute does not hand the bridge's stdio (the MCP channel) to the game, but it only takes the caller's own
        // environment: set Steam's variables on this process for the moment of the start
        lock (EnvironmentLock)
        {
            Dictionary<string, string?> saved = SteamEnvironment.Append(PortVariable).ToDictionary(n => n, Environment.GetEnvironmentVariable);
            try
            {
                foreach (string name in SteamEnvironment)
                {
                    Environment.SetEnvironmentVariable(name, name is "SteamClientLaunch" or "SteamEnv" ? "1" : SteamAppId);
                }

                Environment.SetEnvironmentVariable(PortVariable, port.ToString());

                return Process.Start(new ProcessStartInfo(ExePath)
                {
                    WorkingDirectory = GamePath,
                    Arguments = arguments,
                    UseShellExecute = true,
                });
            }
            finally
            {
                foreach ((string name, string? value) in saved)
                {
                    Environment.SetEnvironmentVariable(name, value);
                }
            }
        }
    }

    // ---- instance folders ----

    private static readonly string[] SharedFolders = ["core", "plugins", "patchers"];

    /// <summary>
    /// Creates or refreshes BepInEx_Pn for instance n &gt;= 2: junctions to instance 1's core, plugins and patchers; config
    /// files instance 1 has and this one lacks are copied (existing ones are kept: they may hold this instance's own values);
    /// then the entries that must differ are set. Returns what it did.
    /// </summary>
    public List<string> PrepareInstance(int instance, string? playerName)
    {
        if (instance < 2)
        {
            throw new ToolException("only instances 2 and up have their own folder");
        }

        List<string> done = new();
        string root = BepInExRoot(instance);
        string main = BepInExRoot(1);
        Directory.CreateDirectory(Path.Combine(root, "config"));

        foreach (string name in SharedFolders)
        {
            string link = Path.Combine(root, name);
            string target = Path.Combine(main, name);
            DirectoryInfo info = new(link);
            if (info.Exists && info.Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                if (SamePath(info.LinkTarget, target))
                {
                    continue;
                }

                info.Delete(); // a link elsewhere: remove the link only, never its target
            }
            else if (info.Exists)
            {
                throw new ToolException($"{link} is a real folder, not a junction to {target}. Move it away and launch again.");
            }

            CreateJunction(link, target);
            done.Add($"linked {name} -> {target}");
        }

        foreach (string file in Directory.GetFiles(Path.Combine(main, "config"), "*.cfg"))
        {
            string copy = Path.Combine(root, "config", Path.GetFileName(file));
            if (!File.Exists(copy))
            {
                File.Copy(file, copy);
                done.Add($"copied {Path.GetFileName(file)}");
            }
        }

        string config = ConfigFolder(instance);
        done.AddRange(EnsureOwnPlayerId(instance));
        string? room = BepInExConfig.Get(Path.Combine(ConfigFolder(1), "TOTS.Multiplayer.cfg"), "Photon", "Room Name");
        List<(string File, string Section, string Key, string Value)> entries =
        [
            ("TOTS.Control.cfg", "Server", "Port", PortOf(instance).ToString()),
            ("TOTS.ModdingTools.cfg", "General", "Auto Continue Save", "false"), // stays at the main menu, to join
            ("TOTS.Multiplayer.cfg", "Multiplayer", "Transport", "Photon"), // one Steam user cannot be two Steam players
            ("TOTS.Multiplayer.cfg", "Debug", "Spawn Test Bot", "false"),
            ("TOTS.Multiplayer.cfg", "Photon", "Player Name", string.IsNullOrWhiteSpace(playerName) ? $"Player{instance}" : playerName),
        ];
        if (!string.IsNullOrWhiteSpace(room))
        {
            entries.Add(("TOTS.Multiplayer.cfg", "Photon", "Room Name", room));
        }
        else
        {
            done.Add("instance 1 has no Room Name, so this one's was left as it is (the Multiplayer button joins the room in each copy's own config)");
        }

        List<string> set = new();
        foreach ((string file, string section, string key, string value) in entries)
        {
            string? old = BepInExConfig.Set(Path.Combine(config, file), section, key, value);
            set.Add(old == value ? $"{key} = {value}" : $"{key} = {value} (was {old ?? "unset"})");
        }

        done.Add("config: " + string.Join(", ", set));
        return done;
    }

    /// <summary>
    /// Every copy needs its own Multiplayer / Player Id: it is the user ID the Multiplayer mod connects to Photon with,
    /// Photon lets one player per user ID into a room, and the host files per-player save data under it. A config copied
    /// from instance 1 carries instance 1's. When this instance's ID equals another instance's, it is emptied, and the mod
    /// makes a new one when this copy starts.
    /// </summary>
    private List<string> EnsureOwnPlayerId(int instance)
    {
        const string section = "Multiplayer", key = "Player Id";
        string file = Path.Combine(ConfigFolder(instance), "TOTS.Multiplayer.cfg");
        string? id = BepInExConfig.Get(file, section, key);
        if (string.IsNullOrWhiteSpace(id))
        {
            return [];
        }

        foreach (int other in KnownInstances().Where(n => n != instance))
        {
            string? otherId = BepInExConfig.Get(Path.Combine(ConfigFolder(other), "TOTS.Multiplayer.cfg"), section, key);
            if (string.Equals(otherId?.Trim(), id.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                BepInExConfig.Set(file, section, key, "");
                return [$"Player Id was instance {other}'s ({id}): emptied, the mod makes a new one at start"];
            }
        }

        return [];
    }

    // ---- log ----

    // ---- command lines (Windows) ----

}
