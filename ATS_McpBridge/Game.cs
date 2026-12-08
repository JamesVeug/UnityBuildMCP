using System.Diagnostics;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace UnityMcp.Bridge;

/// <summary>
/// Talks to the ATS_Control plugin over HTTP, and to the game's processes and log files directly. The mods live in a mod
/// manager's profile folder, not the game folder, so every start points Doorstop at the profile's BepInEx. Several copies
/// of the game can run side by side: instance 1 is the profile's own BepInEx\ (port 8775); instance n &gt;= 2 has its own
/// BepInEx root BepInEx_Pn\ beside it (config and log; core, plugins and patchers are junctions to instance 1's) and port
/// 8774 + n. Calls without an instance go to the selected one.
/// </summary>
public sealed partial class Game
{
    public const string ProcessName = "Against the Storm";

    /// <summary>The game's Steam app id; the DRM stub runs the game in place when Steam's launch environment names it.</summary>
    public const string SteamAppId = "1336490";

    /// <summary>The game folder (holds Against the Storm.exe). Env ATS_PATH.</summary>
    public string GamePath { get; } =
        Environment.GetEnvironmentVariable("ATS_PATH") is { Length: > 0 } path ? path : @"C:\Program Files (x86)\Steam\steamapps\common\Against the Storm";

    /// <summary>The mod manager's profile folder (holds BepInEx). Env ATS_PROFILE_PATH; default: Thunderstore Mod Manager's Default profile.</summary>
    public string ProfilePath { get; } =
        Environment.GetEnvironmentVariable("ATS_PROFILE_PATH") is { Length: > 0 } profile
            ? profile
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Thunderstore Mod Manager", "DataFolder", "AgainstTheStorm", "profiles", "Default");

    /// <summary>Instance 1's control server port; instance n uses BasePort + n - 1. Env ATS_CONTROL_PORT.</summary>
    public int BasePort { get; } =
        int.TryParse(Environment.GetEnvironmentVariable("ATS_CONTROL_PORT"), out int port) ? port : 8775;

    /// <summary>Instance 1: ProfilePath\BepInEx. Instance n: ProfilePath\BepInEx_Pn.</summary>
    public string BepInExRoot(int instance) => Path.Combine(ProfilePath, instance == 1 ? "BepInEx" : $"BepInEx_P{instance}");

    // ---- HTTP ----

    // ---- processes ----

    /// <summary>
    /// Starts an instance as the mod manager does: the game's exe with Doorstop pointed at the instance's BepInEx root
    /// (both spellings of the arguments: Doorstop 3's and 4's), under Steam's launch environment so Steam neither restarts
    /// the game without the arguments nor refuses a second copy. Returns the started process.
    /// </summary>
    public Process? Launch(int instance, string? extraArguments)
    {
        if (!File.Exists(ExePath))
        {
            throw new ToolException($"{ExePath} not found. Set ATS_PATH to the game folder.");
        }

        string preloader = Path.Combine(BepInExRoot(instance), "core", "BepInEx.Preloader.dll");
        if (!File.Exists(preloader))
        {
            throw new ToolException($"{preloader} not found. Set ATS_PROFILE_PATH to the mod manager's profile folder (the one holding BepInEx).");
        }

        string arguments = $"--doorstop-enable true --doorstop-target \"{preloader}\" --doorstop-enabled true --doorstop-target-assembly \"{preloader}\" {extraArguments}".TrimEnd();
        return StartWithSteamEnvironment(arguments, PortOf(instance));
    }

    private static readonly string[] SteamEnvironment = ["SteamAppId", "SteamGameId", "SteamOverlayGameId", "SteamClientLaunch", "SteamEnv"];
    private const string PortVariable = "ATS_CONTROL_PORT"; // ATS_Control binds this port first, whatever its config says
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
    public List<string> PrepareInstance(int instance, IReadOnlyList<string>? excludePlugins = null, IReadOnlyList<string>? onlyPlugins = null)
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
            if (name == "plugins" && (excludePlugins is { Count: > 0 } || onlyPlugins is { Count: > 0 }))
            {
                done.AddRange(FilteredPlugins(link, target, excludePlugins ?? [], onlyPlugins ?? []));
                continue;
            }

            if (name == "plugins" && info.Exists && !info.Attributes.HasFlag(FileAttributes.ReparsePoint) && File.Exists(Path.Combine(link, FilteredMarker)))
            {
                // A filtered plugins folder from an earlier launch, and this one asks for every plugin
                ClearFilteredPlugins(link);
                info.Delete();
                info.Refresh();
                done.Add("removed the filtered plugins folder");
            }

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
        List<(string File, string Section, string Key, string Value)> entries =
        [
            ("ATS.Control.cfg", "Server", "Port", PortOf(instance).ToString()),
        ];

