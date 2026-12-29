using System;
using System.Collections.Generic;

namespace SightsDiag;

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

    public byte[] ToBytes()
    {
        var b = new byte[Rgb.Length];
        for (var i = 0; i < b.Length; i++) b[i] = (byte)(Matting.Display(Rgb[i]) + 0.5f);
        return b;
    }
}

public struct RegionStats
{
    public int Pixels;
    public float Mean;       // 0-255, display space
    public float P99;
    public float BadPercent; // pixels whose error exceeds Matting.BadThreshold

    public override string ToString() =>
        FormattableString.Invariant($"pixels={Pixels}, mean={Mean:F2}/255, p99={P99:F1}/255, bad={BadPercent:F2}%");
}

public sealed class Comparison
{
    public RegionStats Outside, Edge, Inside;
}

/// <summary>Pure maths of the separation test; no Unity types, so it can be tested without the game.</summary>
public static class Matting
{
    public const float BadThreshold = 8f;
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

    public static Image Composite(Image world, Image gunOnBlack, float[] alpha)
    {
        Check(world, gunOnBlack);
        var r = new Image(world.Width, world.Height);
        for (var i = 0; i < alpha.Length; i++)
            for (var c = i * 3; c < i * 3 + 3; c++)
                r.Rgb[c] = gunOnBlack.Rgb[c] + (1f - alpha[i]) * world.Rgb[c];
        return r;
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

    /// <summary>Error amplified so small differences are visible.</summary>
    public static byte[] Difference(Image a, Image b, float gain)
    {
        var r = new byte[a.Rgb.Length];
        for (var i = 0; i < r.Length; i++)
            r[i] = (byte)Math.Min(255f, gain * Math.Abs(Display(a.Rgb[i]) - Display(b.Rgb[i])));
        return r;
    }

    public static byte[] AlphaToBytes(float[] alpha)
    {
        var r = new byte[alpha.Length * 3];
        for (var i = 0; i < alpha.Length; i++)
            r[i * 3] = r[i * 3 + 1] = r[i * 3 + 2] = (byte)(alpha[i] * 255f + 0.5f);
        return r;
    }

    /// <summary>
    /// Conclusions for the report. <paramref name="noise"/> is two identical renders,
    /// <paramref name="hidden"/> is the full image against the one with the gun hidden.
    /// </summary>
    public static List<string> Verdict(Comparison result, Comparison noise, Comparison hidden)
    {
        var lines = new List<string>();
        var gunPixels = result.Inside.Pixels + result.Edge.Pixels;
        var total = gunPixels + result.Outside.Pixels;
        if (result.Inside.Pixels < total * 0.002f)
        {
            lines.Add("NO: the gun was not drawn separately (the mask is almost empty). See 3_gun_only.png.");
            return lines;
        }
        if (gunPixels > total * 0.98f)
        {
            lines.Add("UNDECIDED: the mask covers the whole screen, so something other than the gun paints over the background. See 4_gun_alpha.png.");
            return lines;
        }
        if (noise.Edge.Mean > 4f || noise.Inside.Mean > 4f || noise.Outside.Mean > 4f)
            lines.Add("WARNING: two identical renders differ from each other, so the measurement is uncertain.");
        if (hidden.Inside.Mean - noise.Inside.Mean < 2f)
            lines.Add("NO: hiding the gun barely changed the image, so the world without the gun still contains it. See 2_world_without_gun.png.");

        lines.Add(result.Outside.Mean - noise.Outside.Mean < 1.5f
            ? "OK: hiding the gun does not change the world around it."
            : "PROBLEM: hiding the gun also changes the image outside the gun.");
        lines.Add(result.Edge.Mean - noise.Edge.Mean < 5f
            ? "OK: the edges of the gun combine cleanly."
            : "PROBLEM: differences are visible at the edges of the gun.");
        lines.Add(result.Inside.Mean - noise.Inside.Mean < 5f
            ? "OK: the gun drawn separately looks the same as in the full image."
            : "PROBLEM: the gun drawn separately looks different (lighting, shadows of the world, or hands covering it).");
        return lines;
    }

    private static RegionStats Stats(List<float> errors)
    {
        if (errors.Count == 0) return default;
        errors.Sort();
        double sum = 0;
        var bad = 0;
        foreach (var e in errors)
        {
            sum += e;
            if (e > BadThreshold) bad++;
        }
        return new RegionStats
        {
            Pixels = errors.Count,
            Mean = (float)(sum / errors.Count),
            P99 = errors[(int)((errors.Count - 1) * 0.99)],
            BadPercent = 100f * bad / errors.Count
        };
    }

    private static void Check(Image a, Image b)
    {
        if (a.Width != b.Width || a.Height != b.Height) throw new ArgumentException("image sizes differ");
    }
}
