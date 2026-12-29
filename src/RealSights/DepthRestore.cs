using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace RealSights;

/// <summary>
/// Puts the world's depth back before each pupil point, only in the part of the screen with the gun. Direct3D can copy a
/// depth texture only as a whole, which was the largest cost of the effect, so this draws it with a shader that comes with Unity.
/// Which shader works, and which way up, is measured once in the game. If anything does not match, the
/// whole texture is copied as before: slower, but the picture is the same.
/// </summary>
internal sealed class DepthRestore
{
    private enum State { Untested, Works, Failed }

    private const string UrpShader = "Hidden/Universal Render Pipeline/CopyDepth";
    private static readonly string[] Shaders = { UrpShader, "Hidden/BlitToDepth", "Hidden/BlitCopyWithDepth" };
    private static readonly int GlobalZWrite = Shader.PropertyToID("_ZWrite");
    private const int TestHeight = 120, MaxTests = 5;
    private static readonly Rect TestArea = new(0.1f, 0.05f, 0.5f, 0.3f);

    private readonly MaterialPropertyBlock _block = new();
    private State _state;
    private Material _read, _write;
    private readonly List<Material> _candidates = new();
    private RenderTexture[] _images;
    private bool _flipImage, _flipArea;
    private int _tests;

    public bool Works => _state == State.Works;
    public bool NeedsTest => _state == State.Untested && _images == null;
    public bool TestRecorded => _images != null;

    /// <summary>Copies the depth of the given part of the screen; the rest of the target is left as it was.</summary>
    public void Restore(CommandBuffer cmd, FrameTargets t, Rect area)
    {
        cmd.SetRenderTarget(new RenderTargetIdentifier(t.SampleDepth)); // no colour target: the shader writes only depth
        Limit(cmd, t, area);
        Write(cmd, t, _write, _flipImage);
        cmd.DisableScissorRect();
    }

    /// <summary>Limits drawing to a part of the screen; to be called after the target is set.</summary>
    public void Limit(CommandBuffer cmd, FrameTargets t, Rect area) => cmd.EnableScissorRect(Pixels(t, area, _flipArea));

    private static Rect Pixels(FrameTargets t, Rect area, bool flip)
    {
        float w = t.Color.width, h = t.Color.height;
        var bottom = flip ? 1f - area.yMax : area.yMin;
        var top = flip ? 1f - area.yMin : area.yMax;
        return Rect.MinMaxRect(
            MathF.Floor(Math.Clamp(area.xMin, 0f, 1f) * w), MathF.Floor(Math.Clamp(bottom, 0f, 1f) * h),
            MathF.Ceiling(Math.Clamp(area.xMax, 0f, 1f) * w), MathF.Ceiling(Math.Clamp(top, 0f, 1f) * h));
    }

    private void Draw(CommandBuffer cmd, Material material, RenderTexture depth, bool flip)
    {
        _block.SetTexture("_CameraDepthAttachment", depth);
        _block.SetVector("_BlitScaleBias", flip ? new Vector4(1f, -1f, 0f, 1f) : new Vector4(1f, 1f, 0f, 0f));
        cmd.DrawProcedural(Matrix4x4.identity, material, 0, MeshTopology.Triangles, 3, 1, _block);
    }

    private void Write(CommandBuffer cmd, FrameTargets t, Material material, bool flip)
    {
        if (material.shader.name != UrpShader)
        {
            t.DrawScreen(cmd, material, t.Depth, flip);
            return;
        }
        // Some versions of this shader take the switch for writing depth from a global value.
        var old = Shader.GetGlobalFloat(GlobalZWrite);
        cmd.SetGlobalFloat(GlobalZWrite, 1f);
        Draw(cmd, material, t.Depth, flip);
        cmd.SetGlobalFloat(GlobalZWrite, old);
    }

    // ---- The test. Images: 0 world depth, 1 cleared depth, 2 scissor rectangle, then both ways up for each shader.

