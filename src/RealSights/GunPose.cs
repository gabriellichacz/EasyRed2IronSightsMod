using System;

namespace RealSights;

/// <summary>
/// Decides when the measured part of the screen no longer fits the gun. No Unity types. A pose is a list of numbers:
/// 9 for each object, its position in metres and two direction vectors.
/// </summary>
public sealed class GunPose
{
    public enum Change { None, Sights, Settled }

    private const float SettleTime = 0.15f, FirstPause = 1f, LongestPause = 30f;

    private float[] _sights, _parts, _lastParts;
    private float _lastTime, _nextSettled, _pause = FirstPause;

    /// <summary>
    /// To be called after each measurement. When it changed nothing, the next one waits longer, so that a gun that
    /// never rests does not cost time again and again.
    /// </summary>
    public void Measured(bool changed, float time)
    {
        _sights = _parts = null; // taken again by the next check
        _pause = changed ? FirstPause : Math.Min(_pause * 2f, LongestPause);
        _nextSettled = time + _pause;
    }

    /// <summary>
    /// A moved sight counts at once. Anything else, such as the bolt or recoil, counts only when it stays moved,
    /// because it usually comes back by itself. All poses come from here, because within one frame the game moves the
    /// camera and the gun at different moments.
    /// </summary>
    public Change Check(float[] sights, float[] parts, float time)
    {
        if (_sights == null)
        {
            _sights = sights;
            _parts = _lastParts = parts;
            _lastTime = time;
            return Change.None;
        }
        if (!Same(_sights, sights, 0.001f)) return Change.Sights;
        if (time - _lastTime < SettleTime) return Change.None;
        var still = Same(_lastParts, parts, 0.003f);
        _lastTime = time;
        _lastParts = parts;
        return still && time >= _nextSettled && !Same(_parts, parts, 0.006f) ? Change.Settled : Change.None;
    }

    private static bool Same(float[] a, float[] b, float metres)
    {
        if (a.Length != b.Length) return false;
        for (var i = 0; i < a.Length; i++)
            // The directions change by the sine of the angle; 0.03 is about 2 degrees.
            if (Math.Abs(a[i] - b[i]) > (i % 9 < 3 ? metres : 0.03f)) return false;
        return true;
    }
}
