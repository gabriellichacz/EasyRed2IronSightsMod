using System;
using SightsDiag;
using UnityEngine;
using UnityEngine.Rendering;

namespace RealSights;

/// <summary>
/// While aiming: hides the gun from the game's image, then, inside the same frame, averages images of "world + gun" seen from many points of the pupil and puts the result back into the game's image.
/// </summary>
internal sealed class SightEffect
{
    private const float AimedDistance = 0.008f, BlendDistance = 0.03f; // metres from the eye to the aim point
    private const int SearchEvery = 15, HookTimeout = 120, WorldPoints = 16;

    private readonly FrameTargets _targets = new();
    private readonly Accommodation _eye = new();
    private bool _on = Plugin.Enabled.Value, _installed, _checking, _focusOnTarget = Plugin.FocusOnTarget.Value;
    private Benchmark _benchmark;
    private Camera _camera;
    private HeldGun _gun;
    private FirstPerson _view;
    private float _aim; // 0 = not aiming, 1 = eye at the sights
    private int _frame, _checkWait, _missed;
    private bool _drawn;
    private string _reason = "not started yet", _logged;
    private (bool Near, bool OnlyAds)? _gameBlur;

    public void Toggle()
    {
        _on = !_on;
        Plugin.Enabled.Value = _on;
        if (!_on) Stop();
        _missed = 0;
        _logged = null;
        Plugin.Logger.LogInfo(_on ? "Effect on. " + Status() : "Effect off");
    }

    public void SwitchFocus()
    {
        _focusOnTarget = !_focusOnTarget;
        Plugin.Logger.LogInfo("Focus on the " + (_focusOnTarget ? "target" : "front sight"));
    }

    public void ChangeStrength(float by)
    {
        Plugin.Strength.Value = Math.Clamp(Plugin.Strength.Value + by, 0f, 4f);
        Plugin.Logger.LogInfo(FormattableString.Invariant($"Strength {Plugin.Strength.Value:F2}"));
    }

    public void StartBenchmark()
    {
        if (!_on || _view is not { Checked: true })
        {
            Plugin.Logger.LogInfo("Benchmark needs a working effect. " + Status());
            return;
        }
        _benchmark = new Benchmark();
        Plugin.Logger.LogInfo("Benchmark started, keep aiming for about 10 seconds.");
    }

    /// <summary>Why the effect does or does not work right now.</summary>
    private string Status() => !_on
        ? "The effect is off; press " + KeyMenu.Name(Plugin.ToggleKey.Value) + "."
        : "Now: " + _reason
          + (_camera != null ? ", camera " + Interop.PathOf(_camera.transform) : "")
          + (_gun != null && _camera != null ? FormattableString.Invariant($", eye {_gun.DistanceFromSights(_camera.transform.position) * 1000f:F1} mm from the sights") : "") + ".";

    private void LogStatusChange()
    {
        // Every distinct reason once in a row, at most every half a second or so.
        if (_reason == _logged || _frame % 60 != 0) return;
        _logged = _reason;
        Plugin.Logger.LogInfo(Status());
    }

    public void Fail(Exception e)
    {
        Plugin.Logger.LogError("Effect turned off: " + e);
        _on = false;
        Stop();
    }

    private void Stop()
    {
        FrameHook.Draw = null;
        _benchmark = null;
        Drop();
        RestoreGameBlur();
        Plugin.MarkRisky(false);
    }

    public void LateUpdate()
    {
        if (!_on) return;
        _frame++;
        try
        {
            FindGun();
        }
        catch (Exception e)
        {
            Drop();
            _reason = "looking for the gun failed: " + e.GetType().Name + " " + e.Message;
        }

        _aim = _gun == null ? 0f
            : Math.Clamp(1f - (_gun.DistanceFromSights(_camera.transform.position) - AimedDistance) / BlendDistance, 0f, 1f);

        if (_gun != null)
            _reason = _aim >= 1f ? "aiming with " + _gun.Name : _gun.Name + " in hand, not aiming";

        LogStatusChange();

        if (_gun == null)
        {
            FrameHook.Draw = null;
            RestoreGameBlur();
            return;
        }
        
        var focus = _focusOnTarget ? Plugin.TargetDistance.Value : _gun.FrontSightDistance(_camera.transform);
        _eye.Update(focus, _focusOnTarget, Time.deltaTime);

        if (!_view.Checked)
        {
            Check();
            return;
        }

        if (_view.MaskRecorded) _view.FinishMask();
        if (_benchmark != null && _aim >= 1f && _benchmark.Next()) _benchmark = null;

        var active = _aim > 0f && _benchmark is not { Samples: 0 };
        if (active && _view.Hidden && !_drawn && ++_missed > 3)
            throw new InvalidOperationException("the render step '" + Plugin.HookName.Value + "' did not run; steps seen: " + string.Join(", ", FrameHook.Seen));

        if (_drawn) _missed = 0;

        _drawn = false;

        if (active)
        {
            if (!_view.Hidden) _view.Hide();
            _view.Light();
            SuppressGameBlur();
            FrameHook.Draw = DrawFrame;
        }
        else
        {
            FrameHook.Draw = null;
            if (_view.Hidden) _view.Show();
            RestoreGameBlur();
        }
    }

