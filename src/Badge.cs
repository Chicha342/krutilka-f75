using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Shape = System.Windows.Shapes.Path;

namespace Krutilka
{
    /// <summary>
    /// Незаметные плашки Discord в правом верхнем углу: мут и высокий пинг, а под ними кто зашёл в войс.
    /// Когда показывать нечего, окна нет совсем.
    /// </summary>
    public class DiscordBadge
    {
        const string MicSolid = "M8,1.5 C6.6,1.5 5.6,2.5 5.6,3.9 L5.6,7.4 C5.6,8.8 6.6,9.8 8,9.8 C9.4,9.8 10.4,8.8 10.4,7.4 L10.4,3.9 C10.4,2.5 9.4,1.5 8,1.5 Z",
            MicLine = "M3.3,7.4 C3.3,10.2 5.3,12.2 8,12.2 C10.7,12.2 12.7,10.2 12.7,7.4 M8,12.2 L8,14.6",
            EarSolid = "M2,8.8 L4.6,8.8 L4.6,13.8 L3.4,13.8 C2.6,13.8 2,13.2 2,12.4 Z M14,8.8 L11.4,8.8 L11.4,13.8 L12.6,13.8 C13.4,13.8 14,13.2 14,12.4 Z",
            EarLine = "M2,9.5 L2,8 C2,4.6 4.6,2 8,2 C11.4,2 14,4.6 14,8 L14,9.5",
            SignalLow = "M3,13.5 L3,10.5", SignalRest = "M8,13.5 L8,7 M13,13.5 L13,3",
            PersonSolid = "M6.5,2 C5,2 3.9,3.1 3.9,4.6 C3.9,6.1 5,7.2 6.5,7.2 C8,7.2 9.1,6.1 9.1,4.6 C9.1,3.1 8,2 6.5,2 Z M1.6,13.8 C1.6,10.8 3.7,9 6.5,9 C9.3,9 11.4,10.8 11.4,13.8 Z",
            PersonPlus = "M13,4.2 L13,8.8 M10.7,6.5 L15.3,6.5", PersonMinus = "M10.7,6.5 L15.3,6.5";

        static readonly Brush Dark = Frozen(0x1B, 0x21, 0x2E), Coral = Frozen(0xFF, 0x8F, 0x86), Amber = Frozen(0xFF, 0xC4, 0x5C), Mint = Frozen(0x8C, 0xE3, 0xB4);
        static Brush Frozen(byte r, byte g, byte b) { var s = new SolidColorBrush(Color.FromRgb(r, g, b)); s.Freeze(); return s; }

        readonly Window w;
        readonly FrameworkElement micIcon, earIcon, pingBox;
        readonly TextBlock pingText = Label(Amber);
        readonly Border status;
        readonly Notice came, left;
        readonly HashSet<Border> shown = new HashSet<Border>();
        IntPtr handle;
        MuteState mute;
        int ping;
        bool about;

        /// <summary>Плашка со списком имён, которая сама исчезает.</summary>
        class Notice
        {
            public readonly Border Box;
            readonly DiscordBadge owner;
            readonly TextBlock text = Label(Brushes.White);
            readonly List<string> names = new List<string>();
            readonly DispatcherTimer hide = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4.5) };

            public Notice(DiscordBadge owner, string sign, Brush color)
            {
                this.owner = owner;
                Box = Capsule(DiscordBadge.Box(Solid(PersonSolid), Line(sign, color, 1.7)), text);
                hide.Tick += delegate { Clear(); };
            }

            void Clear() { hide.Stop(); names.Clear(); owner.Toggle(Box, false, 0); }

            public void Add(string name)
            {
                if (!names.Contains(name)) names.Add(name);
                text.Text = string.Join(", ", names);
                owner.Toggle(Box, true, .88);
                hide.Stop(); hide.Start();
            }

