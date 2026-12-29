using System;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace RealSights;

/// <summary>The game's current colour and depth textures and our own working textures of the same size.</summary>
internal sealed class FrameTargets
{
    private object _cameraData;
    private IntPtr _camera;
    private Material _blend;
    private readonly Mesh[] _quads = new Mesh[3];
    private static readonly string[] DepthNames = { "_MainTex", "_MainDepthTex", "_CameraDepthTexture" };
    private MaterialPropertyBlock _block, _depthBlock;
    private Rect _area;

    public RenderTexture Color, Depth;
    public RenderTexture World, Sample, SampleDepth, Sum;

    /// <summary>Whole screen, the gun's part of it, and the same part slightly larger.</summary>
    public enum Region { Screen, Gun, GunWithMargin }

    public Rect AreaWithMargin { get; private set; }

    /// <summary>Must be called inside the frame; URP exposes these textures only then.</summary>
    public void Update(Camera camera)
    {
        if (_cameraData == null || _camera != camera.Pointer)
        {
            _cameraData = CameraData.UrpData(camera) ?? throw new InvalidOperationException("the camera has no URP data");
            _camera = camera.Pointer;
        }

        var renderer = Interop.Get(_cameraData, "scriptableRenderer");
        Color = Texture(renderer, "cameraColorTargetHandle");
        Depth = Texture(renderer, "cameraDepthTargetHandle");

        if (Color.antiAliasing > 1)
        {
            throw new InvalidOperationException("turn MSAA off in the game's graphics settings; the prototype does not support it");
        }

        if (Sample != null && Sample.width == Color.width && Sample.height == Color.height)
        {
            return;
        }

        Release();
        
        // No alpha channel: it always reads as 1, whatever the gun's shader writes there.
        World = Create(new RenderTexture(Color.width, Color.height, 0, RenderTextureFormat.RGB111110Float, RenderTextureReadWrite.Linear));
        Sample = Create(new RenderTexture(Color.width, Color.height, 0, RenderTextureFormat.RGB111110Float, RenderTextureReadWrite.Linear));
        Sum = Create(new RenderTexture(Color.width, Color.height, 0, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear));
        SampleDepth = Create(new RenderTexture(Depth)); // same format, so depth can be copied
        SampleDepth.filterMode = FilterMode.Point;
        Plugin.Logger.LogInfo($"Working at {Color.width}x{Color.height}");
    }

    private static RenderTexture Texture(object renderer, string handle)
    {
        var h = Interop.Get(renderer, handle) ?? throw new InvalidOperationException(handle + " is null");
        var rt = Interop.Get(h, "rt") as RenderTexture;
        
        return rt != null ? rt : throw new InvalidOperationException(handle + " has no texture");
    }

    private static RenderTexture Create(RenderTexture rt)
    {
        rt.hideFlags = HideFlags.HideAndDontSave;
        rt.wrapMode = TextureWrapMode.Clamp;

        if (!rt.Create())
        {
            throw new InvalidOperationException("could not create a render texture");
        }

        return rt;
    }

    public void SetArea(Rect area)
    {
        if (_quads[0] == null)
        {
            _quads[0] = Quad(new Rect(-0.1f, -0.1f, 1.2f, 1.2f)); // shifted, it must still reach the edges
        }

        if (_quads[1] != null && area == _area)
        {
            return;
        }

        _area = area;

        for (var i = 1; i < 3; i++)
        {
            if (_quads[i] != null)
            {
                Object.Destroy(_quads[i]);
            }
        }

        _quads[1] = Quad(area);
        
        // Room for the shifted world, so that its edge never shows inside the gun's part.
        var x = 48f / Color.width;
        var y = 48f / Color.height;

        AreaWithMargin = Rect.MinMaxRect(area.xMin - x, area.yMin - y, area.xMax + x, area.yMax + y);
        _quads[2] = Quad(AreaWithMargin);
    }

    private static Mesh Quad(Rect r)
    {
        var mesh = new Mesh { hideFlags = HideFlags.HideAndDontSave };
        mesh.vertices = new[] { V(r.xMin, r.yMin), V(r.xMax, r.yMin), V(r.xMax, r.yMax), V(r.xMin, r.yMax) };
        mesh.uv = new[] { new Vector2(r.xMin, r.yMin), new Vector2(r.xMax, r.yMin), new Vector2(r.xMax, r.yMax), new Vector2(r.xMin, r.yMax) };
        var white = new Color(1f, 1f, 1f, 1f);
        mesh.colors = new[] { white, white, white, white };
        mesh.triangles = new[] { 0, 1, 2, 0, 2, 3 };
        mesh.bounds = new Bounds(Vector3.zero, new Vector3(4f, 4f, 4f));
        return mesh;

        static Vector3 V(float u, float v) => new(u * 2f - 1f, v * 2f - 1f, 0f);
    }

    /// <summary>result = result * (1 - weight) + image * weight, with the image moved by a shift in -1..1 screen units.</summary>
    public void Blend(CommandBuffer cmd, RenderTexture image, RenderTexture result, float weight, Region region, float shiftX = 0f, float shiftY = 0f, Rect? scissor = null)
    {
        if (_blend == null)
        {
            var shader = Shader.Find("Sprites/Default");
            if (shader == null) throw new InvalidOperationException("Sprites/Default shader is missing in the game");
            _blend = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
        }
        
        var block = _block ??= new MaterialPropertyBlock(); // copied into the command
        block.SetTexture("_MainTex", image);
        block.SetColor("_Color", new Color(1f, 1f, 1f, weight));
        cmd.SetRenderTarget(new RenderTargetIdentifier(result));
        cmd.SetViewProjectionMatrices(Matrix4x4.identity, Matrix4x4.Ortho(-1f, 1f, -1f, 1f, -1f, 1f));
        if (scissor is { } pixels) cmd.EnableScissorRect(pixels);
        cmd.DrawMesh(_quads[(int)region], Matrix4x4.Translate(new Vector3(shiftX, shiftY, 0f)), _blend, 0, 0, block);
        if (scissor != null) cmd.DisableScissorRect();
    }

    /// <summary>Draws a depth texture over the whole current target with a simple blit shader.</summary>
    public void DrawScreen(CommandBuffer cmd, Material material, RenderTexture depth, bool flip)
    {
        var block = _depthBlock ??= new MaterialPropertyBlock();
        foreach (var name in DepthNames) block.SetTexture(name, depth);
        block.SetVector("_MainTex_ST", flip ? new Vector4(1f, -1f, 0f, 1f) : new Vector4(1f, 1f, 0f, 0f));
        cmd.SetViewProjectionMatrices(Matrix4x4.identity, Matrix4x4.Ortho(-1f, 1f, -1f, 1f, -1f, 1f));
        cmd.DrawMesh(_quads[(int)Region.Screen], Matrix4x4.identity, material, 0, 0, block);
    }

    /// <summary>Later render steps expect the camera's own target and matrices.</summary>
    public void RestoreCamera(CommandBuffer cmd, Camera camera)
    {
        cmd.SetRenderTarget(new RenderTargetIdentifier(Color), new RenderTargetIdentifier(Depth));
        cmd.SetViewProjectionMatrices(camera.worldToCameraMatrix, camera.projectionMatrix);
    }

    public void Release()
    {
        foreach (var rt in new[] { World, Sample, SampleDepth, Sum })
            if (rt != null)
            {
                rt.Release();
                Object.Destroy(rt);
            }
        World = Sample = SampleDepth = Sum = null;
    }
}
