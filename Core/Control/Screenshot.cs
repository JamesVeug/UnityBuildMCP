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

        Texture2D full = null;
        Texture2D scaled = null;
        try
        {
            full = ScreenCapture.CaptureScreenshotAsTexture();
            Texture2D image = full;
            if (full.width > maxWidth)
            {
                scaled = Downscale(full, maxWidth, Mathf.Max(1, Mathf.RoundToInt(full.height * (maxWidth / (float)full.width))));
                image = scaled;
            }

            byte[] bytes = png ? image.EncodeToPNG() : image.EncodeToJPG(quality);
            respond(HttpResponse.Bytes(bytes, png ? "image/png" : "image/jpeg"));
        }
        catch (Exception e)
        {
            respond(HttpResponse.Error(500, "screenshot failed: " + e.Message));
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
    }

    private static Texture2D Downscale(Texture2D source, int width, int height)
    {
        RenderTexture target = RenderTexture.GetTemporary(width, height, 0, RenderTextureFormat.ARGB32);
        RenderTexture previous = RenderTexture.active;
        try
        {
            Graphics.Blit(source, target);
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
