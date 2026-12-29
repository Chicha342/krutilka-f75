using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace Krutilka
{
    public class KeyDef
    {
        public string Label;
        public int Index;              // номер светодиода в матрице F75
        public double X, Y, W;         // в единицах «одна клавиша»
        public int Row;
        public int Tone;               // 0 синяя, 1 чёрная, 2 жёлтая
        public double Cx { get { return X + W / 2; } }
        public double Cy { get { return Y + .5; } }
        public FormattedText Text;
    }

    public class EffectDef
    {
        public int Id; public string Name; public bool Speed, Color;
        public EffectDef(int id, string name, bool speed, bool color) { Id = id; Name = name; Speed = speed; Color = color; }

        public const int PerKey = 32;
        public static readonly EffectDef[] All = {
            new EffectDef(1, "Ровный свет", false, true), new EffectDef(2, "Дыхание", true, true),
            new EffectDef(3, "Перелив", true, false), new EffectDef(6, "Волна", true, true),
            new EffectDef(15, "Радужное колесо", true, false), new EffectDef(16, "Водопад", true, false),
            new EffectDef(11, "Поток", true, true), new EffectDef(10, "Змейка", true, true),
            new EffectDef(13, "Волна от центра", true, true), new EffectDef(17, "Вспышка из центра", true, true),
            new EffectDef(5, "Капли", true, true), new EffectDef(8, "Мерцание", true, true),
            new EffectDef(12, "Отклик на нажатие", true, true), new EffectDef(4, "Рябь по ряду", true, true),
            new EffectDef(7, "Круги от нажатия", true, true), new EffectDef(PerKey, "Свои цвета клавиш", false, false)
        };
        public static EffectDef Get(int id) { foreach (var e in All) if (e.Id == id) return e; return null; }
    }

    /// <summary>Живая картинка клавиатуры: подсветка и крутилка с громкостью Spotify.</summary>
    public class KeyboardView : FrameworkElement
    {
        const double U = 51, Pad = 24;
        public static readonly List<KeyDef> Keys = BuildKeys();

        // Что рисовать
        public int EffectId = 1, Brightness = 9, Speed = 2;
        public bool Rainbow = true, Online;
        public Color Tint = Colors.White;
        public byte[] KeyColors = new byte[F75.KeysLen];
        public int Volume; public bool Muted, HasSound;

        public event Action<KeyDef> KeyPainted;
        public event Action<int> KnobTurned;
        public event Action KnobPressed;

        double time, knobAngle;
        KeyDef hover, painted;
        bool knobHover;
        readonly Typeface face = new Typeface(new FontFamily("Bahnschrift"), FontStyles.Normal, FontWeights.Normal, FontStretches.SemiCondensed);
        static readonly Point Knob = new Point(15.22, .47);
        const double KnobR = 20;

        static List<KeyDef> BuildKeys()
        {
            var l = new List<KeyDef>();
            double x = 0, y = 0; int row = 0;
            Action<string, int, double> k = delegate(string s, int i, double w)
            { l.Add(new KeyDef { Label = s, Index = i, X = x, Y = y, W = w, Row = row }); x += w; };

            k("Esc", 0, 1);
            for (int i = 1; i <= 12; i++)
            {
                if (i % 4 == 1) x += i == 1 ? .3 : .22;
                k("F" + i, 12 + 6 * (i - 1), 1);
            }
            x = 0; y = 1.25; row = 1;
            string[] r1 = { "`", "1", "2", "3", "4", "5", "6", "7", "8", "9", "0", "-", "=" };
            for (int i = 0; i < 13; i++) k(r1[i], 1 + 6 * i, 1);
            k("Back", 79, 2); k("Del", 85, 1);
            x = 0; y = 2.25; row = 2;
            k("Tab", 2, 1.5);
            for (int i = 0; i < 12; i++) k("QWERTYUIOP[]"[i].ToString(), 8 + 6 * i, 1);
            k("\\", 80, 1.5); k("PgUp", 86, 1);
            x = 0; y = 3.25; row = 3;
            k("Caps", 3, 1.75);
            for (int i = 0; i < 11; i++) k("ASDFGHJKL;'"[i].ToString(), 9 + 6 * i, 1);
            k("Enter", 81, 2.25); k("PgDn", 87, 1);
            x = 0; y = 4.25; row = 4;
            k("Shift", 4, 2.25);
            for (int i = 0; i < 10; i++) k("ZXCVBNM,./"[i].ToString(), 10 + 6 * i, 1);
            k("Shift", 70, 1.75); k("↑", 82, 1); k("End", 88, 1);
            x = 0; y = 5.25; row = 5;
            k("Ctrl", 5, 1.25); k("Win", 11, 1.25); k("Alt", 17, 1.25); k("", 35, 6.25);
            k("Fn", 53, 1.5); k("Ctrl", 59, 1.5); k("←", 77, 1); k("↓", 83, 1); k("→", 89, 1);
            var yellow = new HashSet<int> { 0, 35, 81, 82, 77, 83, 89 };
            foreach (var d in l)
                d.Tone = yellow.Contains(d.Index) ? 2 : d.Label.Length > 1 && !(d.Row == 0 && (d.Index < 36 || d.Index >= 60)) ? 1 : 0;
            return l;
        }

        /// <summary>Повторить то, что показывает другая картинка.</summary>
        public void CopyFrom(KeyboardView v)
        {
            EffectId = v.EffectId; Brightness = v.Brightness; Speed = v.Speed; Rainbow = v.Rainbow; Online = v.Online; Tint = v.Tint;
            KeyColors = v.KeyColors; Volume = v.Volume; Muted = v.Muted; HasSound = v.HasSound; time = v.time; knobAngle = v.knobAngle;
            InvalidateVisual();
        }

        public KeyboardView()
        {
            Width = 16 * U + 2 * Pad;
            Height = 6.25 * U + 2 * Pad;
            Focusable = false;
        }

        public void Advance(double seconds) { time += seconds; InvalidateVisual(); }

        // ---------- цвет клавиши в текущий момент (приближённо повторяет прошивку) ----------

        static double Hash(double n) { double v = Math.Sin(n * 127.1 + 11.7) * 43758.5453; return v - Math.Floor(v); }
        static double Frac(double v) { return v - Math.Floor(v); }

        public static Color Hsv(double h, double s, double v)
        {
            h = Frac(h) * 6; int i = (int)h; double f = h - i, p = v * (1 - s), q = v * (1 - s * f), t = v * (1 - s * (1 - f));
            double r, g, b;
            switch (i % 6)
            {
                case 0: r = v; g = t; b = p; break;
                case 1: r = q; g = v; b = p; break;
                case 2: r = p; g = v; b = t; break;
                case 3: r = p; g = q; b = v; break;
                case 4: r = t; g = p; b = v; break;
                default: r = v; g = p; b = q; break;
            }
            return Color.FromRgb((byte)(r * 255), (byte)(g * 255), (byte)(b * 255));
        }

        Color At(KeyDef k, out double level)
        {
            double t = time * (.45 + .4 * Speed), hue = k.Cx / 16;
            level = 1;
            if (EffectId == EffectDef.PerKey)
                return Color.FromRgb(KeyColors[k.Index], KeyColors[126 + k.Index], KeyColors[252 + k.Index]);

            double dx = k.Cx - 8, dy = k.Cy - 3.1, dist = Math.Sqrt(dx * dx + dy * dy);
            switch (EffectId)
            {
                case 1: break;
                case 2: level = .5 - .5 * Math.Cos(t * 2); hue = t * .06; break;
                case 3: hue = t * .12; break;
                case 6: hue = k.Cx / 16 - t * .3; if (!Rainbow) level = .1 + .9 * Math.Pow(.5 + .5 * Math.Sin(k.Cx * .5 - t * 2.5), 2); break;
                case 15: hue = Math.Atan2(dy * 2, dx) / (2 * Math.PI) - t * .25; break;
                case 16: hue = k.Cy / 7 - t * .3; break;
                case 11: level = Math.Pow(Frac((k.Cx + k.Row * 2.3) / 9 - t * .4), 3); break;
                case 10:
                    double pos = k.Row * 16 + (k.Row % 2 == 0 ? k.Cx : 16 - k.Cx), head = Frac(t * .09) * 112;
                    level = head >= pos && head - pos < 14 ? 1 - (head - pos) / 14 : 0; break;
                case 13: level = Math.Pow(.5 + .5 * Math.Sin(Math.Abs(dx) * .9 - t * 3), 2); break;
                case 17: level = Math.Max(0, 1 - Math.Abs(dist - Frac(t * .4) * 11) / 2.2); break;
                case 5:
                case 12:
                    double span = EffectId == 5 ? 3 : 5, c = t * .8 / span + Hash(k.Index), n = Math.Floor(c);
                    level = Hash(k.Index + n * 7) > .5 ? Math.Max(0, 1 - Frac(c) * span * .8) : 0; hue = Hash(n + k.Index); break;
                case 8: level = Math.Pow(.5 + .5 * Math.Sin(t * (1 + Hash(k.Index)) + Hash(k.Index + 5) * 6.28), 3); hue = Hash(k.Index + Math.Floor(t / 4)); break;
                case 4:
                case 7:
                    level = 0;
                    for (int i = 0; i < 2; i++)
                    {
                        double cyc = t * .45 + i * .5, m = Math.Floor(cyc) + i * 100, r = Frac(cyc);
                        var src = Keys[(int)(Hash(m) * Keys.Count)];
                        if (EffectId == 4 && src.Row != k.Row) continue;
                        double ddx = k.Cx - src.Cx, ddy = k.Cy - src.Cy, d = Math.Sqrt(ddx * ddx + ddy * ddy);
                        level = Math.Max(level, Math.Max(0, 1 - Math.Abs(d - r * 12) / 1.6) * (1 - r * .7));
                    }
                    break;
            }
            return Rainbow || EffectId == 3 || EffectId == 15 || EffectId == 16 ? Hsv(hue, 1, 1) : Tint;
        }

        // ---------- рисование ----------

        static Brush Solid(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }
        static Color Mix(Color a, Color b, double t)
        {
            return Color.FromRgb((byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));
        }
        static readonly Color CaseColor = Color.FromRgb(0x14, 0x15, 0x18);
        static readonly Color[] Caps = { Color.FromRgb(0x36, 0x3A, 0x50), Color.FromRgb(0x1D, 0x1E, 0x22), Color.FromRgb(0xF0, 0xB2, 0x3A) },
            Legends = { Color.FromRgb(0xF0, 0xBA, 0x86), Color.FromRgb(0xE3, 0xB4, 0x88), Color.FromRgb(0x2A, 0x22, 0x10) };
        static readonly Brush CaseBrush = Solid(CaseColor), WellBrush = Solid(Color.FromRgb(0x08, 0x09, 0x0A)),
            KnobBrush = Solid(Color.FromRgb(0xC4, 0xC7, 0xCD)), KnobTop = Solid(Color.FromRgb(0x1A, 0x1B, 0x1F)), White = Solid(Colors.White);
        static readonly Pen EdgePen = FrozenPen(Solid(Color.FromRgb(0x4A, 0x4E, 0x59)), 1), HoverPen = FrozenPen(White, 1.5),
            TrackPen = FrozenPen(Solid(Color.FromRgb(0x33, 0x35, 0x3B)), 4), VolumePen = FrozenPen(White, 4), MarkPen = FrozenPen(White, 2.5),
            GripPen = FrozenPen(Solid(Color.FromRgb(0x8A, 0x8D, 0x95)), 1.5);
        static Pen FrozenPen(Brush b, double w)
        {
            var p = new Pen(b, w) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }; p.Freeze(); return p;
        }

        Rect KeyRect(KeyDef k) { return new Rect(Pad + k.X * U + 2.5, Pad + k.Y * U + 2.5, k.W * U - 5, U - 5); }
        Point KnobCenter { get { return new Point(Pad + Knob.X * U, Pad + Knob.Y * U); } }

        protected override void OnRender(DrawingContext dc)
        {
            dc.DrawRoundedRectangle(CaseBrush, EdgePen, new Rect(.5, .5, Width - 1, Height - 1), 18, 18);
            dc.DrawRoundedRectangle(WellBrush, null, new Rect(Pad - 5, Pad + 1.25 * U - 5, 16 * U + 10, 5 * U + 10), 8, 8);
            dc.DrawRoundedRectangle(WellBrush, null, new Rect(Pad - 5, Pad - 5, 14 * U + 2, U + 10), 8, 8);

            double power = Online ? Math.Pow(Brightness / 9.0, .6) : 0;
            foreach (var k in Keys)
            {
                double level; var c = At(k, out level);
                level *= power;
                var r = KeyRect(k);
                if (level > .02)
                {
                    var glow = r; glow.Inflate(5, 5);
                    dc.DrawRoundedRectangle(Solid(Color.FromArgb((byte)(70 * level), c.R, c.G, c.B)), null, glow, 11, 11);
                    glow.Inflate(-2.7, -2.7);
                    dc.DrawRoundedRectangle(Solid(Color.FromArgb((byte)(210 * level), c.R, c.G, c.B)), null, glow, 9, 9);
                }
                dc.DrawRoundedRectangle(Solid(Mix(Caps[k.Tone], c, (k.Tone == 2 ? .08 : .16) * level)), k == hover ? HoverPen : null, r, 7, 7);
                if (k.Label.Length == 0) continue;
                if (k.Text == null)
                    k.Text = new FormattedText(k.Label, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, face, k.Label.Length == 1 ? 16 : 12.5, White);
                k.Text.SetForegroundBrush(Solid(k.Tone == 2 ? Legends[2] : Mix(Legends[k.Tone], Mix(c, Colors.White, .45), level)));
                dc.DrawText(k.Text, new Point(r.X + 9, r.Y + (r.Height - k.Text.Height) / 2));
            }
            DrawKnob(dc);
        }

        void DrawKnob(DrawingContext dc)
        {
            var c = KnobCenter;
            const double ring = KnobR + 7;
            Arc(dc, TrackPen, c, ring, 1);
            if (HasSound && !Muted && Volume > 0) Arc(dc, VolumePen, c, ring, Volume / 100.0);
            dc.DrawEllipse(KnobBrush, knobHover ? HoverPen : null, c, KnobR, KnobR);
            for (int i = 0; i < 28; i++)
            {
                double a = (i * 360.0 / 28 + knobAngle) * Math.PI / 180;
                dc.DrawLine(GripPen, new Point(c.X + Math.Cos(a) * (KnobR - 3.5), c.Y + Math.Sin(a) * (KnobR - 3.5)),
                    new Point(c.X + Math.Cos(a) * (KnobR - .5), c.Y + Math.Sin(a) * (KnobR - .5)));
            }
            dc.DrawEllipse(KnobTop, null, c, KnobR - 5, KnobR - 5);
            if (!HasSound) return;
            double m = (135 + 270 * Volume / 100.0) * Math.PI / 180;
            dc.DrawLine(MarkPen, new Point(c.X + Math.Cos(m) * 6, c.Y + Math.Sin(m) * 6), new Point(c.X + Math.Cos(m) * 12, c.Y + Math.Sin(m) * 12));
        }

        static void Arc(DrawingContext dc, Pen pen, Point c, double r, double part)
        {
            double a0 = 135 * Math.PI / 180, a1 = (135 + 270 * part) * Math.PI / 180;
            var g = new StreamGeometry();
            using (var s = g.Open())
            {
                s.BeginFigure(new Point(c.X + Math.Cos(a0) * r, c.Y + Math.Sin(a0) * r), false, false);
                s.ArcTo(new Point(c.X + Math.Cos(a1) * r, c.Y + Math.Sin(a1) * r), new Size(r, r), 0, 270 * part > 180, SweepDirection.Clockwise, true, false);
            }
            g.Freeze();
            dc.DrawGeometry(null, pen, g);
        }

        // ---------- мышь ----------

        KeyDef Hit(Point p)
        {
            foreach (var k in Keys) if (KeyRect(k).Contains(p)) return k;
            return null;
        }
        bool OnKnob(Point p) { return (p - KnobCenter).Length <= KnobR + 9; }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            var p = e.GetPosition(this);
            knobHover = OnKnob(p);
            hover = Online && EffectId == EffectDef.PerKey ? Hit(p) : null;
            Cursor = knobHover || hover != null ? Cursors.Hand : null;
            if (e.LeftButton == MouseButtonState.Pressed && hover != null && hover != painted) Paint(hover);
        }
        protected override void OnMouseLeave(MouseEventArgs e) { hover = null; knobHover = false; }
        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            var p = e.GetPosition(this);
            if (OnKnob(p)) { if (KnobPressed != null) KnobPressed(); e.Handled = true; return; }
            var k = Online && EffectId == EffectDef.PerKey ? Hit(p) : null;
            if (k != null) { Paint(k); e.Handled = true; }
        }
        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e) { painted = null; }
        protected override void OnMouseWheel(MouseWheelEventArgs e)
        {
            if (!OnKnob(e.GetPosition(this))) return;
            Spin(e.Delta > 0 ? 1 : -1);
            if (KnobTurned != null) KnobTurned(e.Delta > 0 ? 1 : -1);
            e.Handled = true;
        }
        void Paint(KeyDef k) { painted = k; if (KeyPainted != null) KeyPainted(k); }
        public void Spin(int dir) { knobAngle += dir * 6; }
    }
}
