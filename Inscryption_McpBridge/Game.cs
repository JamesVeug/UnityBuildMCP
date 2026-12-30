using System.Diagnostics;
using System.Text.Json.Nodes;

namespace UnityMcp.Bridge;

/// <summary>
/// The Inscryption half: a BepInEx root of the harness's own (Run\BepInEx in this repository), so the player's mod manager
/// profile and save stay as they are. Instance n &gt;= 2 has Run\BepInEx_Pn and port 8794 + n. Each root holds a copy of BepInEx's
/// core (from the profile), Inscryption_Control, and links to the profile's plugins that a launch asks for.
/// </summary>
public sealed partial class Game
{
    public const string ProcessName = "Inscryption";

    /// <summary>The game's Steam app id; with Steam's launch environment naming it the game starts in place, with its arguments.</summary>
    public const string SteamAppId = "1092790";

    /// <summary>The game folder (holds Inscryption.exe). Env INSCRYPTION_PATH.</summary>
    public string GamePath { get; } =
        Environment.GetEnvironmentVariable("INSCRYPTION_PATH") is { Length: > 0 } path ? path : @"C:\Program Files (x86)\Steam\steamapps\common\Inscryption";

    /// <summary>The mod manager's profile folder (holds BepInEx), only ever read. Env INSCRYPTION_PROFILE_PATH; default: Thunderstore Mod Manager's Default profile.</summary>
    public string ProfilePath { get; } =
        Environment.GetEnvironmentVariable("INSCRYPTION_PROFILE_PATH") is { Length: > 0 } profile
            ? profile
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Thunderstore Mod Manager", "DataFolder", "Inscryption", "profiles", "Default");

    /// <summary>Instance 1's control server port; instance n uses BasePort + n - 1. Env INSCRYPTION_CONTROL_PORT.</summary>
    public int BasePort { get; } =
        int.TryParse(Environment.GetEnvironmentVariable(PortVariable), out int port) ? port : 8795;

    /// <summary>This repository's folder. Env INSCRYPTION_MCP_REPO; default: the folder above the bridge that holds Inscryption_MCP.slnx.</summary>
    private static string Repository { get; } = FindRepository();

    /// <summary>Holds the instances' BepInEx roots and saves (git-ignored).</summary>
    private static string RunFolder => Path.Combine(Repository, "Run");

    private static string FindRepository()
    {
        if (Environment.GetEnvironmentVariable("INSCRYPTION_MCP_REPO") is { Length: > 0 } set)
        {
            return set;
        }

        for (DirectoryInfo? folder = new(AppContext.BaseDirectory); folder != null; folder = folder.Parent)
        {
            if (File.Exists(Path.Combine(folder.FullName, "Inscryption_MCP.slnx")))
            {
                return folder.FullName;
            }
        }

        throw new ToolException("the repository was not found above the bridge. Set INSCRYPTION_MCP_REPO to it.");
    }

    public string BepInExRoot(int instance) => Path.Combine(RunFolder, instance == 1 ? "BepInEx" : $"BepInEx_P{instance}");

    /// <summary>The save of an instance: Run\Save or Run\Save_Pn (the plugin derives the same from its BepInEx folder).</summary>
    public string SaveFolder(int instance) => Path.Combine(RunFolder, instance == 1 ? "Save" : $"Save_P{instance}");

    /// <summary>A copy of the game that does not run from this repository's folders is the player's own.</summary>
    static partial void IsForeign(string commandLine, ref bool foreign) => foreign = !commandLine.Contains(RunFolder + "\\", StringComparison.OrdinalIgnoreCase);

    // ---- launching ----

    /// <summary>Small enough to leave room for other windows, large enough to read a card in a screenshot.</summary>
    public const string DefaultWindow = "1280x720";

    /// <summary>The window that keeps the player's own screen settings.</summary>
    private const string PlayersWindow = "player";

    /// <summary>The player's screen settings, which a window of another size overwrites.</summary>
    public PlayerScreen Screen { get; } = new(Path.Combine(RunFolder, "PlayerScreen.json"));

    /// <summary>
    /// Starts an instance: the game's exe with Doorstop pointed at the instance's BepInEx root, under Steam's launch environment.
    /// The window and the sound are arguments, because the game's own options are in the registry, where the player's game reads them too.
    /// </summary>
    public Process? Launch(int instance, string window, bool sound, string? extraArguments)
    {
        string preloader = Path.Combine(BepInExRoot(instance), "core", "BepInEx.Preloader.dll");
        string arguments = $"--doorstop-enable true --doorstop-target \"{preloader}\" --doorstop-enabled true --doorstop-target-assembly \"{preloader}\" {WindowArguments(window)} {(sound ? "" : "--mute")} {extraArguments}".TrimEnd();
        Screen.Keep();
        return StartWithSteamEnvironment(arguments, PortOf(instance));
    }

    private static string WindowArguments(string window)
    {
        if (window == PlayersWindow)
        {
            return "";
        }

        string[] size = window.Split('x');
        if (size.Length != 2 || !int.TryParse(size[0], out int width) || !int.TryParse(size[1], out int height))
        {
            throw new ToolException($"window: a size like {DefaultWindow}, or \"{PlayersWindow}\"");
        }

        return $"-screen-fullscreen 0 -screen-width {width} -screen-height {height}";
    }

