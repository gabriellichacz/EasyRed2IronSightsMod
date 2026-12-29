using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using UnityEngine;

namespace SightsDiag;

[BepInPlugin("gabriellichacz.er2.sightsdiag", "SightsDiag", "0.2.1")]
public sealed class Plugin : BasePlugin
{
    internal static ManualLogSource Logger;
    internal static ConfigEntry<int> Key, CaptureHeight;
    internal static ConfigEntry<bool> RunSeparation, RunHook;

    public override void Load()
    {
        Logger = Log;
        Key = Config.Bind("General", "VirtualKey", 0x77, "Windows virtual-key code that starts the diagnostics. 0x77 (119) = F8.");
        CaptureHeight = Config.Bind("General", "CaptureHeight", 540,
            new ConfigDescription("Height of the test images in pixels.", new AcceptableValueRange<int>(180, 2160)));
        RunSeparation = Config.Bind("Tests", "Separation", true, "Render the gun and the world separately and compare. Turn off if the game crashes on it.");
        RunHook = Config.Bind("Tests", "FrameHook", true, "Check whether the plugin can get inside the rendered frame. Turn off if the game crashes on it.");
        CrashGuard.Recover(Log);
        AddComponent<DiagRunner>();
        Log.LogInfo("Ready. Aim down the sights and press the diagnostics key (F8 by default).");
    }
}

public sealed class DiagRunner : MonoBehaviour
{
    // Frames per step. A native crash can come a few frames after its cause, so steps are kept apart.
    private const int StepFrames = 5, HookFrames = 30;

    private readonly Queue<(string Title, Action Body, int Frames)> _steps = new();
    private bool _keyWasDown;
    private int _wait;
    private string _folder;
    private Report _report;
    private HookProbe _hook;

    public DiagRunner(IntPtr pointer) : base(pointer)
    {
    }

    // Windows API instead of UnityEngine.Input, which throws when a game uses only the new Input System.
    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int key);

    // After Update, so the gun and the camera already have this frame's pose.
    private void LateUpdate()
    {
        try
        {
            if (_report != null) Step();
            var down = (GetAsyncKeyState(Plugin.Key.Value) & 0x8000) != 0;
            if (down && !_keyWasDown && _report == null && Application.isFocused) Begin();
            _keyWasDown = down;
        }
        catch (Exception e)
        {
            Plugin.Logger.LogError(e);
            _report?.Dispose();
            _report = null;
            _steps.Clear();
            CrashGuard.Leave();
        }
    }

    private void Begin()
    {
        _folder = Path.Combine(Paths.BepInExRootPath, "SightsDiag", DateTime.Now.ToString("yyyyMMdd_HHmmss"));
        Directory.CreateDirectory(_folder);
        _report = new Report(Path.Combine(_folder, "report.txt"), Plugin.Logger);
        _report.Line("SightsDiag 0.2.1, " + DateTime.Now.ToString("s"));
        Plugin.Logger.LogInfo("Diagnostics started, keep aiming until the log says Done.");

        Add("Screenshot", () =>
        {
            ScreenCapture.CaptureScreenshot(Path.Combine(_folder, "0_screen.png"));
            _report.Line("0_screen.png: the image as the player sees it");
        });
        foreach (var (title, body) in SceneReport.Steps(_report)) Add(title, body);
        if (Plugin.RunSeparation.Value)
        {
            Add("Render to texture", () => SeparationTest.Probe(_report));
            Add("Separation test", () => SeparationTest.Run(_report, _folder, Plugin.CaptureHeight.Value));
        }
        foreach (var (title, body) in SceneReport.LateSteps(_report)) Add(title, body);
        if (Plugin.RunHook.Value)
        {
            Add("Frame hook test", () =>
            {
                _hook = new HookProbe();
                _hook.Start(_report);
            }, HookFrames);
            Add("Frame hook result", () =>
            {
                _hook?.Stop(_report);
                _hook = null;
            });
        }
        _wait = 0;
    }

    private void Add(string title, Action body, int frames = StepFrames) => _steps.Enqueue((title, body, frames));

    private void Step()
    {
        if (_wait-- > 0) return;
        CrashGuard.Leave();
        if (_steps.Count == 0)
        {
            Finish();
            return;
        }
        var step = _steps.Dequeue();
        if (CrashGuard.IsSkipped(step.Title))
        {
            _report.Line();
            _report.Line("=== " + step.Title + " === SKIPPED: the game crashed on it before");
            _wait = 0;
            return;
        }
        _wait = step.Frames;
        CrashGuard.Enter(step.Title);
        _report.Section(step.Title, step.Body);
    }

    private void Finish()
    {
        _report.Line();
        _report.Line("END");
        _report.Dispose();
        _report = null;
        CrashGuard.Pack(_folder);
        Plugin.Logger.LogInfo("Done: " + _folder + ".zip");
    }
}
