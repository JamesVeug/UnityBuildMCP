using System;
using System.Collections;
using System.IO;
using UnityEngine;

namespace UnityMcp.Control;

/// <summary>
/// A recording of the game as JPG frames, one every few real seconds, captured from the rendered frame as the screenshot tool does
/// (so it works whether or not the game's window is on top). The frames are joined into a video afterwards (ffmpeg), for a video of
/// a run played by tools. Routes: <c>POST /record/start</c>, <c>POST /record/stop</c>, <c>GET /record</c>.
/// </summary>
internal static class Recorder
{
    private static bool s_Active;
    private static string s_Folder;
    private static int s_Frames;
    private static float s_Interval;
    private static float s_Started;
    private static int s_Width;
    private static string s_Error;

    public static object Status() => new
    {
        active = s_Active,
        folder = s_Folder,
        frames = s_Frames,
        intervalSeconds = s_Interval,
        realSeconds = s_Active ? Json.R(Time.realtimeSinceStartup - s_Started) : (float?)null,
        error = s_Error,
        note = "frames are frame_00000.jpg...; join them with ffmpeg -framerate N -i frame_%05d.jpg",
    };

    /// <summary>POST /record/start: frames every {interval: 1} real seconds, {width: 960} wide, into {folder} (default %TEMP%\unity-recording\&lt;time&gt;; the bridge passes its own).</summary>
    public static object Start(HttpRequest request, MainThread mainThread)
    {
        if (s_Active)
        {
            throw new ApiException(409, $"already recording into {s_Folder} ({s_Frames} frames)");
        }

        s_Interval = Mathf.Clamp(request.Float("interval", 1f), 0.2f, 60f);
        s_Width = Mathf.Clamp(request.Int("width", 960), 320, 3840);
        s_Folder = request.Str("folder") ?? Path.Combine(Path.GetTempPath(), "unity-recording", DateTime.Now.ToString("yyyyMMdd-HHmmss"));
        Directory.CreateDirectory(s_Folder);
        s_Frames = 0;
        s_Error = null;
        s_Started = Time.realtimeSinceStartup;
        s_Active = true;
        mainThread.Run(Loop());
        return Status();
    }

    /// <summary>POST /record/stop</summary>
    public static object Stop()
    {
        s_Active = false;
        return Status();
    }

    private static IEnumerator Loop()
    {
        float next = Time.realtimeSinceStartup;
        while (s_Active)
        {
            if (Time.realtimeSinceStartup < next)
            {
                yield return null;
                continue;
            }

            next += s_Interval;
            yield return new WaitForEndOfFrame();
            Texture2D full = null;
            Texture2D scaled = null;
            try
            {
                full = ScreenCapture.CaptureScreenshotAsTexture();
                Texture2D image = full;
                if (full.width > s_Width)
                {
                    scaled = Downscale(full, s_Width, Mathf.Max(2, Mathf.RoundToInt(full.height * (s_Width / (float)full.width)) / 2 * 2));
                    image = scaled;
                }

                File.WriteAllBytes(Path.Combine(s_Folder, $"frame_{s_Frames:D5}.jpg"), image.EncodeToJPG(80));
                s_Frames++;
            }
            catch (Exception e)
            {
                s_Error = e.Message;
            }
            finally
            {
                if (full != null)
                {
                    UnityEngine.Object.Destroy(full);
                }

                if (scaled != null)
                {
                    UnityEngine.Object.Destroy(scaled);
                }
            }

            // A long stall (a scene load) must not make the loop catch up with a burst of frames
            if (next < Time.realtimeSinceStartup - s_Interval)
            {
                next = Time.realtimeSinceStartup;
            }
        }
    }

    private static Texture2D Downscale(Texture2D source, int width, int height)
    {
        RenderTexture target = RenderTexture.GetTemporary(width, height, 0, RenderTextureFormat.ARGB32);
        RenderTexture previous = RenderTexture.active;
        try
        {
            Graphics.Blit(source, target);
            RenderTexture.active = target;
            Texture2D result = new(width, height, TextureFormat.RGB24, false);
            result.ReadPixels(new Rect(0, 0, width, height), 0, 0);
            result.Apply();
            return result;
        }
        finally
        {
            RenderTexture.active = previous;
            RenderTexture.ReleaseTemporary(target);
        }
    }
}