    private static readonly string[] SteamEnvironment = ["SteamAppId", "SteamGameId", "SteamOverlayGameId", "SteamClientLaunch", "SteamEnv"];
    private const string PortVariable = "INSCRYPTION_CONTROL_PORT"; // Inscryption_Control binds this port first, whatever its config says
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

    // ---- the BepInEx root ----

    /// <summary>Marks a folder this bridge fills with links, so it may be emptied again.</summary>
    private const string LinksMarker = ".inscryption-mcp-links";

    /// <summary>
    /// Creates or refreshes an instance's BepInEx root: the core copied once from the profile, the control plugin from its
    /// build output, and links to the profile's plugins named in <paramref name="plugins"/> with what they depend on
    /// (none: the game without mods). Returns what it did.
    /// </summary>
    public List<string> PrepareInstance(int instance, IReadOnlyList<string> plugins)
    {
        if (!File.Exists(ExePath))
        {
            throw new ToolException($"{ExePath} not found. Set INSCRYPTION_PATH to the game folder.");
        }

        List<string> done = new();
        string root = BepInExRoot(instance);
        string profile = Path.Combine(ProfilePath, "BepInEx");
        string core = Path.Combine(root, "core");
        if (!File.Exists(Path.Combine(core, "BepInEx.Preloader.dll")))
        {
            string source = Path.Combine(profile, "core");
            if (!File.Exists(Path.Combine(source, "BepInEx.Preloader.dll")))
            {
                throw new ToolException($"no BepInEx in {source}. Set INSCRYPTION_PROFILE_PATH to the mod manager's profile folder (the one holding BepInEx).");
            }

            Directory.CreateDirectory(core);
            foreach (string file in Directory.GetFiles(source))
            {
                File.Copy(file, Path.Combine(core, Path.GetFileName(file)), overwrite: true);
            }

            done.Add($"copied BepInEx's core from {source}");
        }

        Directory.CreateDirectory(Path.Combine(root, "config"));
        BepInExConfig.Set(Path.Combine(root, "config", "BepInEx.cfg"), "Logging.Console", "Enabled", "false");
        done.AddRange(InstallControl(root));
        done.Add(LinkPlugins(root, profile, plugins));
        return done;
    }

    private static IEnumerable<string> InstallControl(string root)
    {
        string build = Path.Combine(Repository, "Inscryption_Control", "bin", "Release", "net48");
        string to = Path.Combine(root, "plugins", GameInfo.ControlName);
        if (!File.Exists(Path.Combine(build, "Inscryption_Control.dll")))
        {
            throw new ToolException($"{build} holds no Inscryption_Control.dll: build it (dotnet build Inscryption_MCP.slnx -c Release)");
        }

        Directory.CreateDirectory(to);
        foreach (string name in new[] { "Inscryption_Control.dll", "Inscryption_Control.pdb", "Newtonsoft.Json.dll" })
        {
            string source = Path.Combine(build, name);
            string target = Path.Combine(to, name);
            if (File.Exists(source) && (!File.Exists(target) || File.GetLastWriteTimeUtc(source) != File.GetLastWriteTimeUtc(target)))
            {
                File.Copy(source, target, overwrite: true);
                yield return $"installed {name}";
            }
        }
    }

    // ---- the profile's plugins ----

    /// <summary>The names of the profile's plugins (folders and loose DLLs).</summary>
    public List<string> ProfilePlugins()
    {
        string folder = Path.Combine(ProfilePath, "BepInEx", "plugins");
        return Directory.Exists(folder)
            ? Directory.GetDirectories(folder).Concat(Directory.GetFiles(folder, "*.dll")).Select(p => Path.GetFileName(p)!).Order().ToList()
            : [];
    }

    /// <summary>The mod manager switches a mod off by adding .old to the names of its files.</summary>
    private const string OffSuffix = ".old";

    public bool IsOff(string name)
    {
        string folder = Path.Combine(ProfilePath, "BepInEx", "plugins", name);
        return Directory.Exists(folder) && Directory.EnumerateFiles(folder, "*" + OffSuffix, SearchOption.AllDirectories).Any();
    }

    /// <summary>A mod that is switched off cannot be linked: it is copied with its files' own names, and the profile stays as it is.</summary>
    private static void CopySwitchedOn(string source, string target)
    {
        Directory.CreateDirectory(target);
        File.WriteAllText(Path.Combine(target, CopyMarker), "A copy of a mod that is switched off in the mod manager, made by the harness's game_launch and removed by the next one.");
        foreach (string file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            string name = Path.GetRelativePath(source, file);
            string copy = Path.Combine(target, name.EndsWith(OffSuffix, StringComparison.OrdinalIgnoreCase) ? name[..^OffSuffix.Length] : name);
            Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
            File.Copy(file, copy, overwrite: true);
        }
    }

    private const string CopyMarker = "copied-by-harness.txt";