    private void Drop()
    {
        _view?.Release();
        _view = null;
        
        // Without this an interrupted check would look like a crash at the next start of the game.
        if (_checking) Plugin.MarkRisky(false);
        _checking = false;
        _gun = null;
    }

    private void FindGun()
    {
        // Asked every frame: a menu or map camera can stay alive after the player's camera takes over.
        var camera = Camera.main;
        var changed = camera != _camera;
        _camera = camera;
        if (_gun != null && (_camera == null || changed || !_gun.Alive))
            Drop();
        if (_camera == null) _reason = "the game has no main camera";
        if (_camera == null || _frame % SearchEvery != 0) return;
        // While hidden or being checked, the gun must not be swapped under our hands.
        if (_gun != null && (_view.Hidden || !_view.Checked))
        {
            _gun.Refresh();
            return;
        }
        var found = HeldGun.Find(_camera, out var reason);
        if (found == null)
        {
            Drop();
            _reason = reason;
            return;
        }
        if (_gun != null && found.Transform == _gun.Transform)
        {
            _gun.Refresh();
            return;
        }
        Drop();
        _gun = found;
        _view = new FirstPerson(_gun, _camera);
        _checkWait = 0;
        if (_gun.EnlargedSight)
            Plugin.Logger.LogWarning("Set 'Iron Sight Size' to 'Always realistic' in the game; the mod is made for that setting.");
    }

    /// <summary>
    /// Runs once for each gun as soon as it is in hand, not when aiming. It also makes the driver prepare shaders and
    /// textures early, which would otherwise be a stutter at the first aim.
    /// </summary>
    private void Check()
    {
        if (_view.CheckRecorded)
        {
            FrameHook.Draw = null;
            _view.FinishCheck();
            Plugin.MarkRisky(false);
            _checking = false;
            RestoreGameBlur();
            _missed = 0;
            return;
        }
        if (_checkWait++ == 0)
        {
            Plugin.MarkRisky(true);
            _checking = true;
            if (!_installed) FrameHook.Install();
            _installed = true;
            SuppressGameBlur(); // it would blur the image we compare with
        }
        _view.Light();
        if (_checkWait == 5) FrameHook.Draw = DrawCheck; // the game's blur needs a moment to go
        if (_checkWait > HookTimeout)
            throw new InvalidOperationException("the render step '" + Plugin.HookName.Value + "' did not run; steps seen: " + string.Join(", ", FrameHook.Seen));
    }

    private void DrawCheck(CommandBuffer cmd)
    {
        try
        {
            if (_view == null || _view.CheckRecorded || !_gun.Alive) return;
            _targets.Update(_camera);
            _view.Prepare();
            WithoutAmbientOcclusion(cmd, () =>
            {
                _view.RecordCheck(cmd, _targets);
                // A trial run of the real thing; its result is not copied to the screen.
                Accumulate(cmd, 2);
                _targets.RestoreCamera(cmd, _camera);
            });
        }
        catch (Exception e)
        {
            Fail(e);
        }
    }

    private void DrawFrame(CommandBuffer cmd)
    {
        try
        {
            if (_view is not { Hidden: true } || !_gun.Alive) return;
            _targets.Update(_camera);
            _view.Prepare();
            WithoutAmbientOcclusion(cmd, () =>
            {
                if (!_view.Measured && !_view.MaskRecorded && _aim >= 1f) _view.RecordMask(cmd, _targets);
                Accumulate(cmd, _benchmark?.Samples ?? Plugin.Samples.Value);
                cmd.Blit(new RenderTargetIdentifier(_targets.Sum), new RenderTargetIdentifier(_targets.Color));
                _targets.RestoreCamera(cmd, _camera);
            });
            _drawn = true;
        }
        catch (Exception e)
        {
            Fail(e);
        }
    }

