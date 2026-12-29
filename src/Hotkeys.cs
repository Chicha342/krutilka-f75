using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows.Input;

namespace Krutilka
{
    /// <summary>Сочетание клавиш. Левые и правые Ctrl, Shift, Alt и Win различаются.</summary>
    public class Hotkey
    {
        static readonly int[] ModKeys = { 0xA2, 0xA3, 0xA0, 0xA1, 0xA4, 0xA5, 0x5B, 0x5C };
        static readonly string[] ModNames = { "Левый Ctrl", "Правый Ctrl", "Левый Shift", "Правый Shift", "Левый Alt", "Правый Alt", "Win", "Правый Win" };
        public readonly int Mods, Key;

        public Hotkey(int mods, int key) { Mods = mods; Key = key; }

        public static bool IsMod(int vk) { return Array.IndexOf(ModKeys, vk) >= 0; }

        public static int Pressed(Func<int, bool> down)
        {
            int m = 0;
            for (int i = 0; i < ModKeys.Length; i++) if (down(ModKeys[i])) m |= 1 << i;
            return m;
        }

        /// <summary>Без Ctrl, Alt или Win годятся только клавиши, которыми не печатают: иначе сочетание мешало бы набору текста.</summary>
        public bool Usable { get { return (Mods & ~0x0C) != 0 || Key >= 0x70 && Key <= 0x87 || Key > 0xA5 && Key < 0xBA && (Key < 0xAD || Key > 0xAF); } }

        public override string ToString() { return Mods.ToString(CultureInfo.InvariantCulture) + ":" + Key.ToString(CultureInfo.InvariantCulture); }

        public static Hotkey Parse(string s, Hotkey standard)
        {
            var p = s.Split(':'); int m, k;
            if (p.Length != 2 || !int.TryParse(p[0], out m) || !int.TryParse(p[1], out k) || m < 0 || m > 255 || k < 1 || k > 254) return standard;
            var h = new Hotkey(m, k);
            return h.Usable ? h : standard;
        }

        public string Text
        {
            get
            {
                var l = new List<string>();
                for (int i = 0; i < ModKeys.Length; i++) if ((Mods & 1 << i) != 0) l.Add(ModNames[i]);
                l.Add(Name(Key));
                return string.Join(" + ", l);
            }
        }

        static string Name(int k)
        {
            if (k >= 0x30 && k <= 0x39 || k >= 0x41 && k <= 0x5A) return ((char)k).ToString();
            switch (k)
            {
                case 0xC0: return "~"; case 0xDC: return "\\"; case 0xBA: return ";"; case 0xBB: return "="; case 0xBC: return ","; case 0xBD: return "-";
                case 0xBE: return "."; case 0xBF: return "/"; case 0xDB: return "["; case 0xDD: return "]"; case 0xDE: return "'"; case 0x20: return "Пробел";
                case 0x0D: return "Enter"; case 0x08: return "Backspace"; case 0x21: return "PgUp"; case 0x22: return "PgDn"; case 0x25: return "←"; case 0x26: return "↑"; case 0x27: return "→"; case 0x28: return "↓";
            }
            var key = KeyInterop.KeyFromVirtualKey(k);
            return key == System.Windows.Input.Key.None ? "клавиша " + k : key.ToString();
        }
    }
}