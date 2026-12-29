using System;
using System.Globalization;

namespace Krutilka
{
    [Flags]
    public enum CardPart { Cover = 1, Artist = 2, Time = 4, Volume = 8, Waves = 16, Spin = 32, All = 63 }
    public enum CardColor { Cover, Dark, Own }

    /// <summary>Своя настройка карточки трека. Значения по умолчанию и есть стандартный вид.</summary>
    public class CardLook
    {
        public static readonly CardLook Standard = new CardLook();

        public bool On;
        public int Scale = 100;              // проценты
        public int Tenths = 26;              // время показа, десятые доли секунды
        public int Place = 7;                // 0..8: слева направо, сверху вниз
        public int Opacity = 100;
        public CardColor Color = CardColor.Cover;
        public int Hue = 215;
        public int Corner = 18;
        public CardPart Parts = CardPart.All;
        public bool OnTrack;                 // показывать и при смене трека
        public bool AtCursor;                // на том экране, где курсор

        public bool Has(CardPart p) { return (Parts & p) != 0; }

        public override string ToString()
        {
            return string.Join(";", new object[] { On ? 1 : 0, Scale, Tenths, Place, Opacity, (int)Color, Hue, Corner, (int)Parts, OnTrack ? 1 : 0, AtCursor ? 1 : 0 });
        }

        public static CardLook Parse(string s)
        {
            var l = new CardLook();
            var p = s.Split(';');
            var n = new int[11];
            if (p.Length != n.Length) return l;
            for (int i = 0; i < n.Length; i++) if (!int.TryParse(p[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out n[i])) return l;
            l.On = n[0] == 1; l.Scale = In(n[1], 60, 150); l.Tenths = In(n[2], 10, 100); l.Place = In(n[3], 0, 8); l.Opacity = In(n[4], 40, 100);
            l.Color = (CardColor)In(n[5], 0, 2); l.Hue = In(n[6], 0, 360); l.Corner = In(n[7], 0, 52); l.Parts = (CardPart)In(n[8], 0, 63);
            l.OnTrack = n[9] == 1; l.AtCursor = n[10] == 1;
            return l;
        }
        static int In(int v, int min, int max) { return Math.Max(min, Math.Min(max, v)); }
    }
}