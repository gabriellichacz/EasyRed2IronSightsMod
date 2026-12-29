using UnityEngine;

namespace RealSights;

/// <summary>Draws the key window. Kept apart, so a game without Unity's simple UI only loses the picture.</summary>
internal static class KeyWindow
{
    private const float Width = 520f, Row = 26f, Pad = 14f;

    public static void Draw(KeyMenu menu)
    {
        var old = GUI.matrix;

        // Sizes are for a screen 720 high.
        var scale = Screen.height / 720f;
        GUI.matrix = Matrix4x4.Scale(new Vector3(scale, scale, 1f));
        var height = Row * (menu.Bindings.Count + 3) + Pad * 2f;
        var x = (Screen.width / scale - Width) / 2f;
        var y = (720f - height) / 2f;

        // One box is half transparent; three make the text readable on any background.
        for (var i = 0; i < 2; i++) GUI.Box(new Rect(x, y, Width, height), "");

        GUI.Box(new Rect(x, y, Width, height), "RealSights: keys");
        y += Pad + Row;

        for (var i = 0; i < menu.Bindings.Count; i++, y += Row)
        {
            var selected = i == menu.Selected;
            if (selected) GUI.Box(new Rect(x + Pad / 2f, y - 2f, Width - Pad, Row), "");
            GUI.Label(new Rect(x + Pad, y, 300f, Row), (selected ? "> " : "   ") + menu.Bindings[i].Label);
            GUI.Label(new Rect(x + 320f, y, Width - 320f - Pad, Row),
                selected && menu.Waiting ? "press a new key..." : KeyMenu.Name(menu.Bindings[i].Key));
        }

        GUI.Label(new Rect(x + Pad, y + Row / 2f, Width - Pad * 2f, Row), menu.Waiting
            ? "Any key or mouse button except the left one. Esc: cancel"
            : "Arrows: select    Enter: change    Backspace: default    Esc: close");
        
        GUI.matrix = old;
    }
}
