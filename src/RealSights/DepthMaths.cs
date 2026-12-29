using System;

namespace RealSights;

/// <summary>Conclusions from the images of the depth test; no Unity types. Depth is in the red channel: 1 near, 0 far.</summary>
public static class DepthMaths
{
    public static bool IsCleared(Image depth) => Share(depth, i => depth.Rgb[i] > 0.99f) > 0.999f;

    /// <summary>A real view: not nearly everything touching the eye, and not all empty sky.</summary>
    public static bool IsUseful(Image depth) =>
        Share(depth, i => depth.Rgb[i] < 0.9f) > 0.5f && Share(depth, i => depth.Rgb[i] > 1e-6f) > 0.05f;

    public static bool Same(Image a, Image b) =>
        Share(a, i => IsSame(a.Rgb[i], b.Rgb[i])) > 0.999f;

    /// <summary>For the log: how much is right and how much was not touched at all.</summary>
    public static string Describe(Image world, Image restored) => FormattableString.Invariant(
        $"{Share(world, i => IsSame(world.Rgb[i], restored.Rgb[i])) * 100f:F0}% right, {Share(restored, i => restored.Rgb[i] > 0.99f) * 100f:F0}% untouched");

    private static bool IsSame(float a, float b) => Math.Abs(a - b) <= 0.002f * Math.Max(a, b) + 1e-6f;

    /// <summary>Whether a measured rectangle, 0-1 from the bottom left, is the expected one, or its mirror image.</summary>
    public static bool Near((float X, float Y, float Width, float Height) found, float x, float y, float width, float height, bool mirrored)
    {
        if (mirrored) y = 1f - y - height;
        const float tolerance = 0.03f;
        return Math.Abs(found.X - x) < tolerance && Math.Abs(found.Y - y) < tolerance
            && Math.Abs(found.Width - width) < tolerance && Math.Abs(found.Height - height) < tolerance;
    }

    private static float Share(Image image, Func<int, bool> test)
    {
        var count = 0;
        for (var i = 0; i < image.Pixels; i++)
            if (test(i * 3)) count++;
        return (float)count / image.Pixels;
    }
}
