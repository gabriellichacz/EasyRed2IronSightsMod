using System;
using System.Linq;
using RealSights;

// Synthetic scene: a gradient world and a disc "gun" with soft edges, rendered the way the plugin does it.
const int W = 160, H = 90;
var failures = 0;

void Expect(bool ok, string name)
{
    Console.WriteLine((ok ? "ok    " : "FAIL  ") + name);
    if (!ok) failures++;
}

float Coverage(int x, int y) => Math.Clamp(30f - MathF.Sqrt((x - 80f) * (x - 80f) + (y - 45f) * (y - 45f)), 0f, 3f) / 3f;

Image Make(Func<int, int, int, float> f)
{
    var im = new Image(W, H);
    for (var y = 0; y < H; y++)
        for (var x = 0; x < W; x++)
            for (var c = 0; c < 3; c++) im.Rgb[(y * W + x) * 3 + c] = f(x, y, c);
    return im;
}

float World(int x, int y, int c) => 0.1f + 0.6f * x / W + 0.05f * c;
float GunColour(int c) => 0.03f + 0.02f * c;

var black = Make((x, y, c) => Coverage(x, y) * GunColour(c));
var white = Make((x, y, c) => Coverage(x, y) * GunColour(c) + 1f - Coverage(x, y));
var full = Make((x, y, c) => Coverage(x, y) * GunColour(c) + (1f - Coverage(x, y)) * World(x, y, c));

var alpha = Matting.Alpha(black, white);
Expect(Enumerable.Range(0, W * H).All(i => MathF.Abs(alpha[i] - Coverage(i % W, i / W)) < 1e-4f), "alpha is recovered from black and white backgrounds");

Expect(Matting.Compare(full, black, alpha).Inside.Mean < 1f, "gun drawn separately matches the full image");
var litDifferently = Make((x, y, c) => Coverage(x, y) * GunColour(c) * 3f);
Expect(Matting.Compare(full, litDifferently, alpha).Inside.Mean > 5f, "different lighting on the gun is reported");
Expect(Matting.Display(float.NaN) == 0f && Matting.Display(5f) == 255f && Matting.Display(-1f) == 0f, "display conversion survives NaN, HDR and negative values");

// Pupil: project a point the way SightEffect builds its matrices. Camera looks along -z, clip w = -z.
const float P00 = 2.1445f;
float Project(float x, float distance, float eye, float focus) =>
    (P00 * (x - eye) + Pupil.Shear(P00, eye, focus) * distance) / distance;
Expect(MathF.Abs(Project(0.01f, 0.9f, 0.0012f, 0.9f) - Project(0.01f, 0.9f, 0f, 0.9f)) < 1e-6f, "focus plane does not move with the pupil point");
Expect(MathF.Abs(Project(0f, 1e6f, 0.0012f, 0.9f) - Pupil.Shear(P00, 0.0012f, 0.9f)) < 1e-6f, "far world moves by exactly the blit shift");
var spread = (Project(0f, 0.17f, -0.0012f, 0.9f) - Project(0f, 0.17f, 0.0012f, 0.9f)) * 1728 / 2f;
Expect(MathF.Abs(MathF.Abs(spread) - Pupil.BlurPixels(0.0024f, 0.17f, 0.9f, P00, 1728)) < 0.01f, FormattableString.Invariant($"rear sight blur matches the formula ({MathF.Abs(spread):F1} px)"));
var points = Enumerable.Range(0, 16).Select(i => Pupil.Point(i, 16, 1f)).ToList();
Expect(points.All(p => p.X * p.X + p.Y * p.Y <= 1f) && MathF.Abs(points.Average(p => p.X)) < 0.06f && MathF.Abs(points.Average(p => p.Y)) < 0.06f, "pupil points fill the disc and are centred");
var mean = 0f;
for (var i = 0; i < 5; i++) mean += (i * i - mean) * Pupil.RunningWeight(i);
Expect(MathF.Abs(mean - 6f) < 1e-5f, "running blend gives the average");

var mask = Enumerable.Repeat(50f, 100 * 50 * 3).ToArray();
Expect(Pupil.CoveredArea(mask, 100, 50, 25f).Width == 0f, "empty mask covers nothing");
for (var y = 0; y < 20; y++)
    for (var x = 40; x < 60; x++) mask[(y * 100 + x) * 3] = 0f;
var area = Pupil.CoveredArea(mask, 100, 50, 25f); // margin: 8% of 50 = 4 pixels
Expect(MathF.Abs(area.X - 0.36f) < 1e-5f && area.Y == 0f && MathF.Abs(area.Width - 0.28f) < 1e-5f && MathF.Abs(area.Height - 0.48f) < 1e-5f, "covered area has a margin and stays on the screen");

