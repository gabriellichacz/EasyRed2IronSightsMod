using System;

namespace RealSights;

/// <summary>
/// Optics of the eye model without Unity types. An eye focused at distance F averages the views from all points of
/// its pupil, each sheared so that the plane at F stays in place. Everything nearer or farther then blurs by itself.
/// </summary>
public static class Pupil
{
    private const double GoldenAngle = 2.399963229728653;

    /// <summary>Point i of n, evenly spread over a disc (Vogel spiral), in the unit of the radius.</summary>
    public static (float X, float Y) Point(int i, int n, float radius)
    {
        var r = radius * Math.Sqrt((i + 0.5) / n);
        var a = i * GoldenAngle;
        return ((float)(r * Math.Cos(a)), (float)(r * Math.Sin(a)));
    }

    /// <summary>
    /// Shift in normalised device coordinates that keeps the focus plane still when the eye moves by
    /// <paramref name="offset"/>. It is also how far the image of an infinitely distant world moves.
    /// </summary>
    /// <param name="scale">Projection matrix element [0,0] for x, [1,1] for y.</param>
    public static float Shear(float scale, float offset, float focus) => scale * offset / focus;

    /// <summary>Weight that turns "blend image i over the result so far" into a plain average.</summary>
    public static float RunningWeight(int i) => 1f / (i + 1);

    /// <summary>Diameter of the blur circle in pixels of an object at the given distance.</summary>
    public static float BlurPixels(float pupilDiameter, float distance, float focus, float scale, int imageHeight) =>
        pupilDiameter * Math.Abs(1f / distance - 1f / focus) * scale * imageHeight / 2f;

    /// <summary>
    /// Bounding box, 0-1 from the bottom left, of pixels darker than the threshold, widened so that sway, recoil and the
    /// blur itself still fit. Width is 0 when there is nothing.
    /// </summary>
    public static (float X, float Y, float Width, float Height) CoveredArea(float[] rgb, int width, int height, float threshold, float marginShare = 0.08f)
    {
        int left = width, right = -1, bottom = height, top = -1;
        for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                if (rgb[(y * width + x) * 3] >= threshold) continue;
                left = Math.Min(left, x);
                right = Math.Max(right, x);
                bottom = Math.Min(bottom, y);
                top = Math.Max(top, y);
            }
        if (right < 0) return (0f, 0f, 0f, 0f);
        var margin = (int)MathF.Ceiling(height * marginShare);
        left = Math.Max(0, left - margin);
        bottom = Math.Max(0, bottom - margin);
        right = Math.Min(width, right + 1 + margin);
        top = Math.Min(height, top + 1 + margin);
        return ((float)left / width, (float)bottom / height, (float)(right - left) / width, (float)(top - bottom) / height);
    }
}
