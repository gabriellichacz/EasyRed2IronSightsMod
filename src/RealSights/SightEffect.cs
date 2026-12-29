using System;
using System.Diagnostics;
using UnityEngine;
using UnityEngine.Rendering;

namespace RealSights;

/// <summary>
/// While aiming: hides the gun from the game's image, then, inside the same frame, averages images of "world + gun" seen from many points of the pupil and puts the result back into the game's image.
/// </summary>
internal sealed class SightEffect
{
    private const float AimedDistance = 0.008f, BlendDistance = 0.03f; // metres from the eye to the aim point
    private const int HookTimeout = 120, WorldPoints = 16;

    private readonly FrameTargets _targets = new();
    private readonly DepthRestore _depth = new();
    private readonly Accommodation _eye = new();
    private bool _on = Plugin.Enabled.Value, _installed, _checking, _focusOnTarget = Plugin.FocusOnTarget.Value;
    private Camera _camera;
    private HeldGun _gun;
    private FirstPerson _view;
    private float _aim; // 0 = not aiming, 1 = eye at the sights
    private int _frame, _checkWait, _missed;
    private bool _drawn, _foundWide;
    private float _lastSearch, _nextSearch, _nextWide, _wideWait;
    private string _reason = "not started yet", _logged;
    private (bool Near, bool OnlyAds)? _gameBlur;

