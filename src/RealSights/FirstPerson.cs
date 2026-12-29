using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace RealSights;

internal sealed class FirstPerson
{
    private const int CheckHeight = 200, MaskHeight = 180, MinHandsPixels = 100, MinGunPixels = 200, MaxRechecks = 3;
    private const float MaxHandsError = 15f; // of 255; 7-9 is usual for correct hands, unlit ones are far above
    private const float Background = 50f;   // far brighter than anything on the gun

    private readonly Camera _camera;
    private Hands _hands;
    private readonly List<(Mesh Mesh, int SubMesh, Matrix4x4 Matrix, Material Material, MaterialPropertyBlock Block, bool RearSight)> _draws = new();
    private readonly List<MaterialPropertyBlock> _blocks = new();
    private readonly string _key;
    private GunPose _pose = new();
    private float _measureAfter;
    private RenderTexture _reference, _onBlack, _onWhite, _gunOnWhite, _mask;

    private static readonly Dictionary<string, (bool Hands, Rect? Area, GunPose Pose)> Known = new();

    private static readonly Dictionary<string, int> Rechecks = new();

    /// <summary>After this every gun is checked again.</summary>
    public static void Forget()
    {
        Known.Clear();
        Rechecks.Clear();
    }

    public readonly HeldGun Gun;
    public bool Checked { get; private set; }
    public bool Measured { get; private set; }

    /// <summary>The check did not see enough, so it should be repeated when the player aims.</summary>
    public bool Provisional { get; private set; }

    /// <summary>Part of the screen the gun and hands cover while aiming, 0-1 from the bottom left.</summary>
    public Rect Area { get; private set; } = new(0f, 0f, 1f, 1f);

    public FirstPerson(HeldGun gun, Camera camera)
    {
        Gun = gun;
        _camera = camera;
        if (Plugin.BlurHands.Value) _hands = new Hands(gun.Transform, camera);
        if (_hands is { Count: 0 }) _hands = null;
        _key = gun.Name + " " + Screen.width + "x" + Screen.height;
        if (!Known.TryGetValue(_key, out var known)) return;
        Checked = true;
        if (!known.Hands) _hands = null;
        if (known.Area is not { } area) return;
        Area = area;
        _pose = known.Pose;
        Measured = true;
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

    /// <summary>Collects this frame's draws once, because they are repeated for every pupil point.</summary>
    /// <param name="sun">Share of direct sunlight on the gun.</param>
    public void Prepare(float sun = 1f)
    {
        _draws.Clear();
        for (var k = 0; k < Gun.Parts.Count; k++)
        {
            var p = Gun.Parts[k];
            if (k == _blocks.Count) _blocks.Add(new MaterialPropertyBlock());
            GunLighting.Fill(_blocks[k], p.Renderer, p.Transform.position, sun);
            var matrix = p.Transform.localToWorldMatrix;
            var count = Math.Min(p.Materials.Length, p.Mesh.subMeshCount);
            for (var i = 0; i < count; i++)
                if (p.Materials[i] != null) _draws.Add((p.Mesh, i, matrix, p.Materials[i], _blocks[k], p.RearSight));
        }
        _hands?.Prepare();
    }

    public void Draw(CommandBuffer cmd, bool hands = true)
    {
        DrawGun(cmd, false);
        DrawGun(cmd, true);
        if (hands) _hands?.Draw(cmd);
    }

    /// <summary>Hands and the gun without its rear sight.</summary>
    public void DrawWithoutRearSight(CommandBuffer cmd)
    {
        DrawGun(cmd, false);
        _hands?.Draw(cmd);
    }

    public void DrawRearSight(CommandBuffer cmd) => DrawGun(cmd, true);

    public bool HasRearSight => Gun.Parts.Exists(p => p.RearSight);

    private void DrawGun(CommandBuffer cmd, bool rearSight)
    {
        // Pass 0 is ForwardLit in the game's shader.
        foreach (var d in _draws)
            if (d.RearSight == rearSight) cmd.DrawMesh(d.Mesh, d.Matrix, d.Material, d.SubMesh, 0, d.Block);
    }

    public bool CheckRecorded => _reference != null;

    public void RecordCheck(CommandBuffer cmd, FrameTargets t)
    {
        _reference = Readback.Small(t.Color, CheckHeight);
        _onBlack = Readback.Small(t.Color, CheckHeight);
        _onWhite = Readback.Small(t.Color, CheckHeight);
        cmd.Blit(new RenderTargetIdentifier(t.Color), new RenderTargetIdentifier(_reference));
        DrawOn(cmd, t, 0f, _onBlack);
        DrawOn(cmd, t, 1f, _onWhite);
        _gunOnWhite = Readback.Small(t.Color, CheckHeight);
        DrawOn(cmd, t, 1f, _gunOnWhite, false);
    }

    public void FinishCheck(bool aiming)
    {
        var reference = Readback.Read(_reference);
        var black = Readback.Read(_onBlack);
        var white = Readback.Read(_onWhite);
        var gunOnWhite = Readback.Read(_gunOnWhite);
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
            + (HasRearSight ? "" : "; rear sight not recognised, so it blurs like the rest of the gun")
            + (_hands == null ? "" : good ? "; hands are blurred too" : "; hands stay sharp"));
        var seen = onGun.Pixels >= MinGunPixels && (_hands == null || onHands.Pixels >= MinHandsPixels);
        if (!good) _hands = null;
        Rechecks.TryGetValue(_key, out var rechecks);
        // In a vehicle the gun and hands may be out of view, which says nothing about how they look.
        Provisional = !seen && (!aiming || rechecks < MaxRechecks);
        if (Provisional && aiming) Rechecks[_key] = rechecks + 1;
        if (!Provisional) Known[_key] = (good, null, null);
    }

