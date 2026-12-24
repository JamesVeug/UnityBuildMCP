using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading;
using UnityEngine;
using UnityEngine.Rendering;

namespace UnityMcp.Control;

/// <summary>
/// A video of the game with its sound. The picture is the rendered frame, read back from the graphics card and piped into
/// ffmpeg; the sound is what the game's AudioListener hears. So it holds the game alone: no other window and no other
/// program's sound, whether or not the game is on top or its sound is on in Windows.
/// Into the folder go video.mkv (no sound), audio.wav, and moves.txt: when the game waited for a move and when one came, if the
/// game's plugin says so (<see cref="Waits"/>). The bridge joins the first two.
/// Routes: <c>POST /video/start</c>, <c>POST /video/stop</c>, <c>GET /video</c>.
/// </summary>
internal static class Video
{
    /// <summary>Real seconds the sound may be off from the clock before it is put right (a scene without a listener, a slow sound card).</summary>
    private const double Drift = 0.15;

    /// <summary>Frames waiting for ffmpeg at most: when it cannot keep up, frames are left out, and the one before stays longer.</summary>
    private const int Waiting = 12;

    private sealed class Picture
    {
        public byte[] Pixels;
        /// <summary>Its place in the video, at a constant frame rate.</summary>
        public long Index;
    }

    private static readonly object s_Lock = new();
    private static bool s_Active;
    private static string s_Folder;
    private static string s_Error;
    private static int s_Fps;
    private static int s_Width;
    private static int s_Height;
    private static Stopwatch s_Clock;
    private static long s_Captured;
    private static long s_Skipped;
    private static long s_Written;

    private static Process s_Ffmpeg;
    private static Thread s_FrameWriter;
    private static BlockingCollection<Picture> s_Frames;
    private static readonly ConcurrentBag<byte[]> s_Spare = new();

    private static Thread s_SoundWriter;
    private static BlockingCollection<byte[]> s_Sound;
    private static int s_Rate;
    private static int s_Channels;
    private static long s_Samples;
    private static float s_Peak;
    private static Ear s_Ear;

    private static StreamWriter s_Moves;
    private static bool? s_Waits;

    private static RenderTexture s_Full;
    private static int s_FullFrame;

    public static object Status() => new
    {
        active = s_Active,
        folder = s_Folder,
        seconds = s_Clock != null ? Json.R((float)s_Clock.Elapsed.TotalSeconds) : 0f,
        size = $"{s_Width}x{s_Height}",
        fps = s_Fps,
        frames = s_Written,
        captured = s_Captured,
        skipped = s_Skipped,
        soundSeconds = s_Rate > 0 ? Json.R(Interlocked.Read(ref s_Samples) / (float)s_Rate) : 0f,
        loudest = Json.R(s_Peak),
        error = s_Error,
    };

    /// <summary>POST /video/start: {folder}, {ffmpeg: its path}, {fps: 30}, {height: 1080}.</summary>
    public static object Start(HttpRequest request, MainThread mainThread)
    {
        if (s_Active)
        {
            throw new ApiException(409, $"already recording into {s_Folder}");
        }

        s_Folder = request.Str("folder") ?? throw new ApiException(400, "missing 'folder'");
        s_Fps = Mathf.Clamp(request.Int("fps", 30), 5, 60);
        s_Height = Mathf.Min(Screen.height, Mathf.Clamp(request.Int("height", 1080), 240, 2160)) / 2 * 2;
        s_Width = Mathf.RoundToInt(Screen.width * (s_Height / (float)Screen.height)) / 2 * 2;
        Directory.CreateDirectory(s_Folder);
        s_Error = null;
        s_Captured = s_Skipped = s_Written = s_Samples = 0;
        s_Peak = 0f;
        s_Waits = null;
        s_FullFrame = -1;

        s_Ffmpeg = Process.Start(new ProcessStartInfo(request.Str("ffmpeg", "ffmpeg"),
            $"-hide_banner -loglevel error -y -f rawvideo -pix_fmt rgba -video_size {s_Width}x{s_Height} -framerate {s_Fps} -i - " +
            $"-an {request.Str("encoder", "-c:v libx264 -preset veryfast -crf 21")} -pix_fmt yuv420p -g {s_Fps * 2} \"{Path.Combine(s_Folder, "video.mkv")}\"")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
        }) ?? throw new ApiException(500, "ffmpeg did not start");

