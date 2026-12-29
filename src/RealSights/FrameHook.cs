using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using SightsDiag;
using UnityEngine.Rendering;

namespace RealSights;

/// <summary>
/// Runs a callback in the middle of the URP frame. A render step of the game asks the shared pool for an empty command buffer, so whatever we record into it first is executed just before that step.
/// </summary>
internal static class FrameHook
{
    public static Action<CommandBuffer> Draw;
    public static readonly HashSet<string> Seen = new();
    private static int _lastFrame = -1;

    public static void Install()
    {
        var pool = Interop.FindType(Interop.UrpCoreAssembly, "UnityEngine.Rendering.CommandBufferPool");
        var get = pool.GetMethod("Get", new[] { typeof(string) }) ?? throw new MissingMethodException(pool.FullName, "Get(string)");
        new Harmony("gabriellichacz.er2.realsights").Patch(get, postfix: new HarmonyMethod(typeof(FrameHook).GetMethod(nameof(OnGet), BindingFlags.Static | BindingFlags.NonPublic)));
    }

    private static void OnGet(string __0, CommandBuffer __result)
    {
        if (__0 == null)
        {
            return;
        }

        if (Seen.Count < 50)
        {
            Seen.Add(__0);
        }

        var frame = UnityEngine.Time.frameCount;

        if (Draw == null || frame == _lastFrame || __0 != Plugin.HookName.Value)
        {
            return;
        }

        _lastFrame = frame;
        
        Draw(__result);
    }
}
