using System;

namespace RealSights;

/// <summary>
/// The eye changes focus with a delay and then smoothly, evenly in dioptres (1/metres).
/// </summary>
public sealed class Accommodation
{
    private const float Latency = 0.3f, TimeConstant = 0.2f;

    private float _dioptres = float.NaN, _goal, _wait;
    private bool _toTarget;

    public float Distance => 1f / Math.Max(_dioptres, 1e-4f);

    /// <summary>The next update starts in focus, without a delay.</summary>
    public void Rest() => _dioptres = float.NaN;

    /// <param name="distance">Distance of the thing looked at. Small changes, such as the gun swaying, need no delay.</param>
    public void Update(float distance, bool target, float seconds)
    {
        _goal = 1f / distance;
        if (float.IsNaN(_dioptres))
        {
            _dioptres = _goal;
            _toTarget = target;
        }
        if (target != _toTarget)
        {
            _toTarget = target;
            _wait = Latency;
        }
        if (_wait > 0f)
        {
            _wait -= seconds;
            return;
        }
        _dioptres += (_goal - _dioptres) * (1f - MathF.Exp(-seconds / TimeConstant));
    }
}