            public void Remove(string name)
            {
                if (!names.Remove(name)) return;
                if (names.Count == 0) Clear(); else text.Text = string.Join(", ", names);
            }
        }

        static Shape Line(string d, Brush b, double width)
        {
            return new Shape
            {
                Data = Geometry.Parse(d), Stroke = b, StrokeThickness = width,
                StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round
            };
        }
        static Shape Solid(string d) { var s = Line(d, Brushes.White, .6); s.Fill = Brushes.White; return s; }
        static Grid Box(params UIElement[] parts)
        {
            var g = new Grid { Width = 16, Height = 16, Margin = new Thickness(4, 0, 4, 0) };
            foreach (var p in parts) g.Children.Add(p);
            return g;
        }
        static Grid Crossed(string solid, string outline)
        {
            const string Slash = "M1.5,1.5 L14.5,14.5";
            return Box(Line(outline, Brushes.White, 1.4), Solid(solid), Line(Slash, Dark, 3.4), Line(Slash, Coral, 1.7)); // тёмная черта даёт зазор
        }
        static TextBlock Label(Brush b)
        {
            return new TextBlock { FontSize = 13, Foreground = b, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(1, 1, 5, 0), TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 210 };
        }
        static Border Capsule(params UIElement[] parts)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            foreach (var p in parts) row.Children.Add(p);
            return new Border
            {
                CornerRadius = new CornerRadius(13), Height = 26, Padding = new Thickness(5, 0, 5, 0), Margin = new Thickness(0, 0, 0, 6),
                Background = Dark, Child = row, HorizontalAlignment = HorizontalAlignment.Right, Opacity = 0, Visibility = Visibility.Collapsed
            };
        }

        public DiscordBadge()
        {
            micIcon = Crossed(MicSolid, MicLine);
            earIcon = Crossed(EarSolid, EarLine);
            var signal = new StackPanel { Orientation = Orientation.Horizontal };
            var rest = Line(SignalRest, Amber, 2.2); rest.Opacity = .35;
            signal.Children.Add(Box(Line(SignalLow, Amber, 2.2), rest));
            signal.Children.Add(pingText);
            pingBox = signal;
            status = Capsule(micIcon, earIcon, pingBox);
            came = new Notice(this, PersonPlus, Mint);
            left = new Notice(this, PersonMinus, Coral);

            var column = new StackPanel();
            column.Children.Add(status); column.Children.Add(came.Box); column.Children.Add(left.Box);
            w = new Window
            {
                Title = "Состояние Discord", WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent, ShowInTaskbar = false,
                ShowActivated = false, Topmost = true, Focusable = false, IsHitTestVisible = false, ResizeMode = ResizeMode.NoResize,
                SizeToContent = SizeToContent.WidthAndHeight, FontFamily = new FontFamily("Bahnschrift"), Content = column
            };
            w.SourceInitialized += delegate
            {
                handle = new WindowInteropHelper(w).Handle;
                SetWindowLong(handle, -20, GetWindowLong(handle, -20) | 0x08000000 | 0x20 | 0x80); // NOACTIVATE | TRANSPARENT | TOOLWINDOW
            };
            w.SizeChanged += delegate { Place(); };
            // Игры без рамки любят вставать поверх всех, поэтому время от времени возвращаемся наверх.
            var top = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            top.Tick += delegate { if (w.IsVisible) { Place(); SetWindowPos(handle, (IntPtr)(-1), 0, 0, 0, 0, 0x13); } };
            top.Start();
        }

        void Place()
        {
            var a = SystemParameters.WorkArea;
            w.Left = a.Right - w.ActualWidth - 12;
            w.Top = a.Top + 42; // ниже кнопок развёрнутого окна
        }

        static Visibility Vis(bool v) { return v ? Visibility.Visible : Visibility.Collapsed; }

        public void SetMute(MuteState s) { mute = s; UpdateStatus(); }
        public void SetPing(int ms, bool approximate) { ping = ms; about = approximate; UpdateStatus(); }

        void UpdateStatus()
        {
            bool any = mute.Mic || mute.Deaf || ping > 0;
            if (any) // при исчезновении содержимое не трогаем, чтобы плашка не дёргалась
            {
                micIcon.Visibility = Vis(mute.Mic);
                earIcon.Visibility = Vis(mute.Deaf);
                pingBox.Visibility = Vis(ping > 0);
                pingText.Text = (about ? "≈" : "") + ping + " мс";
            }
            Toggle(status, any, .72);
        }

        /// <summary>Кто-то зашёл в канал или вышел из него.</summary>
        public void ShowPerson(string name, bool joined)
        {
            (joined ? left : came).Remove(name);
            (joined ? came : left).Add(name);
        }

        void Toggle(Border b, bool on, double opacity)
        {
            if (on) shown.Add(b); else shown.Remove(b);
            if (on)
            {
                b.Visibility = Visibility.Visible;
                if (!w.IsVisible) w.Show();
                Place();
            }
            var a = new DoubleAnimation(on ? opacity : 0, TimeSpan.FromMilliseconds(160));
            a.Completed += delegate
            {
                if (shown.Contains(b)) return;
                b.Visibility = Visibility.Collapsed;
                if (shown.Count == 0) w.Hide();
            };
            b.BeginAnimation(UIElement.OpacityProperty, a);
        }

        [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int i);
        [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr h, int i, int v);
        [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
    }
}
