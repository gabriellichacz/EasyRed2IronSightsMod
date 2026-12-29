using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using Il2CppInterop.Runtime.Attributes;
using UnityEngine;

namespace RealSights;

[BepInPlugin("gabriellichacz.er2.realsights", "RealSights", "2.0.0")]
public sealed class Plugin : BasePlugin
{
    internal static ManualLogSource Logger;
    internal static ConfigEntry<bool> Enabled, FocusOnTarget, BlurHands;
    internal static ConfigEntry<int> Samples, ToggleKey, FocusKey, StrongerKey, WeakerKey, RearMoreKey, RearLessKey, SunKey, MenuKey;
    internal static ConfigEntry<float> PupilMm, Strength, RearSight, SunOnGun, TargetDistance;
    internal static ConfigEntry<string> HookName;

    internal static string Root => Path.Combine(Paths.BepInExRootPath, "RealSights");
    private static string RunningFile => Path.Combine(Root, "running.txt");

    public override void Load()
    {
        Logger = Log;
        Enabled = Config.Bind("General", "Enabled", true, "Effect on at start.");
        Samples = Config.Bind("Eye", "PupilPoints", 32, new ConfigDescription("Pupil points per frame. More is smoother and slower.", new AcceptableValueRange<int>(1, 64)));
        PupilMm = Config.Bind("Eye", "PupilMm", 2.4f, new ConfigDescription("Pupil diameter in millimetres.", new AcceptableValueRange<float>(1f, 8f)));
        Strength = Config.Bind("Eye", "GunBlurStrength", 1.5f, new ConfigDescription("Blur strength; 1 is physically correct for the game's eye position, which is farther from the sights than a real one.", new AcceptableValueRange<float>(0f, 4f)));
        RearSight = Config.Bind("Eye", "RearSightStrength", 1.25f, new ConfigDescription("Blur of the rear sight compared with the rest of the gun; 1 is the same.", new AcceptableValueRange<float>(0f, 4f)));
        SunOnGun = Config.Bind("Eye", "SunlightOnGun", 0.3f, new ConfigDescription("Direct sunlight on the gun while aiming; 1 is the same as in the game. A blurred gun in full sun hides the target behind a bright veil. In the shade this changes nothing.", new AcceptableValueRange<float>(0f, 1f)));
        FocusOnTarget = Config.Bind("Eye", "FocusOnTarget", true, "Look at the target (true) or at the front sight (false) when the game starts. A real shooter looks at the front sight, but then the target is blurred.");
        BlurHands = Config.Bind("Eye", "BlurHands", false, "Blur the hands together with the gun. Looks more natural, but costs frame rate.");
        TargetDistance = Config.Bind("Eye", "TargetDistance", 100f, "Focus distance in metres when looking at the target.");
        ToggleKey = Config.Bind("Keys", "Toggle", 0x78, "Effect on/off. 0x78 (120) = F9. Windows virtual-key codes.");
        FocusKey = Config.Bind("Keys", "Focus", 0x79, "Focus on the front sight / on the target. 0x79 (121) = F10.");
        StrongerKey = Config.Bind("Keys", "Stronger", 0x21, "More blur. 0x21 (33) = Page Up.");
        WeakerKey = Config.Bind("Keys", "Weaker", 0x22, "Less blur. 0x22 (34) = Page Down.");
        RearMoreKey = Config.Bind("Keys", "RearSightMore", 0x24, "More blur of the rear sight only. 0x24 (36) = Home.");
        RearLessKey = Config.Bind("Keys", "RearSightLess", 0x23, "Less blur of the rear sight only. 0x23 (35) = End.");
        SunKey = Config.Bind("Keys", "SunOnGun", 0x2E, "Next value of the sunlight on the gun: 0, 10, 30, 60, 100%. 0x2E (46) = Delete.");
        MenuKey = Config.Bind("Keys", "KeyWindow", 0x2D, "Opens the window for changing these keys in the game. 0x2D (45) = Insert.");
        HookName = Config.Bind("Advanced", "FrameHook", "LightScatteringPP", "Name of the game's render step before which the gun is drawn.");

        Directory.CreateDirectory(Root);
        if (File.Exists(RunningFile))
        {
            File.Delete(RunningFile);
            Enabled.Value = false;
            Log.LogWarning("The game closed while the effect was starting, so it is off now.");
        }

        AddComponent<Runner>();
        
        if (!Enabled.Value)
        {
            Log.LogWarning("The effect is OFF. Press " + KeyMenu.Name(ToggleKey.Value) + " to turn it on.");
        }
        else
        {
            Log.LogInfo("Ready. Aim down the sights; the gun blurs as the eye comes to the sights. Keys can be changed in the game: " + KeyMenu.Name(MenuKey.Value) + ".");
        }
    }

