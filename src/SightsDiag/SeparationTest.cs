using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace SightsDiag;

/// <summary>
/// The question this plugin exists for: is "world without the gun" + "gun alone" equal to the normal image?
/// Everything is rendered within one frame from the game's own cameras, so nothing moves between the images,
/// and every changed setting is put back before the frame ends.
/// </summary>
internal static class SeparationTest
{
    private const int TimingRepeats = 16;

    /// <summary>One render of the game's camera into a texture, the riskiest basic operation, on its own.</summary>
    public static void Probe(Report r)
    {
        var gun = Gun.FindHeld(Gun.EyePosition()) ?? throw new InvalidOperationException("no gun in hand found");
        var group = CameraGroup.Drawing(gun.LayerMask) ?? throw new InvalidOperationException("no on-screen camera draws the gun's layers");
        var cam = group.Base;
        var old = cam.targetTexture;
        var target = new RenderTexture(320, 180, 24, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear);
        try
        {
            r.Line("creating the texture: " + target.Create());
            cam.targetTexture = target;
            r.Line("rendering " + cam.name);
            cam.Render();
            r.Line("rendered");
        }
        finally
        {
            cam.targetTexture = old;
            target.Release();
            Object.Destroy(target);
        }
    }

    public static void Run(Report r, string folder, int height)
    {
        var gun = Gun.FindHeld(Gun.EyePosition());
        if (gun == null) throw new InvalidOperationException("no gun in hand; take a weapon, aim and press the key again");
        var layers = gun.LayerMask;
        var group = CameraGroup.Drawing(layers);
        if (group == null) throw new InvalidOperationException("no on-screen camera draws the gun's layers");

        r.Line("Gun: " + gun.Transform.name + ", " + gun.Renderers.Count + " renderers, layers " + Interop.Mask(layers));
        r.Line("Cameras: " + string.Join(" + ", group.All.Select(c => c.name)));

        var width = Math.Max(1, Mathf.RoundToInt(height * (float)group.Base.pixelWidth / group.Base.pixelHeight));
        var undo = new Stack<Action>();
        RenderTexture target = null;
        Texture2D readback = null;
        try
        {
            target = new RenderTexture(width, height, 24, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear);
            if (!target.Create()) throw new InvalidOperationException("could not create the render texture");
            readback = new Texture2D(width, height, TextureFormat.RGBAFloat, false, true);

            foreach (var cam in group.All)
            {
                var c = cam;
                // Post-processing and temporal anti-aliasing mix neighbouring pixels and previous frames.
                var data = CameraGroup.UrpData(c);
                if (data != null)
                {
                    Change(undo, () => Interop.Get(data, "renderPostProcessing"), v => Interop.Set(data, "renderPostProcessing", v), false);
                    Change(undo, () => Interop.Get(data, "antialiasing"), v => Interop.Set(data, "antialiasing", v), 0);
                }
                Change(undo, () => c.cullingMask, v => c.cullingMask = v, c.cullingMask);
            }
            var b = group.Base;
            Change(undo, () => b.targetTexture, v => b.targetTexture = v, target);
            Change(undo, () => b.clearFlags, v => b.clearFlags = v, b.clearFlags);
            Change(undo, () => b.backgroundColor, v => b.backgroundColor = v, b.backgroundColor);

            Image Shot(string what)
            {
                r.Line("rendering: " + what);
                b.Render();
                return Read(target, readback);
            }

            var full = Shot("full image");
            var fullAgain = Shot("full image again");

            Image world;
            var hide = new Stack<Action>();
            try
            {
                foreach (var x in gun.Renderers)
                {
                    var y = x;
                    // Keep the gun's shadow in the world, as the finished mod would.
                    if (y.shadowCastingMode == ShadowCastingMode.Off)
                        Change(hide, () => y.forceRenderingOff, v => y.forceRenderingOff = v, true);
                    else
                        Change(hide, () => y.shadowCastingMode, v => y.shadowCastingMode = v, ShadowCastingMode.ShadowsOnly);
                }
                world = Shot("world without the gun");
            }
            finally
            {
                Undo(hide, r);
            }

            var free = FreeLayer();
            r.Line("Temporary layer for the gun: " + free);
            foreach (var x in gun.Renderers)
            {
                var o = x.gameObject;
                Change(undo, () => o.layer, v => o.layer = v, free);
            }
            // The player's body and arms shade the gun. Without them it is lit as if nobody stood behind it.
            var ownGun = new HashSet<IntPtr>(gun.Renderers.Select(x => x.Pointer));
            var casters = Interop.Components<Renderer>(gun.Transform.root, false)
                .Where(x => x.enabled && x.shadowCastingMode != ShadowCastingMode.Off && !ownGun.Contains(x.Pointer)).ToList();
            foreach (var x in casters)
            {
                var y = x;
                var o = x.gameObject;
                Change(undo, () => y.shadowCastingMode, v => y.shadowCastingMode = v, ShadowCastingMode.ShadowsOnly);
                Change(undo, () => o.layer, v => o.layer = v, free);
            }
            r.Line("Shadow casters kept from the player's body: " + casters.Count);
            foreach (var c in group.All) c.cullingMask = (c.cullingMask & layers) != 0 ? 1 << free : 0;
            b.clearFlags = CameraClearFlags.SolidColor;
            b.backgroundColor = new Color(0f, 0f, 0f, 0f);
            var onBlack = Shot("gun on black");
            b.backgroundColor = new Color(1f, 1f, 1f, 1f);
            var onWhite = Shot("gun on white");

            var alpha = Matting.Alpha(onBlack, onWhite);
            var composite = Matting.Composite(world, onBlack, alpha);
            var result = Matting.Compare(full, composite, alpha);
            var noise = Matting.Compare(full, fullAgain, alpha);
            var hidden = Matting.Compare(full, world, alpha);

            Save(folder, "1_full", full, full.ToBytes());
            Save(folder, "2_world_without_gun", full, world.ToBytes());
            Save(folder, "3_gun_only", full, onBlack.ToBytes());
            Save(folder, "4_gun_alpha", full, Matting.AlphaToBytes(alpha));
            Save(folder, "5_composite", full, composite.ToBytes());
            Save(folder, "6_difference_x8", full, Matting.Difference(full, composite, 8f));

            r.Line();
            r.Line($"Images {width}x{height}. Errors are in 0-255 display units; 'bad' = error above {Matting.BadThreshold}.");
            Print(r, "Composite vs full image", result);
            Print(r, "Noise: two identical renders", noise);
            Print(r, "Gun hidden vs full image", hidden);
            r.Line();
            r.Line("WNIOSEK:");
            foreach (var line in Matting.Verdict(result, noise, hidden)) r.Line("  " + line);

            // Last, so that a problem here cannot cost us the result.
            r.Line();
            r.Line("measuring time");
            var gunMs = Time(b, target, readback);
            r.Line($"Gun alone: {gunMs:F2} ms per render incl. GPU, average of {TimingRepeats}, at this small size");
        }
        finally
        {
            RenderTexture.active = null;
            Undo(undo, r);
            if (target != null)
            {
                target.Release();
                Object.Destroy(target);
            }
            if (readback != null) Object.Destroy(readback);
        }
    }

