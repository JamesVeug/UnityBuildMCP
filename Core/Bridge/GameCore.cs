using System.Diagnostics;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace UnityMcp.Bridge;

/// <summary>
/// The core's half of <c>Game</c>, the same for every game: HTTP calls to the control plugin, instances and their ports, the
/// game's processes, the log. A game branch's half supplies <c>ProcessName</c>, <c>GamePath</c>, <c>BasePort</c>,
/// <c>BepInExRoot(int)</c> and launching (README, The seams a game supplies).
/// </summary>
public sealed partial class Game
{
    /// <summary>The folder that holds every instance's BepInEx root (the game's or a mod manager profile's).</summary>
    private string InstancesFolder => Path.GetDirectoryName(BepInExRoot(1))!;

    private readonly HttpClient m_Http = new() { Timeout = TimeSpan.FromSeconds(45) };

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

    public string ConfigFolder(int instance) => Path.Combine(BepInExRoot(instance), "config");

    public string LogPath(int instance) => Path.Combine(BepInExRoot(instance), "LogOutput.log");

    /// <summary>Instances that have a BepInEx root (1, and every BepInEx_Pn folder) or a running process.</summary>
    public SortedSet<int> KnownInstances()
    {
        SortedSet<int> known = [1];
        if (Directory.Exists(InstancesFolder))
        {
            foreach (string folder in Directory.GetDirectories(InstancesFolder, "BepInEx_P*"))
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
                    ? $"{name} is running but the server is not up yet, or {GameInfo.ControlName} is not installed (see read_log)."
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
    /// Null when the process has gone or cannot be read, or is none of the harness's (<see cref="IsForeign"/>).
    /// </summary>
    public static int? InstanceOf(int processId)
    {
        string? commandLine = CommandLineOf(processId);
        if (commandLine == null)
        {
            return null;
        }

        bool foreign = false;
        IsForeign(commandLine, ref foreign);
        if (foreign)
        {
            return null;
        }

        Match match = InstanceFolder().Match(commandLine);
        return match.Success ? int.Parse(match.Groups[1].Value) : 1;
    }

    /// <summary>
    /// A game's own seam, optional: true for a copy of the game the harness has nothing to do with (the player's own, started
    /// from its mod manager, where the harness runs from folders of its own), so no tool takes it for instance 1 or stops it.
    /// </summary>
    static partial void IsForeign(string commandLine, ref bool foreign);

    [GeneratedRegex(@"BepInEx_P(\d+)[\\/]", RegexOptions.IgnoreCase)]
    private static partial Regex InstanceFolder();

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
                Console.Error.WriteLine($"[{GameInfo.ServerName}-mcp] could not kill {process.Id}: {e.Message}");
            }
        }

        return killed;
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