    private void Accumulate(CommandBuffer cmd, int count)
    {
        var t = _targets;
        t.SetArea(_view.Area);
        var radius = Plugin.PupilMm.Value * 0.0005f * Plugin.Strength.Value * _aim;
        var focus = _eye.Distance;
        var view = _camera.worldToCameraMatrix;
        var projection = _camera.projectionMatrix;
        var depth = new RenderTargetIdentifier(t.Depth);
        var sample = new RenderTargetIdentifier(t.Sample);
        var sampleDepth = new RenderTargetIdentifier(t.SampleDepth);

        cmd.Blit(new RenderTargetIdentifier(t.Color), new RenderTargetIdentifier(t.World));

        // Whole screen: the world is far compared with the pupil, so seen from another point it only shifts.
        cmd.Blit(new RenderTargetIdentifier(t.World), new RenderTargetIdentifier(t.Sum));
        if (Pupil.Shear(projection.m11, radius, focus) * t.Color.height > 0.5f)
            for (var i = 0; i < WorldPoints; i++)
            {
                var (x, y) = Pupil.Point(i, WorldPoints, radius);
                t.Blend(cmd, t.World, t.Sum, Pupil.RunningWeight(i + 1), FrameTargets.Region.Screen,
                    Pupil.Shear(projection.m00, x, focus), Pupil.Shear(projection.m11, y, focus));
            }

        // A sharp gun everywhere, for parts that leave the measured area for a moment, such as a moving bolt.
        cmd.CopyTexture(depth, sampleDepth);
        cmd.SetRenderTarget(new RenderTargetIdentifier(t.Sum), sampleDepth);
        cmd.SetViewProjectionMatrices(view, projection);
        _view.Draw(cmd);

        // The gun's part of the screen: world and gun from every pupil point.
        cmd.Blit(new RenderTargetIdentifier(t.World), sample);
        for (var i = 0; i < count; i++)
        {
            var (ux, uy) = Pupil.Point(i, count, 1f);
            t.Blend(cmd, t.World, t.Sample, 1f, FrameTargets.Region.GunWithMargin,
                Pupil.Shear(projection.m00, ux * radius, focus), Pupil.Shear(projection.m11, uy * radius, focus));
            cmd.CopyTexture(depth, sampleDepth); // walls in front still cover the gun

            var p = projection;
            p.m02 -= Pupil.Shear(projection.m00, ux * radius, focus); // clip w is -z, hence the minus
            p.m12 -= Pupil.Shear(projection.m11, uy * radius, focus);
            cmd.SetRenderTarget(sample, sampleDepth);
            cmd.SetViewProjectionMatrices(Matrix4x4.Translate(new Vector3(-ux * radius, -uy * radius, 0f)) * view, p);
            _view.Draw(cmd);

            t.Blend(cmd, t.Sample, t.Sum, Pupil.RunningWeight(i), FrameTargets.Region.Gun);
        }
    }

    /// <summary>The occlusion texture was made without the gun, so it would print the world behind onto it.</summary>
    private static void WithoutAmbientOcclusion(CommandBuffer cmd, Action draw)
    {
        const string keyword = "_SCREEN_SPACE_OCCLUSION";
        var on = Shader.IsKeywordEnabled(keyword);
        if (on) cmd.DisableShaderKeyword(keyword);
        draw();
        if (on) cmd.EnableShaderKeyword(keyword);
    }

    private void SuppressGameBlur()
    {
        if (_gameBlur != null) return;
        var volume = Interop.FindType(Interop.GameAssembly, "VolumeGUI");
        _gameBlur = ((bool)Interop.Get(volume, null, "dofNearActive"), (bool)Interop.Get(volume, null, "dofNearOnlyAds"));
        if (_gameBlur.Value.Near) SetGameBlur(false, _gameBlur.Value.OnlyAds);
    }

    private void RestoreGameBlur()
    {
        if (_gameBlur is { Near: true } old) SetGameBlur(true, old.OnlyAds);
        _gameBlur = null;
    }

    private static void SetGameBlur(bool near, bool onlyAds) =>
        Interop.FindType(Interop.GameAssembly, "VolumeGUI").GetMethod("SetDOFNearEnabled", new[] { typeof(bool), typeof(bool) })
            .Invoke(null, new object[] { near, onlyAds });
}
