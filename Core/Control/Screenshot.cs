using System;
using System.Collections;
using UnityEngine;

namespace UnityMcp.Control;

internal static class Screenshot
{
    public static IEnumerator Capture(HttpRequest request, Action<HttpResponse> respond)
    {
        int maxWidth = Mathf.Clamp(request.Int("maxWidth", 1280), 64, 7680);
        bool png = string.Equals(request.Str("format", "jpg"), "png", StringComparison.OrdinalIgnoreCase);
        int quality = Mathf.Clamp(request.Int("quality", 75), 1, 100);

        // The frame is only complete (UI included) at the end of the frame
        yield return new WaitForEndOfFrame();

        Texture2D image = null;
        try
        {
            image = Take(maxWidth);
            byte[] bytes = png ? image.EncodeToPNG() : image.EncodeToJPG(quality);
            respond(HttpResponse.Bytes(bytes, png ? "image/png" : "image/jpeg"));
        }
        catch (Exception e)
        {
            respond(HttpResponse.Error(500, "screenshot failed: " + e.Message));
        }
        finally
        {
            if (image != null)
            {
                UnityEngine.Object.Destroy(image);
            }
        }
    }

    /// <summary>At the end of a frame: that frame, at most <paramref name="maxWidth"/> wide. The caller destroys it.</summary>
    public static Texture2D Take(int maxWidth, bool evenHeight = false)
    {
        RenderTexture shared = Video.Frame(); // a video has the frame already, and Unity gives it only once
        Texture2D full = shared == null ? ScreenCapture.CaptureScreenshotAsTexture() : null;
        if (shared == null && full == null)
        {
            throw new InvalidOperationException("Unity gave no picture of this frame (something else captured it): try again");
        }

        Texture source = shared != null ? shared : full;
        if (full != null && full.width <= maxWidth)
        {
            return full;
        }

        try
        {
            int width = Mathf.Min(maxWidth, source.width);
            int height = Mathf.Max(1, Mathf.RoundToInt(source.height * (width / (float)source.width)));
            return Read(source, width, evenHeight ? Mathf.Max(2, height / 2 * 2) : height, upsideDown: shared != null);
        }
        finally
        {
            if (full != null)
            {
                UnityEngine.Object.Destroy(full);
            }
        }
    }

    private static Texture2D Read(Texture source, int width, int height, bool upsideDown)
    {
        RenderTexture target = RenderTexture.GetTemporary(width, height, 0, RenderTextureFormat.ARGB32);
        RenderTexture previous = RenderTexture.active;
        try
        {
            if (upsideDown)
            {
                Graphics.Blit(source, target, new Vector2(1f, -1f), new Vector2(0f, 1f));
            }
            else
            {
                Graphics.Blit(source, target);
            }

            RenderTexture.active = target;
            Texture2D result = new Texture2D(width, height, TextureFormat.RGB24, false);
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
