using System.Globalization;

namespace Sarunio.Core.Input;

[Flags]
public enum KeyModifiers
{
    None = 0,
    Ctrl = 1,
    Alt = 2,
    Shift = 4,
    Win = 8,
}

/// <summary>
/// A key, a key with modifiers such as Ctrl+Shift+F9, or a side button of the mouse, that the user holds or taps to
/// talk while another app is in front. Any key works, also F13 to F24, which Stream Decks and macro pads often send.
/// </summary>
/// <param name="Code">Windows virtual-key code, or 1 and 2 for the back and forward side buttons of the mouse.</param>
/// <param name="Modifiers">Exactly these must be held too; none when the key is a modifier itself, such as Right Ctrl.</param>
public sealed record TalkKey(int Code, KeyModifiers Modifiers = KeyModifiers.None, bool IsMouseButton = false)
{
    /// <summary>Stored names of keys, and how the user reads them. Other keys are stored by their code.</summary>
    private static readonly Dictionary<int, (string Id, string Name)> Names = CreateNames();

    private static readonly KeyModifiers[] ModifierOrder = [KeyModifiers.Ctrl, KeyModifiers.Alt, KeyModifiers.Shift, KeyModifiers.Win];

    /// <summary>As it is stored in the settings, for example Ctrl+Shift+F9, F13, RightCtrl or Mouse4.</summary>
    public string Id => Join(IsMouseButton ? $"Mouse{Code + 3}" : Names.TryGetValue(Code, out var name) ? name.Id : $"0x{Code:X2}");

    /// <summary>As the user reads it.</summary>
    public string Name => IsMouseButton
        ? Code == 1 ? "Mouse side button (back)" : "Mouse side button (forward)"
        : Join(Names.TryGetValue(Code, out var name) ? name.Name : $"Key {Code}");

    /// <summary>Shift, Ctrl, Alt and Windows, left or right; these alone only count as a key without other modifiers.</summary>
    public static bool IsModifier(int code) => code is 0x10 or 0x11 or 0x12 or (>= 0xA0 and <= 0xA5) or 0x5B or 0x5C;

    /// <summary>Which modifier a key is; none for other keys.</summary>
    public static KeyModifiers ModifierOf(int code) => code switch
    {
        0x11 or 0xA2 or 0xA3 => KeyModifiers.Ctrl,
        0x12 or 0xA4 or 0xA5 => KeyModifiers.Alt,
        0x10 or 0xA0 or 0xA1 => KeyModifiers.Shift,
        0x5B or 0x5C => KeyModifiers.Win,
        _ => KeyModifiers.None,
    };

    /// <summary>A key as it was pressed. Modifiers are left out for a modifier key and a mouse button.</summary>
    public static TalkKey Of(int code, KeyModifiers modifiers, bool isMouseButton = false) =>
        new(code, isMouseButton || IsModifier(code) ? KeyModifiers.None : modifiers, isMouseButton);

    /// <returns>Null for no key or one that cannot be read.</returns>
    public static TalkKey? Parse(string? id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return null;
        }

        var parts = id.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
        {
            return null;
        }

        var modifiers = KeyModifiers.None;
        foreach (var part in parts[..^1])
        {
            if (!Enum.TryParse<KeyModifiers>(part, ignoreCase: true, out var modifier) || modifier == KeyModifiers.None || !Enum.IsDefined(modifier))
            {
                return null;
            }

            modifiers |= modifier;
        }

        var key = parts[^1];
        if (key.Equals("Mouse4", StringComparison.OrdinalIgnoreCase) || key.Equals("Mouse5", StringComparison.OrdinalIgnoreCase))
        {
            return Of(key[^1] - '3', modifiers, isMouseButton: true);
        }

        if (key.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            && int.TryParse(key[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var code) && code is > 0 and < 0xFF)
        {
            return Of(code, modifiers);
        }

        foreach (var (known, name) in Names)
        {
            if (name.Id.Equals(key, StringComparison.OrdinalIgnoreCase))
            {
                return Of(known, modifiers);
            }
        }

        return null;
    }

    private string Join(string key) =>
        string.Concat(ModifierOrder.Where(m => Modifiers.HasFlag(m)).Select(m => m + "+")) + key;

    private static Dictionary<int, (string, string)> CreateNames()
    {
        var names = new Dictionary<int, (string, string)>
        {
            [0x08] = ("Backspace", "Backspace"), [0x09] = ("Tab", "Tab"), [0x0D] = ("Enter", "Enter"), [0x13] = ("Pause", "Pause"),
            [0x14] = ("CapsLock", "Caps Lock"), [0x1B] = ("Esc", "Esc"), [0x20] = ("Space", "Space"), [0x21] = ("PageUp", "Page Up"),
            [0x22] = ("PageDown", "Page Down"), [0x23] = ("End", "End"), [0x24] = ("Home", "Home"), [0x25] = ("Left", "Left arrow"),
            [0x26] = ("Up", "Up arrow"), [0x27] = ("Right", "Right arrow"), [0x28] = ("Down", "Down arrow"), [0x2C] = ("PrintScreen", "Print Screen"),
            [0x2D] = ("Insert", "Insert"), [0x2E] = ("Delete", "Delete"), [0x5B] = ("LeftWin", "Left Windows"), [0x5C] = ("RightWin", "Right Windows"),
            [0x5D] = ("Menu", "Menu"), [0x6A] = ("NumMultiply", "Num *"), [0x6B] = ("NumPlus", "Num +"), [0x6D] = ("NumMinus", "Num -"),
            [0x6E] = ("NumDecimal", "Num ."), [0x6F] = ("NumDivide", "Num /"), [0x90] = ("NumLock", "Num Lock"), [0x91] = ("ScrollLock", "Scroll Lock"),
            [0xA0] = ("LeftShift", "Left Shift"), [0xA1] = ("RightShift", "Right Shift"), [0xA2] = ("LeftCtrl", "Left Ctrl"),
            [0xA3] = ("RightCtrl", "Right Ctrl"), [0xA4] = ("LeftAlt", "Left Alt"), [0xA5] = ("RightAlt", "Right Alt"),
        };
        for (var i = 0; i < 24; i++)
        {
            names[0x70 + i] = ($"F{i + 1}", $"F{i + 1}");
        }

        for (var i = 0; i < 10; i++)
        {
            names[0x30 + i] = ($"{i}", $"{i}");
            names[0x60 + i] = ($"Num{i}", $"Num {i}");
        }

        for (var c = 'A'; c <= 'Z'; c++)
        {
            names[c] = ($"{c}", $"{c}");
        }

        return names;
    }
}
