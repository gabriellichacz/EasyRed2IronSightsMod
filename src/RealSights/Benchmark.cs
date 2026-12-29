using System;
using System.IO;
using UnityEngine;

namespace RealSights;

/// <summary>Average frame rate with the effect off and with different numbers of pupil points.</summary>
internal sealed class Benchmark
{
    private const int WarmUp = 30, Frames = 200;
    private static readonly int[] Steps = { 0, 16, 32, 48, 64 }; // 0 = effect off

    private readonly double[] _milliseconds = new double[Steps.Length];
    private int _step, _frame;
    private double _sum;

    public int Samples => Steps[_step];

    /// <summary>Call once per frame while aiming; true when finished.</summary>
    public bool Next()
    {
        _frame++;
        if (_frame > WarmUp) _sum += Time.unscaledDeltaTime * 1000.0;
        if (_frame < WarmUp + Frames) return false;
        _milliseconds[_step] = _sum / Frames;
        _frame = 0;
        _sum = 0;
        if (_step < Steps.Length - 1)
        {
            _step++;
            return false;
        }
        var text = "Benchmark " + Screen.width + "x" + Screen.height + ":";
        for (var i = 0; i < Steps.Length; i++)
            text += Environment.NewLine + FormattableString.Invariant(
                $"  {(Steps[i] == 0 ? "off" : Steps[i] + " points"),-10} {1000.0 / _milliseconds[i]:F0} fps, {_milliseconds[i]:F2} ms ({_milliseconds[i] - _milliseconds[0]:+0.00;-0.00} ms)");
        Plugin.Logger.LogInfo(text);
        File.AppendAllText(Path.Combine(Plugin.Root, "benchmark.txt"), text + Environment.NewLine);
        return true;
    }
}
