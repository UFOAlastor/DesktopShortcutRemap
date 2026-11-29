using System;
using System.Collections.Generic;

namespace DesktopShortcutRemap
{
    public sealed class MappingRule
    {
        public string From { get; set; }
        public string To { get; set; }

        internal static string Display(string text)
        {
            string[] parts = text.Split('+');
            for (int i = 0; i < parts.Length; i++)
            {
                string part = parts[i].Trim();
                if (i < parts.Length - 1 || Chord.ModifierMask(part) != Modifiers.None)
                {
                    if (part.StartsWith("Left", StringComparison.OrdinalIgnoreCase)) part = Ui.Format("LeftModifier", part.Substring(4));
                    else if (part.StartsWith("Right", StringComparison.OrdinalIgnoreCase)) part = Ui.Format("RightModifier", part.Substring(5));
                }
                else
                {
                    switch (part.ToUpperInvariant())
                    {
                        case "MOUSE1": part = Ui.Get("Mouse1"); break;
                        case "MOUSE2": part = Ui.Get("Mouse2"); break;
                        case "MOUSE3": part = Ui.Get("Mouse3"); break;
                        case "MOUSE4": part = Ui.Get("Mouse4"); break;
                        case "MOUSE5": part = Ui.Get("Mouse5"); break;
                    }
                }
                parts[i] = part;
            }
            return String.Join(" + ", parts);
        }

        internal static MappingRule[] Defaults(int side)
        {
            var rules = new List<MappingRule>();
            foreach (char key in "AXCVZFSPNOB")
                rules.Add(new MappingRule { From = "LeftAlt+" + key, To = "Ctrl+" + key });
            rules.Add(new MappingRule { From = side == 1 ? "Mouse4" : "Mouse5", To = "Win+Tab" });
            return rules.ToArray();
        }
    }

    // Configuration parsing and conflict detection happen off the input thread.
    internal sealed class Chord
    {
        internal static readonly string[] Families = { "Alt", "Ctrl", "Shift", "Win" };
        private static readonly Dictionary<string, int> KeysByName = BuildKeys();
        internal readonly int Key;
        private readonly int[] sides = new int[4]; // 0 absent, 1 left, 2 right, 3 either

        private Chord(int key) { Key = key; }

        internal static string[] KeyNames(bool trigger = false)
        {
            var names = new List<string>(KeysByName.Keys);
            if (trigger)
                foreach (string family in Families)
                    foreach (string prefix in new[] { "", "Left", "Right" }) names.Add(prefix + family);
            names.Sort(StringComparer.OrdinalIgnoreCase);
            return names.ToArray();
        }

        internal static Modifiers ModifierMask(string text)
        {
            string name = (text ?? "").Trim();
            for (int f = 0; f < Families.Length; f++)
            {
                int side;
                if (String.Equals(name, Families[f], StringComparison.OrdinalIgnoreCase)) side = 3;
                else if (String.Equals(name, "Left" + Families[f], StringComparison.OrdinalIgnoreCase)) side = 1;
                else if (String.Equals(name, "Right" + Families[f], StringComparison.OrdinalIgnoreCase)) side = 2;
                else continue;
                return (Modifiers)(side << (f * 2));
            }
            return Modifiers.None;
        }

        private static Dictionary<string, int> BuildKeys()
        {
            var names = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (int key = 'A'; key <= 'Z'; key++) names.Add(((char)key).ToString(), key);
            for (int key = '0'; key <= '9'; key++) names.Add(((char)key).ToString(), key);
            for (int key = 1; key <= 24; key++) names.Add("F" + key, 0x6F + key);
            for (int key = 0; key <= 9; key++) names.Add("NumPad" + key, 0x60 + key);
            foreach (var pair in new Dictionary<string, int> {
                { "Backspace", 8 }, { "Tab", 9 }, { "Enter", 13 }, { "Escape", 27 }, { "Space", 32 },
                { "PageUp", 33 }, { "PageDown", 34 }, { "End", 35 }, { "Home", 36 }, { "Left", 37 },
                { "Up", 38 }, { "Right", 39 }, { "Down", 40 }, { "Insert", 45 }, { "Delete", 46 },
                { "Multiply", 106 }, { "Add", 107 }, { "Subtract", 109 }, { "Decimal", 110 }, { "Divide", 111 },
                { "VolumeMute", 173 }, { "VolumeDown", 174 }, { "VolumeUp", 175 }, { "MediaNextTrack", 176 },
                { "MediaPreviousTrack", 177 }, { "MediaPlayPause", 179 },
                { "Semicolon", 186 }, { "Equals", 187 }, { "Comma", 188 }, { "Minus", 189 },
                { "Period", 190 }, { "Slash", 191 }, { "Backtick", 192 }, { "LeftBracket", 219 },
                { "Backslash", 220 }, { "RightBracket", 221 }, { "Quote", 222 }, { "OEM102", 226 } })
                names.Add(pair.Key, pair.Value);
            names.Add("Mouse1", (int)PressKey.MouseLeft);
            names.Add("Mouse2", (int)PressKey.MouseRight);
            names.Add("Mouse3", (int)PressKey.Middle);
            names.Add("Mouse4", (int)PressKey.X1);
            names.Add("Mouse5", (int)PressKey.X2);
            return names;
        }

