using System;
using System.Collections.Generic;
using SightsDiag;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace RealSights;

internal sealed class FirstPerson
{
    private const int CheckHeight = 200, MaskHeight = 180, MinHandsPixels = 100;
    private const float MaxHandsError = 8f; // of 255
    private const float Background = 50f;   // far brighter than anything on the gun

    private readonly Camera _camera;
    private Hands _hands;
    private List<MaterialPropertyBlock> _blocks;
    private RenderTexture _reference, _onBlack, _onWhite, _gunOnWhite, _mask;

    public readonly HeldGun Gun;
    public bool Checked { get; private set; }
    public bool Measured { get; private set; }

    /// <summary>Part of the screen the gun and hands cover while aiming, 0-1 from the bottom left.</summary>
    public Rect Area { get; private set; } = new(0f, 0f, 1f, 1f);

    public FirstPerson(HeldGun gun, Camera camera)
    {
        Gun = gun;
        _camera = camera;
        _hands = new Hands(gun.Transform, camera);
        if (_hands.Count == 0) _hands = null;
    }

    public bool Hidden => Gun.Hidden;

    public void Hide()
    {
        Gun.Hide();
        _hands?.Hide();
    }

    public void Show()
    {
        Gun.Show();
        _hands?.Show();
    }

    public void Release()
    {
        Show();
        Release(ref _reference);
        Release(ref _onBlack);
        Release(ref _onWhite);
        Release(ref _gunOnWhite);
        Release(ref _mask);
    }

    public void Light() => _hands?.Light();

    public void Prepare()
    {
        _blocks = Gun.Parts.ConvertAll(p =>
        {
            var block = new MaterialPropertyBlock();
            GunLighting.Fill(block, p.Renderer, p.Transform.position);
            return block;
        });
    }

    public void Draw(CommandBuffer cmd, bool hands = true)
    {
        for (var k = 0; k < _blocks.Count; k++)
        {
            var p = Gun.Parts[k];
            var matrix = p.Transform.localToWorldMatrix;
            // Pass 0 is ForwardLit in the game's shader.
            for (var i = 0; i < p.Materials.Length && i < p.Mesh.subMeshCount; i++)
                if (p.Materials[i] != null) cmd.DrawMesh(p.Mesh, matrix, p.Materials[i], i, 0, _blocks[k]);
        }
        if (hands) _hands?.Draw(cmd);
    }

    public bool CheckRecorded => _reference != null;

    public void RecordCheck(CommandBuffer cmd, FrameTargets t)
    {
        _reference = Small(t, CheckHeight);
        _onBlack = Small(t, CheckHeight);
        _onWhite = Small(t, CheckHeight);
        cmd.Blit(new RenderTargetIdentifier(t.Color), new RenderTargetIdentifier(_reference));
        DrawOn(cmd, t, 0f, _onBlack);
        DrawOn(cmd, t, 1f, _onWhite);
        _gunOnWhite = Small(t, CheckHeight);
        DrawOn(cmd, t, 1f, _gunOnWhite, false);
    }

    public void FinishCheck()
    {
        var reference = Read(_reference);
        var black = Read(_onBlack);
        var white = Read(_onWhite);
        var gunOnWhite = Read(_gunOnWhite);
        Checked = true;
        Release();
        var alpha = Matting.Alpha(black, white);
        var gun = new float[alpha.Length];
        var hands = new float[alpha.Length];
        for (var i = 0; i < alpha.Length; i++)
            (Matting.Error(white, gunOnWhite, i) > 1f ? hands : gun)[i] = alpha[i];
        var onGun = Matting.Compare(reference, black, gun).Inside;
        var onHands = Matting.Compare(reference, black, hands).Inside;
        var good = onHands.Pixels >= MinHandsPixels && onHands.Mean < MaxHandsError;
        Plugin.Logger.LogInfo(FormattableString.Invariant(
            $"{Gun.Name}: {Gun.Parts.Count} gun meshes, {_hands?.Count ?? 0} hand meshes, difference from the game: gun {onGun.Mean:F1}/255 on {onGun.Pixels} pixels, hands {onHands.Mean:F1}/255 on {onHands.Pixels} pixels")
            + (_hands == null ? "" : good ? "; hands are blurred too" : "; hands stay sharp"));
        if (good || _hands == null) return;
        _hands = null;
    }

    public bool MaskRecorded => _mask != null;

    public void RecordMask(CommandBuffer cmd, FrameTargets t)
    {
        _mask = Small(t, MaskHeight);
        DrawOn(cmd, t, Background, _mask);
    }

    public void FinishMask()
    {
        var image = Read(_mask);
        Release(ref _mask);
        Measured = true;
        var (x, y, w, h) = Pupil.CoveredArea(image.Rgb, image.Width, image.Height, Background / 2f);
        if (w <= 0f) return;
        Area = new Rect(x, y, w, h);
        Plugin.Logger.LogInfo(FormattableString.Invariant($"{Gun.Name} covers {w * h * 100f:F0}% of the screen while aiming"));
    }

    private void DrawOn(CommandBuffer cmd, FrameTargets t, float background, RenderTexture result, bool hands = true)
    {
        cmd.SetRenderTarget(new RenderTargetIdentifier(t.Sample), new RenderTargetIdentifier(t.SampleDepth));
        cmd.ClearRenderTarget(true, true, new Color(background, background, background, 1f));
        cmd.SetViewProjectionMatrices(_camera.worldToCameraMatrix, _camera.projectionMatrix);
        Draw(cmd, hands);
        cmd.Blit(new RenderTargetIdentifier(t.Sample), new RenderTargetIdentifier(result));
    }

    private static RenderTexture Small(FrameTargets t, int height) =>
        new(Math.Max(1, height * t.Color.width / t.Color.height), height, 0, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear)
        {
            hideFlags = HideFlags.HideAndDontSave
        };

    private static void Release(ref RenderTexture rt)
    {
        if (rt == null) return;
        rt.Release();
        Object.Destroy(rt);
        rt = null;
    }

    private static Image Read(RenderTexture source)
    {
        var readback = new Texture2D(source.width, source.height, TextureFormat.RGBAFloat, false, true);
        RenderTexture.active = source;
        readback.ReadPixels(new Rect(0, 0, source.width, source.height), 0, 0, false);
        RenderTexture.active = null;
        var pixels = readback.GetPixels();
        Object.Destroy(readback);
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
}
