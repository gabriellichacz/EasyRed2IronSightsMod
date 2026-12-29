# Easy Red 2: realistic iron sights

This mod brings the eye and iron sight behaviour of the RealIronSights project to Easy Red 2. The repository holds two plugins:

- **RealSights**: a prototype of the mod. While you aim, the gun blurs the way it does for an eye looking at the target or at the front sight.
- **SightsDiag**: a diagnostic tool that does not change the game.

The mod is made for the game setting **Iron Sight Size: Always realistic**. It switches the game's own near blur off while you aim, so that setting can have any value. MSAA must be off.

## RealSights (prototype)

1. Install BepInEx 6 (see [SightsDiag](#sightsdiag), step 1) and copy `RealSights.dll` to `Easy Red 2\BepInEx\plugins\`.
2. Start a single-player mission and aim. The plugin prepares itself once for each gun, as soon as you hold it, so the effect is ready when you aim.

| Key | Action |
|---|---|
| F9 | effect on / off |
| F10 | focus on the target (default) / on the front sight; with the front sight in focus, the target is blurred |
| F11 | measure the frame rate: without the effect and with 16, 32, 48 and 64 pupil points (about 10 s of aiming) |
| Page Up / Page Down | blur strength in steps of 0.25; the default is 1.75, and 1.0 is physically correct for the eye position in the game |
| Insert | window for changing these keys |

Every one of these keys can be changed in the game. In the window, choose an action with the arrow keys, press Enter, then press the new key or mouse button (any but the left one). Backspace restores the default and Esc closes the window. If the key already belongs to another action of the mod, the two actions exchange keys. The mod does not check the game's own keys. The game also sees the keys you press, so it is best to do this while paused.

The measurement is saved to `BepInEx\RealSights\benchmark.txt`. Settings are in `BepInEx\config\gabriellichacz.er2.realsights.cfg`. If the game closes while the effect is starting, the plugin will be off next time, and F9 turns it on again.

**How it works.** The plugin hides the gun in the game's image but keeps its shadow. In the same frame it draws the gun from many points of the pupil, each time over a world shifted to match, and averages the images. It does this only in the part of the screen that the gun covers. The blur, the see-through edges and the ghost ring of an aperture sight all follow from the geometry.

**Limitations of the prototype.** The hands blur together with the gun only if the plugin can draw them the same way as the game; it checks this by itself and writes the result to `LogOutput.log`. The pupil does not react to light, and scopes are not supported.

## SightsDiag

1. Install BepInEx 6 for **Unity IL2CPP, Windows x64** ([instructions](https://docs.bepinex.dev/master/articles/user_guide/installation/unity_il2cpp.html), [package for Easy Red 2](https://www.nexusmods.com/easyred2/mods/37)). Start the game once and close it. The first start takes a long time.
2. Copy `SightsDiag.dll` to `Easy Red 2\BepInEx\plugins\`.
3. Start a **single-player** mission, take a gun, aim down the sights and press **F8**. Keep aiming until `Done` appears in the BepInEx console. F8 also toggles the game's FPS counter, which does no harm.
4. The result is `Easy Red 2\BepInEx\SightsDiag\<date>.zip`.

Two runs while aiming in good light are enough: one gun with an aperture sight, such as the M1 Garand, and one with a notch sight, such as the Kar98k.

If the game closes, start it again and repeat the run. The plugin will skip the step at which the game closed, and it packs the report of the interrupted run into a zip by itself. Skipped steps are listed in `BepInEx\SightsDiag\skip.txt`; delete that file to try them again.

### What the result contains

`report.txt` contains:

- the Unity and game versions, cameras, layers, URP features and image effects,
- the gun's aiming fields and the position of its parts relative to the eye,
- materials and shaders of the gun and of objects close to the camera, such as the hands,
- names in the game's code related to sight blur,
- the **separation test**, with a conclusion at the end of the section,
- the result of the attempt to run code while a frame is being rendered, with the order of the steps.

| Image | Content |
|---|---|
| `0_screen` | the screen as the player sees it |
| `1_full` | the normal scene without final effects |
| `2_world_without_gun` | the world with the gun hidden |
| `3_gun_only`, `4_gun_alpha` | the gun alone and its mask |
| `5_composite` | the world and the gun put back together |
| `6_difference_x8` | the difference between 5 and 1, amplified 8 times; darker is better |

The separation test renders everything in one frame with the game's cameras and then restores the settings it changed. The gun drawn alone gets the player's shadow but not the shadows of the rest of the world, so the difference inside the gun can be larger under a tree, for example.

### Settings

The first start creates `BepInEx\config\gabriellichacz.er2.sightsdiag.cfg` with the key, the image height and switches for both rendering tests.

## Building

You need .NET SDK 6 or newer and a game that has been started at least once with BepInEx 6.

```
dotnet build src/RealSights -c Release -p:GameDir="C:\...\Easy Red 2"
dotnet build src/SightsDiag -c Release -p:GameDir="C:\...\Easy Red 2"
dotnet run --project tests/SightsDiag.Tests
```

The tests check the calculations, the key window's logic and PNG writing, without the game.