    /// <summary>Links the named plugins, and what their Thunderstore manifests depend on, where the profile has it: in plugins, patchers and monomod.</summary>
    private string LinkPlugins(string root, string profile, IReadOnlyList<string> wanted)
    {
        string[] kinds = ["plugins", "patchers", "monomod"];
        foreach (string kind in kinds)
        {
            ClearLinks(Path.Combine(root, kind));
        }

        if (wanted.Count == 0)
        {
            return "plugins: none (vanilla)";
        }

        List<string> available = ProfilePlugins();
        Queue<string> open = new(wanted.Contains("all", StringComparer.OrdinalIgnoreCase) ? available.Where(a => !IsOff(a)) : wanted.Select(w => FindPlugin(available, w)));
        SortedSet<string> linked = new(StringComparer.OrdinalIgnoreCase);
        List<string> missing = new();
        while (open.TryDequeue(out string? name))
        {
            if (!linked.Add(name))
            {
                continue;
            }

            foreach (string kind in kinds)
            {
                string source = Path.Combine(profile, kind, name);
                string link = Path.Combine(root, kind, name);
                if (Directory.Exists(source))
                {
                    MarkLinks(Path.Combine(root, kind));
                    if (IsOff(name))
                    {
                        CopySwitchedOn(source, link);
                    }
                    else
                    {
                        CreateJunction(link, source);
                    }
                }
                else if (File.Exists(source))
                {
                    MarkLinks(Path.Combine(root, kind));
                    File.Copy(source, link, overwrite: true);
                }
            }

            string manifest = Path.Combine(profile, "plugins", name, "manifest.json");
            foreach (string dependency in Dependencies(File.Exists(manifest) ? manifest : manifest + OffSuffix))
            {
                if (kinds.Any(k => Directory.Exists(Path.Combine(profile, k, dependency))))
                {
                    open.Enqueue(dependency);
                }
                else if (!dependency.Contains("BepInExPack", StringComparison.OrdinalIgnoreCase))
                {
                    missing.Add($"{dependency} (for {name})");
                }
            }
        }

        // Mods read their settings from the instance's config folder: start from the player's, without writing back to them
        foreach (string file in Directory.GetFiles(Path.Combine(profile, "config"), "*.cfg"))
        {
            string copy = Path.Combine(root, "config", Path.GetFileName(file));
            if (!File.Exists(copy))
            {
                File.Copy(file, copy);
            }
        }

        return $"plugins: {string.Join(", ", linked.Select(n => IsOff(n) ? $"{n} (off in the mod manager, on here)" : n))}" + (missing.Count > 0 ? $"; not in the profile: {string.Join(", ", missing.Distinct())}" : "");
    }

    private static string FindPlugin(List<string> available, string wanted)
    {
        string name = wanted.Trim();
        List<string> exact = available.Where(a => string.Equals(a, name, StringComparison.OrdinalIgnoreCase) || string.Equals(Path.GetFileNameWithoutExtension(a), name, StringComparison.OrdinalIgnoreCase)).ToList();
        List<string> matches = exact.Count > 0 ? exact : available.Where(a => a.Contains(name, StringComparison.OrdinalIgnoreCase)).ToList();
        return matches.Count == 1
            ? matches[0]
            : throw new ToolException($"plugin '{wanted}' {(matches.Count == 0 ? "is not in the profile" : "fits several: " + string.Join(", ", matches))}. The profile has: {string.Join(", ", available)}");
    }

    /// <summary>"Team-Name-1.2.3" in a Thunderstore manifest's dependencies names the folder Team-Name.</summary>
    private static IEnumerable<string> Dependencies(string manifest)
    {
        if (!File.Exists(manifest))
        {
            return [];
        }

        try
        {
            JsonArray? listed = JsonNode.Parse(File.ReadAllText(manifest).TrimStart('\uFEFF'))?["dependencies"]?.AsArray();
            return listed?.Select(d => d?.GetValue<string>() ?? "").Where(d => d.LastIndexOf('-') > 0).Select(d => d[..d.LastIndexOf('-')]).ToList() ?? [];
        }
        catch (Exception)
        {
            return []; // a manifest that is not JSON says nothing about dependencies
        }
    }

    private static void MarkLinks(string folder)
    {
        Directory.CreateDirectory(folder);
        string marker = Path.Combine(folder, LinksMarker);
        if (!File.Exists(marker))
        {
            File.WriteAllText(marker, "Holds links to the mod manager profile's plugins, made by the harness's game_launch and removed by the next one.");
        }
    }

    /// <summary>Removes the links and copies of an earlier launch; of a link only itself, never its target.</summary>
    private static void ClearLinks(string folder)
    {
        if (!File.Exists(Path.Combine(folder, LinksMarker)))
        {
            return;
        }

        foreach (DirectoryInfo directory in new DirectoryInfo(folder).GetDirectories())
        {
            if (directory.Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                directory.Delete();
            }
            else if (File.Exists(Path.Combine(directory.FullName, CopyMarker)))
            {
                directory.Delete(recursive: true);
            }
        }

        foreach (string file in Directory.GetFiles(folder, "*.dll"))
        {
            File.Delete(file);
        }
    }
}