    public void Toggle()
    {
        _on = !_on;
        Plugin.Enabled.Value = _on;
        if (!_on)
        {
            Stop();
            FirstPerson.Forget();
        }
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

    public void ChangeRearSight(float by)
    {
        Plugin.RearSight.Value = Math.Clamp(Plugin.RearSight.Value + by, 0f, 4f);
        Plugin.Logger.LogInfo(FormattableString.Invariant($"Rear sight blur x{Plugin.RearSight.Value:F2}"));
    }

    /// <summary>Goes round a few values, so that they are easy to compare in the game.</summary>
    public void NextSunOnGun()
    {
        var next = 0f;
        foreach (var step in new[] { 1f, 0.6f, 0.3f, 0.1f })
            if (step > Plugin.SunOnGun.Value + 0.001f) next = step;
        Plugin.SunOnGun.Value = next;
        Plugin.Logger.LogInfo(FormattableString.Invariant($"Sunlight on the gun while aiming: {next * 100f:F0}%"));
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

        if (_aim > 0f && _view.Provisional && !_view.Hidden)
        {
            _view.Release();
            _view = new FirstPerson(_gun, _camera);
            _checkWait = 0;
        }
        // Nothing to draw: this is the usual state of the game, so it has to cost next to nothing.
        if (_aim <= 0f && _view.Checked && !_view.Hidden)
        {
            FrameHook.Draw = null;
            _eye.Rest();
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
        if (_depth.TestRecorded) _depth.FinishTest();

        var active = _aim > 0f;
        if (active && _view.Hidden && !_drawn && ++_missed > 3)
            throw new InvalidOperationException("the render step '" + Plugin.HookName.Value + "' did not run; steps seen: " + string.Join(", ", FrameHook.Seen));

        if (_drawn) _missed = 0;

        _drawn = false;

        if (active)
        {
            if (!_view.Hidden)
            {
                _gun.Refresh();
                _view.Hide();
            }
            if (_aim >= 1f) _view.CheckArea(Time.unscaledTime);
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
        {
            Drop();
            _nextSearch = Math.Min(_nextSearch, _lastSearch + 0.2f);
        }
        if (_camera == null) _reason = "the game has no main camera";
        var now = Time.unscaledTime;
        if (_camera == null || now < _nextSearch) return;
        _lastSearch = now;
        _nextSearch = now + (_gun == null ? 0.2f : 0.5f);
        // While hidden or being checked, the gun must not be swapped under our hands.
        if (_gun != null && (_view.Hidden || !_view.Checked))
        {
            _gun.Refresh();
            return;
        }

        // Without a gun, for example in a vehicle, the whole scene is searched too, but less and less often: in a
        // mission with many soldiers that search is slow enough to be felt.
        if (_gun != null) _wideWait = 0f;
        else if (_wideWait == 0f)
        {
            _wideWait = 2f;
            _nextWide = _foundWide ? now : now + _wideWait;
        }
        var wide = _gun == null && now >= _nextWide;
        if (wide)
        {
            _wideWait = Math.Min(_wideWait * 2f, 60f);
            _nextWide = now + _wideWait;
        }
        var started = Stopwatch.GetTimestamp();
        var found = HeldGun.Find(_camera, _gun, wide, out var reason);
        var took = (Stopwatch.GetTimestamp() - started) * 1000.0 / Stopwatch.Frequency;
        if (wide && (found == null || found.InScene)) Plugin.Logger.LogInfo(FormattableString.Invariant($"Searched the whole scene for the gun in {took:F1} ms: {(found == null ? "nothing" : found.Name)}"));
        if (found == null)
        {
            // A gun that hangs somewhere else is seen only by the wide search; keep it while it is near.
            if (_gun != null && _gun.DistanceFromSights(_camera.transform.position) < 0.5f) return;
            Drop();
            _reason = reason;
            return;
        }
        if (found == _gun) return;
        Drop();
        _gun = found;
        _foundWide = found.InScene;
        _view = new FirstPerson(_gun, _camera);
        _checkWait = 0;
        if (_view.Checked) return; // this kind of gun was in hand before
        if (Shader.IsKeywordEnabled("_FORWARD_PLUS"))
            Plugin.Logger.LogWarning("The game uses Forward+ rendering, so SunlightOnGun has no effect.");
        Plugin.Logger.LogInfo(FormattableString.Invariant($"Found {_gun.Name} {_gun.Place} in {took:F1} ms"));
        if (_gun.EnlargedSight)
            Plugin.Logger.LogWarning("Set 'Iron Sight Size' to 'Always realistic' in the game; the mod is made for that setting.");
    }

    /// <summary>
    /// Runs once for each kind of gun as soon as it is in hand, not when aiming. It also makes the driver prepare shaders and
    /// textures early, which would otherwise be a stutter at the first aim.
    /// </summary>
    private void Check()
    {
        if (_view.CheckRecorded)
        {
            FrameHook.Draw = null;
            _view.FinishCheck(_aim > 0f);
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
            // A sunlit gun, blurred and bright, would veil the target like a dirty window.
            _view.Prepare(1f + (Plugin.SunOnGun.Value - 1f) * _aim);
            WithoutAmbientOcclusion(cmd, () =>
            {
                if (_view.NeedsMask && _aim >= 1f) _view.RecordMask(cmd, _targets);
                if (_depth.NeedsTest && _aim >= 1f)
                {
                    _targets.SetArea(_view.Area);
                    _depth.RecordTest(cmd, _targets);
                }
                Accumulate(cmd, Plugin.Samples.Value);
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
        var rearRadius = radius * Plugin.RearSight.Value;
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

        var fast = _depth.Works;

        // The gun's part of the screen: world and gun from every pupil point.
        cmd.Blit(new RenderTargetIdentifier(t.World), sample);
        for (var i = 0; i < count; i++)
        {
            var (ux, uy) = Pupil.Point(i, count, 1f);
            t.Blend(cmd, t.World, t.Sample, 1f, FrameTargets.Region.GunWithMargin,
                Pupil.Shear(projection.m00, ux * radius, focus), Pupil.Shear(projection.m11, uy * radius, focus));
            // Walls and grass in front must still cover the gun.
            if (fast) _depth.Restore(cmd, t, t.AreaWithMargin);
            else cmd.CopyTexture(depth, sampleDepth);

            cmd.SetRenderTarget(sample, sampleDepth);
            if (fast) _depth.Limit(cmd, t, t.AreaWithMargin);
            LookFrom(ux * radius, uy * radius);
            _view.DrawWithoutRearSight(cmd);
            // A wider pupil for this part only, which blurs it more. The shift is sideways, so depth still fits.
            LookFrom(ux * rearRadius, uy * rearRadius);
            _view.DrawRearSight(cmd);
            if (fast) cmd.DisableScissorRect();

            t.Blend(cmd, t.Sample, t.Sum, Pupil.RunningWeight(i), FrameTargets.Region.Gun);
        }

        void LookFrom(float x, float y)
        {
            var p = projection;
            p.m02 -= Pupil.Shear(projection.m00, x, focus); // clip w is -z, hence the minus
            p.m12 -= Pupil.Shear(projection.m11, y, focus);
            cmd.SetViewProjectionMatrices(Matrix4x4.Translate(new Vector3(-x, -y, 0f)) * view, p);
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
