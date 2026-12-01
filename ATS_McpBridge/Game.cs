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

    private readonly HttpClient m_Http = new() { Timeout = TimeSpan.FromSeconds(45) };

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

    /// <summary>The instance calls go to when they do not name one. Changed by game_select_instance, game_launch and game_quickstart.</summary>
    public int Selected
    {
        get => m_Selected;
        set => m_Selected = value >= 1 ? value : throw new ToolException($"instance {value}: instances are numbered from 1");
    }

    private volatile int m_Selected = 1;

    /// <summary>The selected instance's port.</summary>
    public int Port => PortOf(Selected);

    public string BaseUrl => UrlOf(Selected);

    public int PortOf(int instance) => BasePort + instance - 1;

    public string UrlOf(int instance) => $"http://127.0.0.1:{PortOf(instance)}";

    /// <summary>The instance whose control server is on <paramref name="port"/>.</summary>
    public int InstanceOfPort(int port) => port >= BasePort
        ? port - BasePort + 1
        : throw new ToolException($"port {port}: instance 1 is on {BasePort} and instance n on {BasePort} + n - 1");

    /// <summary>Instance 1: ProfilePath\BepInEx. Instance n: ProfilePath\BepInEx_Pn.</summary>
    public string BepInExRoot(int instance) => Path.Combine(ProfilePath, instance == 1 ? "BepInEx" : $"BepInEx_P{instance}");

    public string ConfigFolder(int instance) => Path.Combine(BepInExRoot(instance), "config");

    public string LogPath(int instance) => Path.Combine(BepInExRoot(instance), "LogOutput.log");

    /// <summary>Instances that have a BepInEx root (1, and every BepInEx_Pn folder) or a running process.</summary>
    public SortedSet<int> KnownInstances()
    {
        SortedSet<int> known = [1];
        if (Directory.Exists(ProfilePath))
        {
            foreach (string folder in Directory.GetDirectories(ProfilePath, "BepInEx_P*"))
            {
                if (int.TryParse(Path.GetFileName(folder)["BepInEx_P".Length..], out int n) && n >= 2)
                {
                    known.Add(n);
                }
            }
        }

        foreach ((Process _, int instance) in ProcessesWithInstance())
        {
            known.Add(instance);
        }

        return known;
    }

    public sealed record Reply(int Status, string ContentType, byte[] Body)
    {
        public bool Ok => Status is >= 200 and < 300;
        public string Text => Encoding.UTF8.GetString(Body);
        public JsonNode? Json => ContentType.StartsWith("application/json") ? JsonNode.Parse(Text) : null;
    }

    // ---- HTTP ----

    /// <summary>Calls the selected instance's plugin. Throws <see cref="GameUnreachableException"/> when nothing is listening.</summary>
    public Task<Reply> Call(string method, string path, JsonObject? body = null, CancellationToken cancel = default) =>
        Call(Selected, method, path, body, cancel);

    /// <summary>Calls one instance's plugin. Throws <see cref="GameUnreachableException"/> when nothing is listening.</summary>
    public async Task<Reply> Call(int instance, string method, string path, JsonObject? body = null, CancellationToken cancel = default)
    {
        string url = UrlOf(instance);
        using HttpRequestMessage request = new(new HttpMethod(method), url + path);
        if (body != null)
        {
            request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8);
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        }

        try
        {
            using HttpResponseMessage response = await m_Http.SendAsync(request, cancel);
            byte[] bytes = await response.Content.ReadAsByteArrayAsync(cancel);
            string contentType = response.Content.Headers.ContentType?.MediaType ?? "";
            return new Reply((int)response.StatusCode, contentType, bytes);
        }
        catch (HttpRequestException e)
        {
            string name = instance == 1 ? "The game" : $"Instance {instance}";
            throw new GameUnreachableException(
                $"No control server at {url} ({e.Message}). " +
                (IsInstanceRunning(instance)
                    ? $"{name} is running but the server is not up yet, or ATS_Control is not installed (see read_log)."
                    : $"{name} is not running: use game_launch or game_quickstart" + (instance == 1 ? "." : $" with instance {instance}.")));
        }
    }

    /// <summary>Calls the selected instance's plugin and returns its JSON, throwing on an error status.</summary>
    public Task<JsonNode?> Json(string method, string path, JsonObject? body = null, CancellationToken cancel = default) =>
        Json(Selected, method, path, body, cancel);

    /// <summary>Calls one instance's plugin and returns its JSON, throwing on an error status.</summary>
    public async Task<JsonNode?> Json(int instance, string method, string path, JsonObject? body = null, CancellationToken cancel = default)
    {
        Reply reply = await Call(instance, method, path, body, cancel);
        if (!reply.Ok)
        {
            throw new ToolException($"{method} {path} -> {reply.Status}: {ErrorText(reply)}");
        }

        return reply.Json;
    }

    public static string ErrorText(Reply reply)
    {
        try
        {
            return reply.Json?["error"]?.GetValue<string>() ?? reply.Text;
        }
        catch (Exception)
        {
            return reply.Text;
        }
    }

    public Task<bool> IsServerUp() => IsServerUp(Selected);

    public async Task<bool> IsServerUp(int instance)
    {
        try
        {
            using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(3));
            Reply reply = await Call(instance, "GET", "/health", cancel: timeout.Token);
            return reply.Ok;
        }
        catch (Exception)
        {
            return false;
        }
    }

    // ---- processes ----

    /// <summary>Every copy of the game's process, whichever instance.</summary>
    public Process[] Processes => Process.GetProcessesByName(ProcessName);

    /// <summary>Whether any copy of the game runs (they all share the save folder).</summary>
    public bool IsRunning => Processes.Length > 0;

    public bool IsInstanceRunning(int instance) => ProcessesOf(instance).Length > 0;

    public string ExePath => Path.Combine(GamePath, ProcessName + ".exe");

    /// <summary>The processes of one instance, told apart by the BepInEx_Pn in their command line (none: instance 1).</summary>
    public Process[] ProcessesOf(int instance) =>
        ProcessesWithInstance().Where(p => p.Instance == instance).Select(p => p.Process).ToArray();

    public IEnumerable<(Process Process, int Instance)> ProcessesWithInstance()
    {
        foreach (Process process in Processes)
        {
            int? instance = InstanceOf(process.Id);
            if (instance != null)
            {
                yield return (process, instance.Value);
            }
        }
    }

    /// <summary>
    /// Which instance a game process belongs to: n when its command line points Doorstop at BepInEx_Pn, else 1.
    /// Null when the process has gone or cannot be read.
    /// </summary>
    public static int? InstanceOf(int processId)
    {
        string? commandLine = CommandLineOf(processId);
        if (commandLine == null)
        {
            return null;
        }

        Match match = InstanceFolder().Match(commandLine);
        return match.Success ? int.Parse(match.Groups[1].Value) : 1;
    }

    [GeneratedRegex(@"BepInEx_P(\d+)[\\/]", RegexOptions.IgnoreCase)]
    private static partial Regex InstanceFolder();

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

    /// <summary>Kills one instance's processes; returns how many.</summary>
    public int Kill(int instance)
    {
        int killed = 0;
        foreach (Process process in ProcessesOf(instance))
        {
            try
            {
                process.Kill(entireProcessTree: true);
                killed++;
            }
            catch (Exception e)
            {
                Console.Error.WriteLine($"[ats-mcp] could not kill {process.Id}: {e.Message}");
            }
        }

        return killed;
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

    private static bool SamePath(string? a, string b)
    {
        if (a == null)
        {
            return false;
        }

        if (a.StartsWith(@"\??\"))
        {
            a = a[4..];
        }

        return string.Equals(Path.GetFullPath(a).TrimEnd('\\'), Path.GetFullPath(b).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
    }

    private static void CreateJunction(string link, string target)
    {
        // .NET has no API for junctions (symbolic links need admin or developer mode; junctions do not)
        ProcessStartInfo start = new("cmd.exe")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true, // never let a child inherit the MCP channel
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        start.ArgumentList.Add("/c");
        start.ArgumentList.Add("mklink");
        start.ArgumentList.Add("/J");
        start.ArgumentList.Add(link);
        start.ArgumentList.Add(target);

        using Process process = Process.Start(start) ?? throw new ToolException("could not start cmd.exe for mklink");
        process.StandardInput.Close();
        string output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode != 0)
        {
            throw new ToolException($"mklink /J \"{link}\" \"{target}\" failed ({process.ExitCode}): {output.Trim()}");
        }
    }

    // ---- log ----

    /// <summary>The last <paramref name="lines"/> lines of an instance's BepInEx log, optionally only those containing <paramref name="filter"/>.</summary>
    public string ReadLog(int instance, int lines, string? filter)
    {
        string logPath = LogPath(instance);
        if (!File.Exists(logPath))
        {
            throw new ToolException($"{logPath} does not exist (has instance {instance} run with BepInEx?)");
        }

        // BepInEx keeps the file open for writing while the game runs
        using FileStream stream = new(logPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using StreamReader reader = new(stream, Encoding.UTF8);
        IEnumerable<string> all = reader.ReadToEnd().Split('\n').Select(l => l.TrimEnd('\r'));
        if (!string.IsNullOrEmpty(filter))
        {
            all = all.Where(l => l.Contains(filter, StringComparison.OrdinalIgnoreCase));
        }

        string[] selected = all.TakeLast(Math.Max(1, lines)).ToArray();
        return string.Join("\n", selected);
    }

    // ---- command lines (Windows) ----

    private const int ProcessQueryLimitedInformation = 0x1000;
    private const int ProcessCommandLineInformation = 60;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(int access, bool inheritHandle, int processId);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("ntdll.dll")]
    private static extern int NtQueryInformationProcess(IntPtr process, int infoClass, IntPtr buffer, int length, out int returnLength);

    /// <summary>A process's command line (NtQueryInformationProcess, Windows 8.1+), or null.</summary>
    public static string? CommandLineOf(int processId)
    {
        IntPtr handle = OpenProcess(ProcessQueryLimitedInformation, false, processId);
        if (handle == IntPtr.Zero)
        {
            return null;
        }

        try
        {
            NtQueryInformationProcess(handle, ProcessCommandLineInformation, IntPtr.Zero, 0, out int needed);
            if (needed <= 0)
            {
                return null;
            }

            IntPtr buffer = Marshal.AllocHGlobal(needed);
            try
            {
                if (NtQueryInformationProcess(handle, ProcessCommandLineInformation, buffer, needed, out _) != 0)
                {
                    return null;
                }

                // A UNICODE_STRING (ushort Length in bytes, ushort MaximumLength, pointer Buffer) followed by the text it points to
                int length = (ushort)Marshal.ReadInt16(buffer);
                IntPtr text = Marshal.ReadIntPtr(buffer, IntPtr.Size);
                return Marshal.PtrToStringUni(text, length / 2);
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
        finally
        {
            CloseHandle(handle);
        }
    }
}

public class ToolException(string message) : Exception(message);

public sealed class GameUnreachableException(string message) : ToolException(message);