    public bool MaskRecorded => _mask != null;
    public bool NeedsMask => !Measured && _mask == null && Time.unscaledTime >= _measureAfter;

    /// <summary>
    /// To be called every frame while aiming. A raised sight needs a new measurement; until then the whole screen is
    /// used, so nothing is cut off. Smaller changes are measured while the old area stays in use.
    /// </summary>
    public void CheckArea(float time)
    {
        if (!Measured || _mask != null) return;
        var change = _pose.Check(Gun.SightPose(), Gun.PartsPose(_camera.transform), time);
        if (change == GunPose.Change.None) return;
        // The game may have swapped one sight for another.
        Gun.Refresh();
        Measured = false;
        if (change != GunPose.Change.Sights) return;
        _measureAfter = time + 0.5f; // a sight takes a moment to unfold
        Area = new Rect(0f, 0f, 1f, 1f);
    }

    public void RecordMask(CommandBuffer cmd, FrameTargets t)
    {
        _mask = Readback.Small(t.Color, MaskHeight);
        DrawOn(cmd, t, Background, _mask);
    }

    public void FinishMask()
    {
        var image = Readback.Read(_mask);
        Release(ref _mask);
        Measured = true;
        var (x, y, w, h) = Pupil.CoveredArea(image.Rgb, image.Width, image.Height, Background / 2f);
        var area = w <= 0f ? new Rect(0f, 0f, 1f, 1f) : new Rect(x, y, w, h);
        const float same = 0.03f;
        var changed = Math.Abs(area.xMin - Area.xMin) > same || Math.Abs(area.xMax - Area.xMax) > same
                      || Math.Abs(area.yMin - Area.yMin) > same || Math.Abs(area.yMax - Area.yMax) > same;
        _pose.Measured(changed, Time.unscaledTime);
        Area = area;
        if (!Provisional) Known[_key] = (_hands != null, Area, _pose);
        if (changed) Plugin.Logger.LogInfo(FormattableString.Invariant($"{Gun.Name} covers {area.width * area.height * 100f:F0}% of the screen while aiming"));
    }

    private void DrawOn(CommandBuffer cmd, FrameTargets t, float background, RenderTexture result, bool hands = true)
    {
        cmd.SetRenderTarget(new RenderTargetIdentifier(t.Sample), new RenderTargetIdentifier(t.SampleDepth));
        cmd.ClearRenderTarget(true, true, new Color(background, background, background, 1f));
        cmd.SetViewProjectionMatrices(_camera.worldToCameraMatrix, _camera.projectionMatrix);
        Draw(cmd, hands);
        cmd.Blit(new RenderTargetIdentifier(t.Sample), new RenderTargetIdentifier(result));
    }

    private static void Release(ref RenderTexture rt)
    {
        Readback.Release(rt);
        rt = null;
    }
}