    public void RecordTest(CommandBuffer cmd, FrameTargets t)
    {
        if (_read == null)
        {
            var shader = Shader.Find(UrpShader);
            if (shader == null)
            {
                Fail("the game has no shader " + UrpShader);
                return;
            }
            _read = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
            _read.SetFloat("_ZWrite", 0f);
            foreach (var name in Shaders)
            {
                var found = Shader.Find(name);
                if (found == null) continue;
                var material = new Material(found) { hideFlags = HideFlags.HideAndDontSave };
                material.EnableKeyword("_OUTPUT_DEPTH");
                material.SetFloat("_ZWrite", 1f);
                _candidates.Add(material);
            }
        }
        _tests++;
        _images = new RenderTexture[3 + _candidates.Count * 2];
        for (var i = 0; i < _images.Length; i++) _images[i] = Readback.Small(t.Color, TestHeight);

        // Read from the same texture as the results: the camera's own one may be sampled differently.
        cmd.CopyTexture(new RenderTargetIdentifier(t.Depth), new RenderTargetIdentifier(t.SampleDepth));
        ReadDepth(cmd, t.SampleDepth, _images[0]);
        Clear();
        ReadDepth(cmd, t.SampleDepth, _images[1]);
        for (var i = 3; i < _images.Length; i++)
        {
            Clear();
            Write(cmd, t, _candidates[(i - 3) / 2], (i - 3) % 2 == 1);
            ReadDepth(cmd, t.SampleDepth, _images[i]);
        }

        void Clear()
        {
            cmd.SetRenderTarget(new RenderTargetIdentifier(t.SampleDepth));
            cmd.ClearRenderTarget(true, false, Color.black, 0f); // as near as possible, unlike anything in the world
        }

        var sample = new RenderTargetIdentifier(t.Sample);
        cmd.SetRenderTarget(sample);
        cmd.ClearRenderTarget(false, true, Color.black);
        cmd.Blit(sample, new RenderTargetIdentifier(t.World));
        cmd.SetRenderTarget(sample);
        cmd.ClearRenderTarget(false, true, Color.white);
        // Black over white, limited to the rectangle.
        t.Blend(cmd, t.World, t.Sample, 1f, FrameTargets.Region.Screen, 0f, 0f, Pixels(t, TestArea, false));
        cmd.Blit(sample, new RenderTargetIdentifier(_images[2]));
    }

    public void FinishTest()
    {
        var images = Array.ConvertAll(_images, Readback.Read);
        Release();
        var world = images[0];
        if (!DepthMaths.IsCleared(images[1]) || !DepthMaths.IsUseful(world))
        {
            Again("the depth could not be read");
            return;
        }
        var matching = Enumerable.Range(3, images.Length - 3).Where(i => DepthMaths.Same(world, images[i])).ToList();
        if (matching.Count == 0)
        {
            Again("the restored depth is different: " + string.Join(", ", Enumerable.Range(3, images.Length - 3).Select(i =>
                $"{_candidates[(i - 3) / 2].shader.name}{((i - 3) % 2 == 1 ? " flipped" : "")} {DepthMaths.Describe(world, images[i])}")));
            return;
        }
        var best = matching[0];
        if (matching.Any(i => i != best && (i - 3) / 2 == (best - 3) / 2))
        {
            Again("the view was the same both ways up");
            return;
        }
        var drawn = Pupil.CoveredArea(images[2].Rgb, images[2].Width, images[2].Height, 0.5f, 0f);
        bool same = Near(false), mirrored = Near(true);
        if (same == mirrored)
        {
            Fail("the scissor rectangle does not work");
            return;
        }
        _write = _candidates[(best - 3) / 2];
        _flipImage = (best - 3) % 2 == 1;
        _flipArea = mirrored;
        _state = State.Works;
        Plugin.Logger.LogInfo($"Fast depth works with {_write.shader.name} (image {(_flipImage ? "flipped" : "upright")}, area {(mirrored ? "flipped" : "upright")})");

        bool Near(bool mirror) => DepthMaths.Near(drawn, TestArea.x, TestArea.y, TestArea.width, TestArea.height, mirror);
    }

    public void Release()
    {
        if (_images == null) return;
        foreach (var rt in _images) Readback.Release(rt);
        _images = null;
    }

    private void ReadDepth(CommandBuffer cmd, RenderTexture depth, RenderTexture result)
    {
        cmd.SetRenderTarget(new RenderTargetIdentifier(result));
        cmd.ClearRenderTarget(false, true, Color.black);
        Draw(cmd, _read, depth, false);
    }

    private void Again(string reason)
    {
        if (_tests >= MaxTests) Fail(reason);
    }

    private void Fail(string reason)
    {
        _state = State.Failed;
        Plugin.Logger.LogWarning("Fast depth is off, the effect stays slower: " + reason);
    }
}
