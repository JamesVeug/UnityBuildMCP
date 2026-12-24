using System.Diagnostics;
using System.Text.Json.Nodes;

namespace UnityMcp.Bridge;

/// <summary>A video of the game with its sound (<c>Core/Control/Video.cs</c>): the plugin writes the picture and the sound, ffmpeg joins them here.</summary>
public sealed partial class Tools
{
    private void AddVideoTools()
    {
        Add("video_start", "Record a video of the game with its sound, 1080p at 30 frames a second: only the game, never another window or another program's sound, also while its window is covered. " +
                           "Needs ffmpeg. Keep the game at its normal speed: its sounds do not run faster with it. About 4 GB an hour, run.mp4 included.",
            StartVideo,
            new Prop("folder", "string", $"Where to write it (default: Videos\\{Game.ProcessName}\\<time>)."),
            new Prop("height", "integer", "Height of the picture (default 1080, never more than the game's)."),
            new Prop("fps", "integer", "Frames a second, 5 to 60 (default 30)."));
        Add("video_stop", "Stop the video and join picture and sound into run.mp4 in its folder. Where the game's plugin marks when it waits for a move, Core/scripts/cut_video.py then makes a copy without that time.", StopVideo);
        Add("video_status", "The video being recorded: seconds, frames written and skipped, seconds of sound, the loudest sample so far (0: silence).", _ => Get("/video"));
    }

    private static string? Ffmpeg() => Environment.GetEnvironmentVariable("FFMPEG_PATH") is { Length: > 0 } set
        ? set
        : (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
            .Where(folder => folder.Length > 0)
            .Select(folder => Path.Combine(folder.Trim('"'), "ffmpeg.exe"))
            .FirstOrDefault(File.Exists);

    private Task<JsonObject> StartVideo(JsonObject args)
    {
        JsonObject body = Pick(args, "folder", "height", "fps");
        body["ffmpeg"] = Ffmpeg() ?? throw new ToolException("ffmpeg.exe is not on the PATH: install it, or set FFMPEG_PATH to it");
        body["folder"] ??= Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), Game.ProcessName, DateTime.Now.ToString("yyyyMMdd-HHmmss"));
        return Post("/video/start", body);
    }

    private async Task<JsonObject> StopVideo(JsonObject args)
    {
        JsonObject result = (await m_Game.Json("POST", "/video/stop", new JsonObject()))!.AsObject();
        string folder = result["folder"]!.GetValue<string>();
        string video = Path.Combine(folder, "run.mp4");
        // The game plays at the volumes of its options, which are the player's: louder by one factor for the whole video, up to where nothing clips
        double loudest = result["loudest"]?.GetValue<double>() ?? 0;
        string gain = (loudest > 0 ? Math.Clamp(0.9 / loudest, 1, 16) : 1).ToString("F2", System.Globalization.CultureInfo.InvariantCulture);
        ProcessStartInfo join = new(Ffmpeg() ?? "ffmpeg")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true, // not the bridge's own: that is the MCP channel
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (string argument in new[]
                 {
                     "-hide_banner", "-loglevel", "error", "-y", "-i", Path.Combine(folder, "video.mkv"), "-i", Path.Combine(folder, "audio.wav"),
                     "-map", "0:v", "-map", "1:a", "-c:v", "copy", "-af", $"volume={gain}", "-c:a", "aac", "-b:a", "192k", "-movflags", "+faststart", video,
                 })
        {
            join.ArgumentList.Add(argument);
        }

        using Process process = Process.Start(join)!;
        process.StandardInput.Close();
        Task<string> output = process.StandardOutput.ReadToEndAsync();
        string errors = await process.StandardError.ReadToEndAsync();
        await output;
        await process.WaitForExitAsync();
        result[process.ExitCode == 0 ? "video" : "joinFailed"] = process.ExitCode == 0 ? video : errors;
        return Json(result);
    }
}
