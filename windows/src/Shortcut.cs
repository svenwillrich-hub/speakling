using System;
using System.Collections.Generic;
using System.Linq;

namespace Speakling;

[Flags]
public enum Mods { None = 0, Ctrl = 1, Win = 2, Alt = 4, Shift = 8 }

/// <summary>Tastenkürzel aus Zusatztasten und höchstens einer weiteren Taste. „Ctrl+Win“ geht also auch.</summary>
public sealed class Shortcut
{
    public Mods Mods { get; }
    public int Key { get; } // Virtual-Key-Code, 0 = nur Zusatztasten

    public Shortcut(Mods mods, int key) { Mods = mods; Key = key; }

    /// <summary>Verhindert Kürzel, die normales Tippen stören.</summary>
    public bool Usable =>
        Key == 0 ? Count(Mods) >= 2
        : (Key >= 0x70 && Key <= 0x87) || (Mods & (Mods.Ctrl | Mods.Win | Mods.Alt)) != 0;

    static int Count(Mods m) => All.Count(x => (m & x.Item1) != 0);

    static readonly (Mods, string, string)[] All =
    {
        (Mods.Ctrl, "Ctrl", "Strg"), (Mods.Win, "Win", "Windows"), (Mods.Alt, "Alt", "Alt"), (Mods.Shift, "Shift", "Umschalt"),
    };

    public static Mods ModOf(int vk) => vk switch
    {
        0x11 or 0xA2 or 0xA3 => Mods.Ctrl,
        0x5B or 0x5C => Mods.Win,
        0x12 or 0xA4 or 0xA5 => Mods.Alt,
        0x10 or 0xA0 or 0xA1 => Mods.Shift,
        _ => Mods.None,
    };

    static string KeyName(int vk) => vk switch
    {
        >= 0x30 and <= 0x39 or >= 0x41 and <= 0x5A => ((char)vk).ToString(),
        >= 0x70 and <= 0x87 => "F" + (vk - 0x6F),
        0x20 => "Leertaste",
        _ => "Taste" + vk,
    };

    static int KeyOf(string s)
    {
        if (s.Length == 1 && char.IsLetterOrDigit(s[0]) && s[0] < 128) return char.ToUpperInvariant(s[0]);
        if (s == "Leertaste") return 0x20;
        if (s.StartsWith("F") && int.TryParse(s.Substring(1), out var f) && f is >= 1 and <= 24) return 0x6F + f;
        if (s.StartsWith("Taste") && int.TryParse(s.Substring(5), out var vk) && vk is > 0 and < 255) return vk;
        return 0;
    }

    public static Shortcut Parse(string text, string fallback)
    {
        var mods = Mods.None;
        var key = 0;
        foreach (var part in (text ?? "").Split('+').Select(p => p.Trim()))
        {
            var m = All.FirstOrDefault(x => x.Item2 == part).Item1;
            if (m != Mods.None) mods |= m; else key = KeyOf(part);
        }
        var s = new Shortcut(mods, key);
        return s.Usable || text == fallback ? s : Parse(fallback, fallback);
    }

    string Join(Func<(Mods, string, string), string> name, string glue)
    {
        var parts = All.Where(x => (Mods & x.Item1) != 0).Select(name).ToList();
        if (Key != 0) parts.Add(KeyName(Key));
        return string.Join(glue, parts);
    }

    public override string ToString() => Join(x => x.Item2, "+");
    public string Display => Join(x => x.Item3, " + ");
    public bool Same(Shortcut o) => Mods == o.Mods && Key == o.Key;
}