    private static void Print(Report r, string title, Comparison c)
    {
        r.Line(title + ":");
        r.Line("  outside the gun: " + c.Outside);
        r.Line("  gun edges:       " + c.Edge);
        r.Line("  inside the gun:  " + c.Inside);
    }

    /// <summary>Records the current value for restoring, then applies the new one.</summary>
    private static void Change<T>(Stack<Action> undo, Func<T> get, Action<T> set, T value)
    {
        var old = get();
        undo.Push(() => set(old));
        set(value);
    }

    private static void Undo(Stack<Action> undo, Report r)
    {
        while (undo.Count > 0)
            try
            {
                undo.Pop()();
            }
            catch (Exception e)
            {
                r.Line("!! could not restore a setting: " + e.Message);
            }
    }

    private static int FreeLayer()
    {
        var used = 0;
        var all = Object.FindObjectsOfType(Il2CppInterop.Runtime.Il2CppType.Of<Renderer>());
        for (var i = 0; i < all.Length; i++)
        {
            var x = all[i]?.TryCast<Renderer>();
            if (x != null) used |= 1 << x.gameObject.layer;
        }
        for (var i = 31; i >= 8; i--)
            if ((used & (1 << i)) == 0 && string.IsNullOrEmpty(LayerMask.LayerToName(i))) return i;
        for (var i = 31; i >= 8; i--)
            if ((used & (1 << i)) == 0) return i;
        throw new InvalidOperationException("all layers are in use");
    }

    private static double Time(Camera cam, RenderTexture target, Texture2D readback)
    {
        var watch = Stopwatch.StartNew();
        for (var i = 0; i < TimingRepeats; i++) cam.Render();
        // Reading one pixel makes the CPU wait until the GPU has finished.
        RenderTexture.active = target;
        readback.ReadPixels(new Rect(0, 0, 1, 1), 0, 0, false);
        return watch.Elapsed.TotalMilliseconds / TimingRepeats;
    }

    private static Image Read(RenderTexture source, Texture2D readback)
    {
        RenderTexture.active = source;
        readback.ReadPixels(new Rect(0, 0, source.width, source.height), 0, 0, false);
        var pixels = readback.GetPixels();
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

    private static void Save(string folder, string name, Image size, byte[] rgb) =>
        PngWriter.Write(Path.Combine(folder, name + ".png"), size.Width, size.Height, rgb);
}