    /// <summary>Marks the risky first use on disk, because a native crash cannot be caught.</summary>
    internal static void MarkRisky(bool running)
    {
        if (running)
        {
            File.WriteAllText(RunningFile, "x");
        }
        else
        {
            File.Delete(RunningFile);
        }
    }
}

public sealed class Runner : MonoBehaviour
{
    private readonly bool[] _down = new bool[256];
    private SightEffect _effect;
    private (KeyBinding Binding, Action Run)[] _actions;
    private readonly HashSet<int> _bound = new();
    private KeyMenu _menu;
    private bool _windowFailed;

    public Runner(IntPtr pointer) : base(pointer)
    {
    }

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int key);

    private void LateUpdate()
    {
        try
        {
            if (_effect == null)
            {
                Setup();
            }

            var pressed = PressedKey();

            if (pressed != 0 && Application.isFocused)
            {
                var wasOpen = _menu.Open;

                if (!_menu.Press(pressed))
                {
                    foreach (var (binding, run) in _actions)
                    {
                        if (binding.Key == pressed)
                        {
                            run();
                        }
                    }
                }

                if (_menu.Open && !wasOpen)
                {
                    PressedKey(); // keys that are already held are not an answer
                }
            }

            _effect.LateUpdate();
        }
        catch (Exception e)
        {
            _effect?.Fail(e);
        }
    }

    private void Setup()
    {
        _effect = new SightEffect();
        var menuKey = Bind("Open this window", Plugin.MenuKey);

        _actions = new (KeyBinding, Action)[]
        {
            (Bind("Focus: target / front sight", Plugin.FocusKey), _effect.SwitchFocus),
            (Bind("Effect on / off", Plugin.ToggleKey), _effect.Toggle),
            (Bind("More blur", Plugin.StrongerKey), () => _effect.ChangeStrength(0.25f)),
            (Bind("Less blur", Plugin.WeakerKey), () => _effect.ChangeStrength(-0.25f)),
            (Bind("More rear sight blur", Plugin.RearMoreKey), () => _effect.ChangeRearSight(0.25f)),
            (Bind("Less rear sight blur", Plugin.RearLessKey), () => _effect.ChangeRearSight(-0.25f)),
            (Bind("Sunlight on the gun: next value", Plugin.SunKey), _effect.NextSunOnGun)
        };
        _menu = new KeyMenu(_actions.Select(a => a.Binding).Append(menuKey).ToList(), menuKey);
    }

    [HideFromIl2Cpp]
    private static KeyBinding Bind(string label, ConfigEntry<int> entry) => new(label, (int)entry.DefaultValue, () => entry.Value, key => entry.Value = key);

    private void OnGUI()
    {
        if (_menu is not { Open: true } || _windowFailed)
        {
            return;
        }

        try
        {
            KeyWindow.Draw(_menu);
        }
        catch (Exception e)
        {
            _windowFailed = true;
            Plugin.Logger.LogError("The key window cannot be shown; change the keys in the configuration file instead. " + e);
        }
    }

    /// <summary>
    /// The key that went down in this frame, or 0. Right Alt also reports left Ctrl on some layouts, so the last one wins.
    /// </summary>
    private int PressedKey()
    {
        _bound.Clear();
        foreach (var binding in _menu.Bindings) _bound.Add(binding.Key & 0xFF);
        var result = 0;
        for (var key = 1; key < _down.Length; key++)
        {
            // Outside the window only the mod's own keys matter; asking about all of them takes time in every frame.
            if (_menu.Open ? !KeyMenu.Usable(key) : !_bound.Contains(key)) continue;
            var down = (GetAsyncKeyState(key) & 0x8000) != 0;
            if (down && !_down[key]) result = key;
            _down[key] = down;
        }
        return result;
    }
}
