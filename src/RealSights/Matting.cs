using System;
using System.Collections.Generic;

namespace RealSights;

/// <summary>Linear RGB image, 3 floats per pixel.</summary>
public sealed class Image
{
    public readonly int Width, Height;
    public readonly float[] Rgb;

    public Image(int width, int height)
    {
        Width = width;
        Height = height;
        Rgb = new float[width * height * 3];
    }

    public int Pixels => Width * Height;
}

public struct RegionStats
{
    public int Pixels;
    public float Mean;       // 0-255, display space
}

public sealed class Comparison
{
    public RegionStats Outside, Edge, Inside;
}

/// <summary>Compares the gun and hands drawn by the plugin with the game's image; no Unity types, so it can be tested without the game.</summary>
public static class Matting
{
    public const float AlphaLow = 0.02f, AlphaHigh = 0.98f;

    /// <summary>Linear value to approximate 0-255 display value.</summary>
    public static float Display(float linear)
    {
        if (!(linear > 0f)) return 0f; // also NaN
        return linear >= 1f ? 255f : 255f * MathF.Pow(linear, 1f / 2.2f);
    }

    /// <summary>
    /// Coverage from the same object rendered over black (a*F) and over white (a*F + 1-a).
    /// Works even if the pipeline throws the alpha channel away.
    /// </summary>
    public static float[] Alpha(Image onBlack, Image onWhite)
    {
        Check(onBlack, onWhite);
        var a = new float[onBlack.Pixels];
        for (var i = 0; i < a.Length; i++)
        {
            var j = i * 3;
            var through = (onWhite.Rgb[j] - onBlack.Rgb[j]
                           + onWhite.Rgb[j + 1] - onBlack.Rgb[j + 1]
                           + onWhite.Rgb[j + 2] - onBlack.Rgb[j + 2]) / 3f;
            a[i] = Math.Clamp(1f - through, 0f, 1f);
        }
        return a;
    }

    public static float Error(Image a, Image b, int pixel)
    {
        var e = 0f;
        for (var c = pixel * 3; c < pixel * 3 + 3; c++)
            e = Math.Max(e, Math.Abs(Display(a.Rgb[c]) - Display(b.Rgb[c])));
        return e;
    }

    public static Comparison Compare(Image a, Image b, float[] alpha)
    {
        Check(a, b);
        var outside = new List<float>();
        var edge = new List<float>();
        var inside = new List<float>();
        for (var i = 0; i < alpha.Length; i++)
            (alpha[i] < AlphaLow ? outside : alpha[i] > AlphaHigh ? inside : edge).Add(Error(a, b, i));
        return new Comparison { Outside = Stats(outside), Edge = Stats(edge), Inside = Stats(inside) };
    }

    private static RegionStats Stats(List<float> errors)
    {
        if (errors.Count == 0) return default;
        double sum = 0;
        foreach (var e in errors) sum += e;
        return new RegionStats { Pixels = errors.Count, Mean = (float)(sum / errors.Count) };
    }

    private static void Check(Image a, Image b)
    {
        if (a.Width != b.Width || a.Height != b.Height) throw new ArgumentException("image sizes differ");
    }
}
