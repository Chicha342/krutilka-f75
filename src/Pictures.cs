using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace Krutilka
{
    /// <summary>Общее для рисунков: кисти и рисование в координатах исходной фотографии.</summary>
    public abstract class Picture : FrameworkElement
    {
        protected abstract Rect Area { get; }        // какая часть координат фотографии видна
        protected abstract void Draw(DrawingContext dc);

        protected override Size MeasureOverride(Size s)
        {
            double k = Math.Min(s.Width / Area.Width, s.Height / Area.Height);
            if (double.IsInfinity(k)) k = 1;
            return new Size(Area.Width * k, Area.Height * k);
        }

        protected override void OnRender(DrawingContext dc)
        {
            double k = Math.Min(ActualWidth / Area.Width, ActualHeight / Area.Height);
            dc.PushTransform(new TranslateTransform((ActualWidth - Area.Width * k) / 2, (ActualHeight - Area.Height * k) / 2));
            dc.PushTransform(new ScaleTransform(k, k));
            dc.PushTransform(new TranslateTransform(-Area.X, -Area.Y));
            Draw(dc);
            dc.Pop(); dc.Pop(); dc.Pop();
        }

        protected static Color C(uint argb)
        {
            byte a = (byte)(argb >> 24);
            return Color.FromArgb(a == 0 ? (byte)255 : a, (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb);
        }
        protected static Brush Fill(uint c) { var b = new SolidColorBrush(C(c)); b.Freeze(); return b; }
        protected static Pen Line(uint c, double w)
        {
            var p = new Pen(Fill(c), w) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
            p.Freeze(); return p;
        }
        /// <summary>Градиент под углом: пары «цвет, место».</summary>
        protected static Brush Shade(double angle, params object[] stops)
        {
            var g = angle == 180 ? new LinearGradientBrush(Stops(stops), new Point(1, 0), new Point(0, 0)) : new LinearGradientBrush(Stops(stops), angle); g.Freeze(); return g;
        }
        protected static Brush Round(double ox, double oy, params object[] stops)
        {
            var g = new RadialGradientBrush(Stops(stops)) { GradientOrigin = new Point(ox, oy) }; g.Freeze(); return g;
        }
        static GradientStopCollection Stops(object[] s)
        {
            var c = new GradientStopCollection();
            for (int i = 0; i < s.Length; i += 2) c.Add(new GradientStop(C((uint)s[i]), Convert.ToDouble(s[i + 1], CultureInfo.InvariantCulture)));
            return c;
        }
        protected static Geometry Shape(string d) { var g = Geometry.Parse(d); g.Freeze(); return g; }
        /// <summary>Отражение контура относительно вертикали x.</summary>
        protected static Geometry Mirror(Geometry g, double x)
        {
            var m = g.Clone(); m.Transform = new ScaleTransform(-1, 1, x, 0); m.Freeze(); return m;
        }
        protected static readonly Typeface Bold = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
    }

    /// <summary>Xbox Wireless Controller. Подсвечивает нажатое и отмечает уже проверенное.</summary>
    public class GamepadView : Picture
    {
        public PadState State;
        public Pad Seen;

        const double Axis = 522;
        static readonly Geometry Body = Shape("M386,243 L660,243 C730,243 792,262 824,292 C850,325 878,402 902,480 C930,570 951,645 949,705 C948,762 926,802 864,816 L748,697 C722,666 700,646 660,645 L385,645 C345,646 323,666 297,697 L181,816 C119,802 96,762 95,705 C93,645 115,570 143,480 C167,402 194,325 221,292 C253,262 316,243 386,243 Z"),
            Under = Shape("M181,816 L297,697 C323,666 345,646 385,645 L660,645 C700,646 722,666 748,697 L864,816"),
            BumperL = Shape("M221,294 C250,250 302,226 360,226 C376,226 384,236 390,246 C330,248 262,262 221,294 Z"), BumperR = Mirror(BumperL, Axis),
            TriggerL = Shape("M252,262 C262,216 294,192 330,192 C348,193 356,206 360,236 C318,234 280,242 252,262 Z"), TriggerR = Mirror(TriggerL, Axis),
            GripL = Shape("M221,292 C194,325 167,402 143,480 C115,570 93,645 95,705 C96,762 119,802 181,816 C130,770 128,690 158,590 C184,500 200,400 260,300 Z"), GripR = Mirror(GripL, Axis),
            Logo1 = Shape("M503,284 C520,296 536,312 543,328"), Logo2 = Shape("M541,284 C524,296 508,312 501,328"),
            ViewIcon = Shape("M462,391 L462,385 L453,385 L453,378 L463,378 L463,382 M457,384 L469,384 L469,394 L457,394 Z"),
            MenuIcon = Shape("M576,380 L594,380 M576,387 L594,387 M576,394 L594,394"),
            ShareIcon = Shape("M511,433 L511,441 L533,441 L533,433 M522,438 L522,428 M518,431 L522,427 L526,431");

        static readonly Brush Pink = Shade(90, 0xFF6A9Au, 0, 0xF2568Bu, .25, 0xDD4479u, .55, 0xB52A5Eu, 1), Gloss = Shade(0, 0x70FF9FC0u, 0, 0x00FF9FC0u + 0x01000000u, 1),
            GlossR = Shade(180, 0x70FF9FC0u, 0, 0x01FF9FC0u, 1), Black = Shade(90, 0x3A3B40u, 0, 0x141518u, .5, 0x0B0C0Eu, 1), Dark = Fill(0x17181B),
            Halo = Round(.5, .4, 0x55FF8FB6u, 0, 0x33FF8FB6u, .75, 0x01FF8FB6u, 1), Cap = Round(.5, .35, 0xFF86ADu, 0, 0xEC4F86u, .55, 0xD63F75u, 1),
            Dish = Round(.5, .75, 0xF56A98u, 0, 0xD5437Au, .8, 0xC93A6Fu, 1), Ball = Round(.4, .2, 0x55575Eu, 0, 0x1B1C20u, .6, 0x0A0B0Du, 1),
            White = Fill(0xFFFFFF), Letter = Fill(0xF2568B), Small = Fill(0xD8447A), LitTrigger = Fill(0xFF8FB4);
        static readonly Pen Edge = Line(0x55801F45, 1.5), StickEdge = Line(0x8C2049, 4), Grip = Line(0x40FFFFFF, 1.5), Icon = Line(0x4A1229, 2),
            Gray = Line(0xC3C6CC, 11), LogoPen = Line(0xF2568B, 8), Lit = Line(0xFFFFFF, 6), Done = Line(0xD9FFFFFF, 3), BumperDone = Line(0xFFFFFF, 2.5), BumperRim = Line(0x5A5E69, 1.6);

        protected override Rect Area { get { return new Rect(84, 184, 876, 638); } }

        bool On(Pad p) { return (State.Buttons & p) != 0; }

        /// <summary>Белое кольцо: толстое, пока нажато, тонкое, если кнопка уже проверена.</summary>
        void Mark(DrawingContext dc, Pad p, Point c, double r)
        {
            if (On(p)) dc.DrawEllipse(null, Lit, c, r + 5, r + 5);
            else if ((Seen & p) != 0) dc.DrawEllipse(null, Done, c, r + 4, r + 4);
        }

        void Shoulder(DrawingContext dc, Pad p, Geometry g, double part)
        {
            dc.DrawGeometry(On(p) && part >= 1 ? LitTrigger : Black, (Seen & p) != 0 ? BumperDone : BumperRim, g);
            if (part <= 0 || part >= 1) return;
            var b = g.Bounds;
            dc.PushClip(g);
            dc.DrawRectangle(LitTrigger, null, new Rect(b.X, b.Bottom - b.Height * part, b.Width, b.Height * part));
            dc.Pop();
        }

        void Stick(DrawingContext dc, Pad p, Point c, double x, double y)
        {
            dc.DrawEllipse(Halo, null, c, 78, 78);
            dc.DrawEllipse(Small, StickEdge, c, 51, 51);
            var t = new Point(c.X + x * 15, c.Y - y * 15);
            dc.DrawEllipse(Cap, Edge, t, 47, 47);
            dc.DrawEllipse(null, Grip, t, 43, 43);
            dc.DrawEllipse(Dish, null, t, 33, 33);
            Mark(dc, p, c, 51);
        }

        void Face(DrawingContext dc, Pad p, string s, double x, double y)
        {
            var c = new Point(x, y);
            dc.DrawEllipse(Small, null, c, 32, 32);
            dc.DrawEllipse(On(p) ? White : Ball, null, c, 28, 28);
            var t = new FormattedText(s, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Bold, 38, Letter);
            dc.DrawText(t, new Point(x - t.Width / 2, y - t.Height / 2));
            Mark(dc, p, c, 30);
        }

        void Tiny(DrawingContext dc, Pad p, Geometry icon, double x, double y)
        {
            var c = new Point(x, y);
            dc.DrawEllipse(On(p) ? White : Small, Edge, c, 19, 19);
            dc.DrawGeometry(null, Icon, icon);
            Mark(dc, p, c, 19);
        }

        void Cross(DrawingContext dc, Pad p, Rect r)
        {
            dc.DrawRoundedRectangle(On(p) ? White : Black, (Seen & p) != 0 ? Done : null, r, 5, 5);
        }

        protected override void Draw(DrawingContext dc)
        {
            Shoulder(dc, Pad.LT, TriggerL, State.LT); Shoulder(dc, Pad.RT, TriggerR, State.RT);
            Shoulder(dc, Pad.LB, BumperL, On(Pad.LB) ? 1 : 0); Shoulder(dc, Pad.RB, BumperR, On(Pad.RB) ? 1 : 0);
            dc.DrawGeometry(null, Gray, Under);
            dc.DrawGeometry(Pink, Edge, Body);
            dc.DrawGeometry(Gloss, null, GripL); dc.DrawGeometry(GlossR, null, GripR);

            Stick(dc, Pad.L3, new Point(302, 388), State.LX, State.LY);
            Stick(dc, Pad.R3, new Point(635, 517), State.RX, State.RY);

            var d = new Point(410, 529);
            dc.DrawEllipse(Small, null, d, 71, 71);
            dc.DrawEllipse(Dark, null, d, 66, 66);
            Cross(dc, Pad.Up, new Rect(389, 468, 42, 41)); Cross(dc, Pad.Down, new Rect(389, 549, 42, 41));
            Cross(dc, Pad.Left, new Rect(349, 508, 41, 42)); Cross(dc, Pad.Right, new Rect(430, 508, 41, 42));
            dc.DrawRectangle(Dark, null, new Rect(389, 508, 42, 42));

            Face(dc, Pad.Y, "Y", 743, 333); Face(dc, Pad.X, "X", 685, 390); Face(dc, Pad.B, "B", 801, 390); Face(dc, Pad.A, "A", 743, 447);
            Tiny(dc, Pad.View, ViewIcon, 460, 387); Tiny(dc, Pad.Menu, MenuIcon, 585, 387);
            dc.DrawRoundedRectangle(Small, Edge, new Rect(498, 421, 48, 28), 14, 14);
            dc.DrawGeometry(null, Icon, ShareIcon);

            var g = new Point(522, 302);
            dc.DrawEllipse(White, Edge, g, 32, 32);
            dc.PushClip(new EllipseGeometry(g, 31, 31));
            dc.DrawGeometry(null, LogoPen, Logo1); dc.DrawGeometry(null, LogoPen, Logo2);
            dc.Pop();
            Mark(dc, Pad.Guide, g, 32);
        }
    }

    /// <summary>Logitech G304. Контур снят с фотографии 600×600: корпус 325 на 589.</summary>
    public class MouseView : Picture
    {
        const string L1 = "C258,14 238,22 222,31 C206,39 194,45 183,52 C176,57 170,63 166,70 C160,100 153,150 150,190 C147,215 146,240 146,262 C144,300 143,350 147,378 C150,420 158,450 167,476 C180,512 200,542 228,568 C250,586 275,594 303.5,594";
        static readonly Geometry Shell = Shape("M279,9 " + L1 + " C332,594 357,586 379,568 C407,542 427,512 440,476 C449,450 457,420 460,378 C464,350 463,300 461,262 C461,240 460,215 457,190 C454,150 447,100 441,70 C437,63 431,57 424,52 C413,45 401,39 385,31 C369,22 349,14 328,9 Z"),
            Split = Shape("M146,291 L254,238 C264,233 272,231 279,231 M328,231 C335,231 343,233 353,238 L461,291"),
            Palm = Shape("M146,291 L254,238 C264,233 272,231 279,231 L328,231 C335,231 343,233 353,238 L461,291 C463,325 462,355 460,378 C457,420 449,450 440,476 C427,512 407,542 379,568 C357,586 332,594 303.5,594 C275,594 250,586 228,568 C200,542 180,512 167,476 C158,450 150,420 147,378 C144,350 144,320 146,291 Z"),
            Strip = Shape("M279,8 L328,8 L328,262 C328,279 318,288 303.5,288 C289,288 279,279 279,262 Z"),
            Gloss = Shape("M279,8 L328,8 L328,66 L279,72 Z"),
            Side = Shape("M150,200 C143,201 141,204 140,211 L138,262 C138,275 141,283 147,285 Z M145,290 C139,291 137,297 137,305 L138,350 C139,362 142,369 148,372 Z"),
            G = Shape("M301,420 A27,27 0 0 0 301,474 M301,453.5 L326,453.5 L326,481");
        static readonly Brush Back = Shade(90, 0x3B3D44u, 0, 0x26282Du, .3, 0x1D1E22u, 1), PalmFill = Round(.5, .15, 0x34363Cu, 0, 0x232428u, .5, 0x141518u, 1),
            Shine = Shade(0, 0x40FFFFFFu, 0, 0x01FFFFFFu, .14, 0x01FFFFFFu, .86, 0x40FFFFFFu, 1), StripFill = Shade(0, 0x08090Au, 0, 0x26282Du, .5, 0x08090Au, 1),
            GlossFill = Shade(0, 0x6A6E78u, 0, 0x2A2C32u, .45, 0x101114u, 1), Wheel = Shade(0, 0x0C0D0Eu, 0, 0x3E4047u, .5, 0x0C0D0Eu, 1),
            Button = Shade(90, 0x3A3C42u, 0, 0x121316u, 1), SideFill = Fill(0x2B2D33), Led = Fill(0x35B7FF), LedGlow = Round(.5, .5, 0x9935B7FFu, 0, 0x0135B7FFu, 1), Dot = Fill(0x08090A);
        static readonly Pen Groove = Line(0x070809, 3), Rim = Line(0x5A5E69, 1.6), Inner = Line(0x0A0B0D, 1.5), Ridge = Line(0x090A0B, 2.2), GPen = new Pen(Fill(0xC2C5CA), 14);

        protected override Rect Area { get { return new Rect(130, 1, 347, 600); } }

        protected override void Draw(DrawingContext dc)
        {
            dc.DrawGeometry(SideFill, Rim, Side);
            dc.DrawGeometry(Back, Rim, Shell);
            dc.DrawGeometry(PalmFill, null, Palm);
            dc.DrawGeometry(Shine, null, Shell);
            dc.DrawGeometry(null, Groove, Split);
            dc.DrawGeometry(StripFill, Inner, Strip);
            dc.DrawGeometry(GlossFill, null, Gloss);
            dc.DrawRoundedRectangle(Wheel, Inner, new Rect(285, 70, 37, 101), 7, 7);
            for (int i = 0; i < 12; i++) dc.DrawLine(Ridge, new Point(288, 77 + i * 7.9), new Point(319, 77 + i * 7.9));
            dc.DrawRoundedRectangle(Button, Inner, new Rect(290, 193, 27, 45), 13, 13);
            dc.DrawEllipse(LedGlow, null, new Point(303.5, 253), 13, 13);
            dc.DrawEllipse(Led, null, new Point(303.5, 253), 4, 4);
            dc.DrawEllipse(Dot, null, new Point(303.5, 313), 4, 4); dc.DrawEllipse(Dot, null, new Point(303.5, 327), 4, 4);
            dc.DrawGeometry(null, GPen, G);
        }
    }

    /// <summary>Мягкий свет за чёрным устройством, чтобы оно не терялось на тёмном фоне.</summary>
    public class Halo : FrameworkElement
    {
        static readonly Brush Light = Make();
        static Brush Make()
        {
            var g = new RadialGradientBrush();
            g.GradientStops.Add(new GradientStop(Color.FromRgb(0x3D, 0x43, 0x52), 0));
            g.GradientStops.Add(new GradientStop(Color.FromArgb(0x90, 0x2C, 0x31, 0x3D), .5));
            g.GradientStops.Add(new GradientStop(Color.FromArgb(0, 0x15, 0x17, 0x1D), 1));
            g.Freeze(); return g;
        }
        protected override void OnRender(DrawingContext dc) { dc.DrawRectangle(Light, null, new Rect(0, 0, ActualWidth, ActualHeight)); }
    }
}