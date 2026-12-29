using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using UnityEngine.Rendering;

namespace SightsDiag;

/// <summary>
/// Looks for a place inside the URP frame where the mod can draw. RenderPipelineManager.beginCameraRendering is not
/// used: subscribing to it crashed the game (2.1.2, BepInEx be.794). Render passes return their command buffer to a
/// shared pool, so a patch there sees the order of passes, and its only argument is a plain class.
/// </summary>
internal sealed class HookProbe
{
    private const int MaxNames = 200;
    private static readonly List<string> Names = new();
    private static int _calls;
    private static string _error;

    private readonly Harmony _harmony = new("gabriellichacz.er2.sightsdiag.probe");

    public void Start(Report r)
    {
        Names.Clear();
        _calls = 0;
        _error = null;
        var pool = Interop.FindType(Interop.UrpCoreAssembly, "UnityEngine.Rendering.CommandBufferPool");
        var release = pool.GetMethod("Release", new[] { typeof(CommandBuffer) }) ?? throw new MissingMethodException(pool.FullName, "Release");
        r.Line("patching " + pool.FullName + ".Release");
        _harmony.Patch(release, new HarmonyMethod(typeof(HookProbe).GetMethod(nameof(OnRelease), BindingFlags.Static | BindingFlags.NonPublic)));
        r.Line("patched");
    }

    private static void OnRelease(CommandBuffer __0)
    {
        try
        {
            _calls++;
            if (Names.Count < MaxNames) Names.Add(UnityEngine.Time.frameCount + " " + __0.name);
        }
        catch (Exception e)
        {
            _error ??= e.ToString();
        }
    }

    public void Stop(Report r)
    {
        _harmony.UnpatchSelf();
        r.Line(_calls > 0
            ? "OK: the plugin is called while the frame is being rendered, " + _calls + " times."
            : "NO: this method is not called during rendering.");
        if (_error != null) r.Line("!! " + _error);
        
        // Three frames are enough to see the order of passes.
        foreach (var frame in Names.GroupBy(n => n.Split(' ')[0]).Take(3))
            r.Line("  frame " + string.Join(" > ", frame.Select(n => n[(n.IndexOf(' ') + 1)..])));
    }
}