        List<string> set = new();
        foreach ((string file, string section, string key, string value) in entries)
        {
            string? old = BepInExConfig.Set(Path.Combine(config, file), section, key, value);
            set.Add(old == value ? $"{key} = {value}" : $"{key} = {value} (was {old ?? "unset"})");
        }

        done.Add("config: " + string.Join(", ", set));
        return done;
    }

    // ---- an instance with some of the plugins ----

    /// <summary>Marks a plugins folder this bridge built (junctions and copies only), so it may be emptied again.</summary>
    private const string FilteredMarker = ".ats-mcp-filtered";

    /// <summary>
    /// Instance n's plugins folder as a real folder holding a junction to each of instance 1's plugin folders (and a copy of
    /// each loose file) except those named in <paramref name="exclude"/> (a folder or file name, or a part of one), and, when
    /// <paramref name="only"/> is given, only those it names exactly (a folder or file name, a file's name without its extension):
    /// a copy of the game that runs without mods that are broken or in the way, with the player's own profile left as it is.
    /// </summary>
    private static List<string> FilteredPlugins(string folder, string source, IReadOnlyList<string> exclude, IReadOnlyList<string> only)
    {
        DirectoryInfo info = new(folder);
        if (info.Exists && info.Attributes.HasFlag(FileAttributes.ReparsePoint))
        {
            info.Delete(); // the junction to all of the plugins: the link only, never its target
        }
        else if (info.Exists)
        {
            if (!File.Exists(Path.Combine(folder, FilteredMarker)))
            {
                throw new ToolException($"{folder} is a real folder this bridge did not make. Move it away and launch again.");
            }

            ClearFilteredPlugins(folder);
        }

        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, FilteredMarker), "Built by ATS_McpBridge: junctions to the profile's plugins, without the excluded ones. Safe to delete.");

        // Exact names for the include list: a part would let "API" bring in every ATS_API_Devs-... mod
        bool Named(string name, string entry) => string.Equals(name, entry.Trim(), StringComparison.OrdinalIgnoreCase) ||
                                                 string.Equals(Path.GetFileNameWithoutExtension(name), entry.Trim(), StringComparison.OrdinalIgnoreCase);
        bool Excluded(string name) => exclude.Any(e => !string.IsNullOrWhiteSpace(e) && name.Contains(e.Trim(), StringComparison.OrdinalIgnoreCase)) ||
                                      (only.Count > 0 && !only.Any(o => !string.IsNullOrWhiteSpace(o) && Named(name, o)));
        List<string> left = new();
        int linked = 0;
        foreach (string directory in Directory.GetDirectories(source))
        {
            string name = Path.GetFileName(directory);
            if (Excluded(name))
            {
                left.Add(name);
                continue;
            }

            CreateJunction(Path.Combine(folder, name), directory);
            linked++;
        }

        int copied = 0;
        foreach (string file in Directory.GetFiles(source))
        {
            string name = Path.GetFileName(file);
            if (Excluded(name))
            {
                left.Add(name);
                continue;
            }

            File.Copy(file, Path.Combine(folder, name), overwrite: true);
            copied++;
        }

        List<string> unmatched = exclude.Where(e => !string.IsNullOrWhiteSpace(e) && !left.Any(n => n.Contains(e.Trim(), StringComparison.OrdinalIgnoreCase)))
            .Concat(only.Where(o => !string.IsNullOrWhiteSpace(o) && !Directory.GetDirectories(source).Concat(Directory.GetFiles(source)).Any(p => Named(Path.GetFileName(p), o))))
            .ToList();
        return
        [
            $"plugins: {linked} folders linked, {copied} files copied, left out: {(left.Count > 0 ? string.Join(", ", left) : "none")}" +
            (unmatched.Count > 0 ? $" (nothing matched: {string.Join(", ", unmatched)})" : ""),
        ];
    }

    /// <summary>Empties a folder <see cref="FilteredPlugins"/> built: junctions are unlinked (their targets untouched), files deleted.</summary>
    private static void ClearFilteredPlugins(string folder)
    {
        foreach (string directory in Directory.GetDirectories(folder))
        {
            DirectoryInfo info = new(directory);
            if (!info.Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                throw new ToolException($"{directory} is a real folder inside a plugins folder this bridge built. Move it away and launch again.");
            }

            info.Delete(); // the link only
        }

        foreach (string file in Directory.GetFiles(folder))
        {
            File.Delete(file);
        }
    }

    // ---- log ----

    // ---- command lines (Windows) ----

}
