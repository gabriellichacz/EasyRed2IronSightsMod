# Easy Red 2: realistic iron sights

This mod is a prototype: while you aim, the gun blurs the way it does for an eye looking at the target or at the front sight.

The mod is made for the game setting **Iron Sight Size: Always realistic**. It switches the game's own near blur off while you aim, so that setting can have any value.

## RealSights (prototype)

1. Install BepInEx 6 for **Unity IL2CPP, Windows x64** ([instructions](https://docs.bepinex.dev/master/articles/user_guide/installation/unity_il2cpp.html), [releases](https://builds.bepinex.dev/projects/bepinex_be)). Start the game once and close it. The first start takes a longer time.
2. Copy `RealSights.dll` to `Easy Red 2\BepInEx\plugins\`.
3. Start a single-player mission and aim. The plugin prepares itself once for each gun, as soon as you hold it, so the effect is ready when you aim.

| Key | Action |
|---|---|
| F9 | effect on / off |
| F10 | focus on the target (default) / on the front sight; with the front sight in focus, the target is blurred |
| Page Up / Page Down | blur strength in steps of 0.25; the default is 1.5, and 1.0 is physically correct for the eye position in the game |
| Home / End | blur of the rear sight only, in steps of 0.25; the default is 1.25 times the blur of the rest of the gun |
| Delete | direct sunlight on the gun while aiming: 0, 10, 30 (default), 60 or 100% as in the game. With less of it, a gun lit from behind you does not hide the target behind a bright veil; in the shade nothing changes |
| Insert | window for changing these keys |

Every one of these keys can be changed in the game. In the window, choose an action with the arrow keys, press Enter, then press the new key or mouse button (any but the left one). Backspace restores the default and Esc closes the window. If the key already belongs to another action of the mod, the two actions exchange keys. The mod does not check the game's own keys. The game also sees the keys you press, so it is best to do this while paused.

Settings are in `BepInEx\config\gabriellichacz.er2.realsights.cfg`. If the game closes while the effect is starting, the plugin will be off next time, and F9 turns it on again.

**How it works.** The plugin hides the gun in the game's image but keeps its shadow. In the same frame it draws the gun from many points of the pupil, each time over a world shifted to match, and averages the images. It does this only in the part of the screen that the gun covers. The blur, the see-through edges and the ghost ring of an aperture sight all follow from the geometry.

**Limitations of the prototype.** The hands stay sharp, because blurring them costs frame rate. `BlurHands = true` in the settings blurs them together with the gun, if the plugin can draw them the same way as the game; it checks this by itself and writes the result to `LogOutput.log`. The pupil does not react to light, and scopes are not supported. The separate rear sight blur works on guns whose rear sight is a separate part, such as the M1 Garand and the Kar98k;

## Building

You need .NET SDK 6 or newer and a game that has been started at least once with BepInEx 6.

```
dotnet build src/RealSights -c Release -p:GameDir="C:\...\Easy Red 2"
dotnet run --project tests/RealSights.Tests
```

The tests check the calculations and the key window's logic, without the game.