        s_Rate = AudioSettings.outputSampleRate;
        s_Channels = 0;
        s_Moves = new StreamWriter(Path.Combine(s_Folder, "moves.txt")) { AutoFlush = true };
        s_Frames = new BlockingCollection<Picture>();
        s_Sound = new BlockingCollection<byte[]>();
        s_FrameWriter = new Thread(WriteFrames) { IsBackground = true, Name = "Video frames" };
        s_SoundWriter = new Thread(WriteSound) { IsBackground = true, Name = "Video sound" };
        s_Clock = Stopwatch.StartNew();
        s_Active = true;
        s_FrameWriter.Start();
        s_SoundWriter.Start();
        mainThread.Run(Capture());
        return Status();
    }

    /// <summary>POST /video/stop: answers once both files are complete.</summary>
    public static IEnumerator Stop(HttpRequest request, Action<HttpResponse> respond)
    {
        if (!s_Active)
        {
            respond(HttpResponse.Error(409, "no video is being recorded"));
            yield break;
        }

        s_Active = false;
        s_Clock.Stop();
        if (s_Ear != null)
        {
            UnityEngine.Object.Destroy(s_Ear);
        }

        yield return null;
        yield return new WaitForEndOfFrame();
        AsyncGPUReadback.WaitAllRequests();
        yield return null;
        lock (s_Lock)
        {
            s_Frames.CompleteAdding();
            s_Sound.CompleteAdding();
        }

        float deadline = Time.realtimeSinceStartup + 20f;
        while ((s_FrameWriter.IsAlive || s_SoundWriter.IsAlive || !s_Ffmpeg.HasExited) && Time.realtimeSinceStartup < deadline)
        {
            yield return null;
        }

        s_Moves.Dispose();
        if (!s_Ffmpeg.HasExited)
        {
            s_Error ??= "ffmpeg was still writing after 20 s";
        }

        respond(HttpResponse.Json(Status()));
    }

    /// <summary>
    /// A seam for the game's plugin, optional: the game waits for a move from now on (true), or one is being made (false).
    /// Core/scripts/cut_video.py cuts out the time in between. Does nothing while no video is being recorded.
    /// </summary>
    public static void Waits(bool waits)
    {
        if (s_Active && s_Waits != waits)
        {
            s_Waits = waits;
            s_Moves.WriteLine(s_Clock.Elapsed.TotalSeconds.ToString("F3", CultureInfo.InvariantCulture) + (waits ? " waits" : " move"));
        }
    }

    // ---- picture ----

    /// <summary>
    /// At the end of a frame, while a video is being recorded: that frame, upside down; without a video null. Unity captures
    /// a frame only once, so a screenshot in the same frame takes this one.
    /// </summary>
    public static RenderTexture Frame()
    {
        if (!s_Active)
        {
            return null;
        }

        if (s_FullFrame != Time.frameCount)
        {
            if (s_Full == null || s_Full.width != Screen.width || s_Full.height != Screen.height)
            {
                if (s_Full != null)
                {
                    s_Full.Release();
                }

                s_Full = new RenderTexture(Screen.width, Screen.height, 0, RenderTextureFormat.ARGB32);
            }

            ScreenCapture.CaptureScreenshotIntoRenderTexture(s_Full);
            s_FullFrame = Time.frameCount;
        }

        return s_Full;
    }

    private static IEnumerator Capture()
    {
        RenderTexture scaled = new(s_Width, s_Height, 0, RenderTextureFormat.ARGB32);
        long last = -1;
        WaitForEndOfFrame end = new();
        while (s_Active)
        {
            yield return end;
            long index = (long)(s_Clock.Elapsed.TotalSeconds * s_Fps);
            if (!s_Active || index <= last)
            {
                continue;
            }

            Listen();
            last = index;
            if (s_Frames.Count >= Waiting)
            {
                s_Skipped++;
                continue;
            }

            try
            {
                Graphics.Blit(Frame(), scaled); // upside down, as the readback wants it
                AsyncGPUReadback.Request(scaled, 0, TextureFormat.RGBA32, read => Take(read, index));
                s_Captured++;
            }
            catch (Exception e)
            {
                s_Error ??= e.Message;
            }
        }

        AsyncGPUReadback.WaitAllRequests();
        if (s_Full != null)
        {
            s_Full.Release();
            s_Full = null;
        }

        scaled.Release();
    }

    private static void Take(AsyncGPUReadbackRequest read, long index)
    {
        if (read.hasError)
        {
            s_Skipped++;
            return;
        }

        if (!s_Spare.TryTake(out byte[] pixels) || pixels.Length != s_Width * s_Height * 4)
        {
            pixels = new byte[s_Width * s_Height * 4];
        }

        read.GetData<byte>().CopyTo(pixels);
        lock (s_Lock)
        {
            if (!s_Frames.IsAddingCompleted)
            {
                s_Frames.Add(new Picture { Pixels = pixels, Index = index });
            }
        }
    }

    private static void WriteFrames()
    {
        try
        {
            using Stream to = s_Ffmpeg.StandardInput.BaseStream;
            byte[] shown = null;
            foreach (Picture frame in s_Frames.GetConsumingEnumerable())
            {
                // What was shown last fills the time until this frame
                while (s_Written < frame.Index)
                {
                    to.Write(shown ?? frame.Pixels, 0, frame.Pixels.Length);
                    s_Written++;
                }

                to.Write(frame.Pixels, 0, frame.Pixels.Length);
                s_Written++;
                if (shown != null)
                {
                    s_Spare.Add(shown);
                }

                shown = frame.Pixels;
            }
        }
        catch (Exception e)
        {
            s_Error ??= $"the picture: {e.Message}";
        }
    }

    // ---- sound ----

    /// <summary>Every scene has a listener of its own: the ear moves along.</summary>
    private static void Listen()
    {
        if (s_Ear != null && s_Ear.isActiveAndEnabled && s_Ear.Listener != null && s_Ear.Listener.isActiveAndEnabled)
        {
            return;
        }

        if (s_Ear != null)
        {
            UnityEngine.Object.Destroy(s_Ear);
        }

        AudioListener listener = UnityEngine.Object.FindObjectOfType<AudioListener>();
        if (listener != null)
        {
            s_Ear = listener.gameObject.AddComponent<Ear>();
            s_Ear.Listener = listener;
        }
    }

    /// <summary>On the sound thread, for each block of the mix the player hears.</summary>
    private static void Hear(float[] data, int channels)
    {
        if (!s_Active || (s_Channels != 0 && s_Channels != channels))
        {
            return;
        }

        s_Channels = channels;
        int samples = data.Length / channels;
        double ahead = Interlocked.Read(ref s_Samples) + samples - s_Clock.Elapsed.TotalSeconds * s_Rate;
        if (ahead > Drift * s_Rate)
        {
            return;
        }

        int silence = ahead < -Drift * s_Rate ? (int)-ahead : 0;
        byte[] bytes = new byte[(silence + samples) * channels * 2];
        int at = silence * channels * 2;
        float peak = s_Peak;
        for (int i = 0; i < data.Length; i++)
        {
            float value = data[i];
            peak = Math.Max(peak, Math.Abs(value));
            short sample = (short)(Math.Max(-1f, Math.Min(1f, value)) * short.MaxValue);
            bytes[at++] = (byte)sample;
            bytes[at++] = (byte)(sample >> 8);
        }

        s_Peak = peak;
        Interlocked.Add(ref s_Samples, silence + samples);
        lock (s_Lock)
        {
            if (!s_Sound.IsAddingCompleted)
            {
                s_Sound.Add(bytes);
            }
        }
    }

    private static void WriteSound()
    {
        try
        {
            using FileStream file = File.Create(Path.Combine(s_Folder, "audio.wav"));
            using BinaryWriter to = new(file);
            to.Write(new byte[44]);
            long length = 0;
            long saved = 0;
            foreach (byte[] block in s_Sound.GetConsumingEnumerable())
            {
                to.Write(block);
                length += block.Length;
                if (length - saved > 4_000_000)
                {
                    Header(to, length); // a file that is whole up to here, should the game be killed
                    saved = length;
                }
            }

            Header(to, length);
        }
        catch (Exception e)
        {
            s_Error ??= $"the sound: {e.Message}";
        }
    }

    private static void Header(BinaryWriter to, long length)
    {
        int channels = Math.Max(1, s_Channels);
        long end = to.BaseStream.Position;
        to.BaseStream.Position = 0;
        to.Write("RIFF".ToCharArray());
        to.Write((uint)(length + 36));
        to.Write("WAVEfmt ".ToCharArray());
        to.Write(16);
        to.Write((short)1);
        to.Write((short)channels);
        to.Write(s_Rate);
        to.Write(s_Rate * channels * 2);
        to.Write((short)(channels * 2));
        to.Write((short)16);
        to.Write("data".ToCharArray());
        to.Write((uint)length);
        to.BaseStream.Position = end;
        to.Flush();
    }

    /// <summary>Beside the AudioListener, Unity hands this the finished mix.</summary>
    private sealed class Ear : MonoBehaviour
    {
        public AudioListener Listener;

        private void OnAudioFilterRead(float[] data, int channels) => Hear(data, channels);
    }
}
