using System;
using System.Collections.Generic;

namespace RealSights;

/// <summary>One action of the mod with its key.</summary>
public sealed class KeyBinding
{
    public readonly string Label;
    public readonly int Default;
    private readonly Func<int> _get;
    private readonly Action<int> _set;

    public KeyBinding(string label, int defaultKey, Func<int> get, Action<int> set)
    {
        Label = label;
        Default = defaultKey;
        _get = get;
        _set = set;
    }

    public int Key
    {
        get => _get();
        set => _set(value);
    }
}

/// <summary>
/// The window for changing keys, without Unity types. It is used with the keyboard only, because the game hides and locks the mouse pointer.
/// </summary>
public sealed class KeyMenu
{
    private const int LeftMouse = 0x01, Backspace = 0x08, Enter = 0x0D, Escape = 0x1B, Up = 0x26, Down = 0x28;

    private readonly IReadOnlyList<KeyBinding> _bindings;
    private readonly KeyBinding _own;

    /// <param name="own">The binding that opens this window; it is also in the list.</param>
    public KeyMenu(IReadOnlyList<KeyBinding> bindings, KeyBinding own)
    {
        _bindings = bindings;
        _own = own;
    }

    public bool Open { get; private set; }
    public bool Waiting { get; private set; }
    public int Selected { get; private set; }
    public IReadOnlyList<KeyBinding> Bindings => _bindings;

    /// <summary>Handles a key that has just gone down. True when the window used it, so nothing else should.</summary>
    public bool Press(int key)
    {
        if (!Open)
        {
            if (key != _own.Key) return false;
            Open = true;
            return true;
        }
        if (Waiting)
        {
            // The left button fires the gun, so a click is never meant as an answer.
            if (key == LeftMouse) return true;
            Waiting = false;
            if (key != Escape) Assign(_bindings[Selected], key);
            return true;
        }
        if (key == _own.Key || key == Escape) Open = false;
        else if (key == Up) Selected = (Selected + _bindings.Count - 1) % _bindings.Count;
        else if (key == Down) Selected = (Selected + 1) % _bindings.Count;
        else if (key == Enter) Waiting = true;
        else if (key == Backspace) Assign(_bindings[Selected], _bindings[Selected].Default);
        return true;
    }

    /// <summary>A key taken from another action is exchanged, so no action is left without one.</summary>
    private void Assign(KeyBinding binding, int key)
    {
        foreach (var other in _bindings)
            if (other != binding && other.Key == key) other.Key = binding.Key;
        binding.Key = key;
    }

    /// <summary>Shift, Ctrl and Alt are reported twice: as left or right, which is kept, and in general.</summary>
    public static bool Usable(int key) => key is > 0 and < 0xE5 and not (0x10 or 0x11 or 0x12);

    public static string Name(int key) => key switch
    {
        0x01 => "Left mouse button",
        0x02 => "Right mouse button",
        0x04 => "Middle mouse button",
        0x05 => "Side mouse button 1",
        0x06 => "Side mouse button 2",
        0x08 => "Backspace",
        0x09 => "Tab",
        0x0D => "Enter",
        0x10 or 0xA0 => "Left Shift",
        0xA1 => "Right Shift",
        0x11 or 0xA2 => "Left Ctrl",
        0xA3 => "Right Ctrl",
        0x12 or 0xA4 => "Left Alt",
        0xA5 => "Right Alt",
        0x13 => "Pause",
        0x14 => "Caps Lock",
        0x20 => "Space",
        0x21 => "Page Up",
        0x22 => "Page Down",
        0x23 => "End",
        0x24 => "Home",
        0x25 => "Left arrow",
        0x26 => "Up arrow",
        0x27 => "Right arrow",
        0x28 => "Down arrow",
        0x2D => "Insert",
        0x2E => "Delete",
        >= 0x30 and <= 0x39 or >= 0x41 and <= 0x5A => ((char)key).ToString(),
        >= 0x60 and <= 0x69 => "Num " + (key - 0x60),
        0x6A => "Num *",
        0x6B => "Num +",
        0x6D => "Num -",
        0x6E => "Num .",
        0x6F => "Num /",
        >= 0x70 and <= 0x87 => "F" + (key - 0x6F),
        0xBA => ";",
        0xBB => "=",
        0xBC => ",",
        0xBD => "-",
        0xBE => ".",
        0xBF => "/",
        0xC0 => "`",
        0xDB => "[",
        0xDC => "\\",
        0xDD => "]",
        0xDE => "'",
        _ => "Key " + key
    };
}