        internal static string NameFor(int key)
        {
            foreach (var pair in KeysByName) if (pair.Value == key) return pair.Key;
            return null;
        }

        internal static bool[] SupportedKeyboard()
        {
            var keys = new bool[256];
            foreach (int key in KeysByName.Values) if (key < 256) keys[key] = true;
            return keys;
        }

        internal static Chord Parse(string text)
        {
            var parts = (text ?? "").Trim().Split('+');
            int key;
            if (!KeysByName.TryGetValue(parts[parts.Length - 1].Trim(), out key))
                throw new ArgumentException(Ui.Get("InvalidKey"));
            var chord = new Chord(key);
            for (int i = 0; i < parts.Length - 1; i++)
            {
                string part = parts[i].Trim();
                Modifiers mask = ModifierMask(part);
                if (mask == Modifiers.None) throw new ArgumentException(Ui.Format("InvalidModifier", part));
                for (int f = 0; f < Families.Length; f++)
                {
                    int side = ((int)mask >> (2 * f)) & 3;
                    if (side == 0) continue;
                    if (chord.sides[f] != 0) throw new ArgumentException(Ui.Format("InvalidModifier", part));
                    chord.sides[f] = side;
                    break;
                }
            }
            return chord;
        }

        internal bool Matches(Modifiers modifiers)
        {
            for (int f = 0; f < sides.Length; f++)
            {
                int held = ((int)modifiers >> (f * 2)) & 3;
                if (held != sides[f] && !(sides[f] == 3 && held != 0)) return false;
            }
            return true;
        }

        internal Modifiers OutputModifiers(Modifiers held)
        {
            int result = 0;
            for (int f = 0; f < sides.Length; f++)
            {
                int side = sides[f], shift = f * 2;
                if (side == 3)
                {
                    side = ((int)held >> shift) & 3;
                    if (side == 0) side = 1;
                }
                result |= side << shift;
            }
            return (Modifiers)result;
        }
    }

    internal sealed class MappingTable
    {
        private readonly Chord[][] keys = new Chord[(int)PressKey.MouseRight + 1][];
        private readonly Chord[] taps = new Chord[1 + (int)Modifiers.RightWin];

        internal MappingTable(MappingRule[] rules)
        {
            if (rules == null) throw new ArgumentException(Ui.Get("NoMappings"));
            foreach (var rule in rules)
            {
                if (rule == null) throw new ArgumentException(Ui.Get("NoRule"));
                var to = Chord.Parse(rule.To);
                Modifiers tap = Chord.ModifierMask(rule.From);
                if (tap != Modifiers.None)
                {
                    for (int side = 1; side < taps.Length; side <<= 1)
                    {
                        if (((int)tap & side) == 0) continue;
                        if (taps[side] != null) throw new ArgumentException(Ui.Format("Overlap", rule.From));
                        taps[side] = to;
                    }
                    continue;
                }
                var from = Chord.Parse(rule.From);
                var row = keys[from.Key];
                if (row == null) keys[from.Key] = row = new Chord[256];
                for (int mods = 0; mods < row.Length; mods++)
                {
                    if (!from.Matches((Modifiers)mods)) continue;
                    if (row[mods] != null) throw new ArgumentException(Ui.Format("Overlap", rule.From));
                    if (from.Key == to.Key && to.OutputModifiers((Modifiers)mods) == (Modifiers)mods)
                        throw new ArgumentException(Ui.Format("SameOutput", rule.From));
                    row[mods] = to;
                }
            }
        }

        internal Chord FindTap(Modifiers side) { return taps[(int)side]; }

        internal Chord Find(PressKey key, Modifiers mods)
        {
            var row = keys[(int)key];
            return row == null ? null : row[(int)mods];
        }
    }
}
