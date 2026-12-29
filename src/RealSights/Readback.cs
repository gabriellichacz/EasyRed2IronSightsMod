using System;
using UnityEngine;
using Object = UnityEngine.Object;

namespace RealSights;

/// <summary>Small images read back from the graphics card. Reading stops the game for a moment, so only for tests.</summary>
internal static class Readback
{
    public static RenderTexture Small(RenderTexture like, int height) =>
        new(Math.Max(1, height * like.width / like.height), height, 0, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear)
        {
            hideFlags = HideFlags.HideAndDontSave
        };

    public static void Release(RenderTexture rt)
    {
        if (rt == null) return;
        rt.Release();
        Object.Destroy(rt);
    }

    public static Image Read(RenderTexture source)
    {
        var readback = new Texture2D(source.width, source.height, TextureFormat.RGBAFloat, false, true);
        RenderTexture.active = source;
        readback.ReadPixels(new Rect(0, 0, source.width, source.height), 0, 0, false);
        RenderTexture.active = null;
        var pixels = readback.GetPixels();
        Object.Destroy(readback);
        var image = new Image(source.width, source.height);
        for (var i = 0; i < image.Pixels; i++)
        {
            var p = pixels[i];
            image.Rgb[i * 3] = p.r;
            image.Rgb[i * 3 + 1] = p.g;
            image.Rgb[i * 3 + 2] = p.b;
        }
        return image;
    }
}