var eye = new Accommodation();
eye.Update(100f, true, 0.01f);
Expect(MathF.Abs(eye.Distance - 100f) < 0.1f, "eye starts focused");
for (var i = 0; i < 25; i++) eye.Update(0.9f, false, 0.01f);
Expect(MathF.Abs(eye.Distance - 100f) < 0.1f, "focus change waits for the eye's delay");
for (var i = 0; i < 25; i++) eye.Update(0.9f, false, 0.01f);
Expect(eye.Distance > 1f && eye.Distance < 10f, "focus is on its way");
for (var i = 0; i < 200; i++) eye.Update(0.9f, false, 0.01f);
Expect(MathF.Abs(eye.Distance - 0.9f) < 0.01f, "focus reaches the front sight");
eye.Rest();
eye.Update(100f, true, 0.01f);
Expect(MathF.Abs(eye.Distance - 100f) < 0.1f, "a rested eye starts focused");

Image Depth(Func<int, float> row)
{
    var image = new Image(20, 10);
    for (var i = 0; i < image.Pixels; i++) image.Rgb[i * 3] = row(i / 20);
    return image;
}
var ground = Depth(y => 0.01f / (y + 1));
Expect(DepthMaths.IsUseful(ground) && !DepthMaths.IsUseful(Depth(_ => 0f)) && !DepthMaths.IsUseful(Depth(_ => 1f)), "only a real view is used for the depth test");
Expect(DepthMaths.IsCleared(Depth(_ => 1f)) && !DepthMaths.IsCleared(ground), "cleared depth is recognised");
Expect(DepthMaths.Describe(ground, Depth(y => y < 5 ? 1f : 0.01f / (y + 1))) == "50% right, 50% untouched", "a half restored depth is described");
Expect(DepthMaths.Same(ground, Depth(y => 0.01f / (y + 1))) && !DepthMaths.Same(ground, Depth(y => 0.01f / (10 - y))), "flipped depth is not the same");
Expect(DepthMaths.Near((0.1f, 0.05f, 0.5f, 0.3f), 0.1f, 0.05f, 0.5f, 0.3f, false) && DepthMaths.Near((0.1f, 0.65f, 0.5f, 0.3f), 0.1f, 0.05f, 0.5f, 0.3f, true)
    && !DepthMaths.Near((0.1f, 0.65f, 0.5f, 0.3f), 0.1f, 0.05f, 0.5f, 0.3f, false), "mirrored rectangle is told apart");

float[] At(float y) => new[] { 0f, y, 0.2f, 0f, 0f, 1f, 0f, 1f, 0f };
var pose = new GunPose();
pose.Measured(true, 0f);
Expect(pose.Check(At(0f), At(0f), 0f) == GunPose.Change.None, "the first check only remembers");
Expect(pose.Check(At(0f), At(0.002f), 1f) == GunPose.Change.None, "sway does not need a new measurement");
Expect(pose.Check(At(0.01f), At(0f), 1.01f) == GunPose.Change.Sights, "a moved sight counts at once");
Expect(pose.Check(new float[0], At(0f), 1.02f) == GunPose.Change.Sights, "a hidden sight counts at once");
Expect(pose.Check(At(0f), At(0.05f), 2f) == GunPose.Change.None && pose.Check(At(0f), At(0f), 2.2f) == GunPose.Change.None, "a bolt that comes back does not count");
Expect(pose.Check(At(0f), At(0.05f), 3f) == GunPose.Change.None && pose.Check(At(0f), At(0.05f), 3.05f) == GunPose.Change.None
    && pose.Check(At(0f), At(0.05f), 3.2f) == GunPose.Change.Settled, "a part that stays moved counts");
// A gun that always comes to rest somewhere else, with measurements that change nothing.
var measurements = 0;
for (var time = 10f; time < 70f; time += 0.1f)
    if (pose.Check(At(0f), At((int)time * 0.01f), time) == GunPose.Change.Settled)
    {
        measurements++;
        pose.Measured(false, time);
    }
Expect(measurements is > 1 and < 8, $"useless measurements become rare ({measurements} in a minute)");

int focusKey = 0x79, toggleKey = 0x78, menuKey = 0x2D;
var own = new KeyBinding("menu", 0x2D, () => menuKey, k => menuKey = k);
var menu = new KeyMenu(new[] { new KeyBinding("focus", 0x79, () => focusKey, k => focusKey = k), new KeyBinding("toggle", 0x78, () => toggleKey, k => toggleKey = k), own }, own);
Expect(!menu.Press(0x79) && !menu.Open, "closed window leaves keys alone");
Expect(menu.Press(0x2D) && menu.Open && menu.Press(0x0D) && menu.Waiting, "window opens and waits for a key");
menu.Press(0x01);
Expect(menu.Waiting, "left click is not an answer");
menu.Press(0x05);
Expect(focusKey == 0x05 && !menu.Waiting && menu.Open, "side mouse button is assigned");
menu.Press(0x0D);
menu.Press(0x78);
Expect(focusKey == 0x78 && toggleKey == 0x05, "a key in use is exchanged");
menu.Press(0x0D);
menu.Press(0x1B);
Expect(focusKey == 0x78 && menu.Open, "Esc cancels the change only");
menu.Press(0x08);
Expect(focusKey == 0x79, "Backspace restores the default");
menu.Press(0x26);
Expect(menu.Selected == 2, "selection wraps around");
menu.Press(0x1B);
Expect(!menu.Open, "Esc closes the window");

Console.WriteLine(failures == 0 ? "All passed" : failures + " failed");
return failures == 0 ? 0 : 1;
