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

    private readonly HttpClient m_Http = new() { Timeout = TimeSpan.FromSeconds(45) };

    /// <summary>The game folder (holds TotS.exe and BepInEx). Env TOTS_PATH.</summary>
    public string GamePath { get; } =
        Environment.GetEnvironmentVariable("TOTS_PATH") is { Length: > 0 } path ? path : @"C:\Program Files (x86)\Steam\steamapps\common\TOTS";

    /// <summary>Instance 1's control server port; instance n uses BasePort + n - 1. Env TOTS_CONTROL_PORT.</summary>
    public int BasePort { get; } =
        int.TryParse(Environment.GetEnvironmentVariable("TOTS_CONTROL_PORT"), out int port) ? port : 8765;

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

    /// <summary>Instance 1: GamePath\BepInEx. Instance n: GamePath\BepInEx_Pn.</summary>
    public string BepInExRoot(int instance) => Path.Combine(GamePath, instance == 1 ? "BepInEx" : $"BepInEx_P{instance}");

    public string ConfigFolder(int instance) => Path.Combine(BepInExRoot(instance), "config");

    public string LogPath(int instance) => Path.Combine(BepInExRoot(instance), "LogOutput.log");

    /// <summary>Instances that have a BepInEx root (1, and every BepInEx_Pn folder) or a running process.</summary>
    public SortedSet<int> KnownInstances()
    {
        SortedSet<int> known = [1];
        if (Directory.Exists(GamePath))
        {
            foreach (string folder in Directory.GetDirectories(GamePath, "BepInEx_P*"))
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
                    ? $"{name} is running but the server is not up yet, or TOTS_Control is not installed (see read_log)."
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

    /// <summary>Every TotS.exe, whichever instance.</summary>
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
    /// Which instance a TotS.exe belongs to: n when its command line points Doorstop at BepInEx_Pn, else 1 (Steam starts
    /// instance 1 with no arguments). Null when the process has gone or cannot be read.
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
                Console.Error.WriteLine($"[tots-mcp] could not kill {process.Id}: {e.Message}");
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
