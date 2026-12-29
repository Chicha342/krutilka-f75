using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Threading;

namespace Krutilka
{
    /// <summary>Решает, о чём стоит сказать: подключилось, отключилось, садится.</summary>
    public class DeviceNotifier
    {
        const int LowPercent = 20, EnoughPercent = 30;
        static readonly TimeSpan Blink = TimeSpan.FromSeconds(3); // короткие обрывы связи не считаем

        class Known { public DeviceInfo Last; public LinkKind Said; public bool SaidOnline, Warned; public DispatcherTimer Lost; }
        readonly Dictionary<DeviceKind, Known> all = new Dictionary<DeviceKind, Known>();

        /// <summary>Устройство, заголовок, пояснение, тревожное ли.</summary>
        public event Action<DeviceInfo, string, string, bool> Notify;

        void Say(DeviceInfo d, string text, bool alert) { if (Notify != null) Notify(d, d.Name, text, alert); }

        static string With(string a, string b) { return b.Length == 0 ? a : a + ", " + b; }

        public void Update(DeviceInfo d)
        {
            Known k;
            if (!all.TryGetValue(d.Kind, out k))
            {
                // Первое состояние после запуска: само подключение не новость.
                all[d.Kind] = k = new Known { SaidOnline = d.Online, Said = d.Link };
            }
            else if (d.Online)
            {
                if (k.Lost != null) { k.Lost.Stop(); k.Lost = null; }
                if (!k.SaidOnline || k.Said != d.Link)
                {
                    bool fromSleep = !k.SaidOnline && k.Last.Asleep && k.Said == d.Link;
                    if (!fromSleep) Say(d, With("Подключено", d.LinkText), false);
                    k.SaidOnline = true; k.Said = d.Link;
                }
            }
            else if (k.SaidOnline && d.Asleep) // уснуло само: молчим
            {
                if (k.Lost != null) { k.Lost.Stop(); k.Lost = null; }
                k.SaidOnline = false;
            }
            else if (k.SaidOnline && k.Lost == null)
            {
                k.Lost = new DispatcherTimer { Interval = Blink };
                k.Lost.Tick += delegate
                {
                    k.Lost.Stop(); k.Lost = null;
                    k.SaidOnline = false;
                    Say(k.Last, "Отключено", false);
                };
                k.Lost.Start();
            }
            k.Last = d;

            bool low = d.Percent >= 0 && d.Percent <= LowPercent || d.Level == "Почти пусто" || d.Level == "Низкий";
            if (d.Charging || d.Percent >= EnoughPercent || d.Level == "Средний" || d.Level == "Полный") k.Warned = false;
            else if (d.Online && low && !k.Warned)
            {
                k.Warned = true;
                Say(d, "Садится, осталось " + (d.Percent >= 0 ? d.PercentText : "мало"), true);
            }
        }
    }

    /// <summary>Уведомление справа снизу. Не забирает фокус и пропускает мышь.</summary>
    public class Toast
    {
        const double W = 316, H = 76, Shadow = 18;
        static readonly TimeSpan Visible = TimeSpan.FromSeconds(4.5);

        class Item { public DeviceKind Kind; public string Title, Text; public bool Alert, Quick; }

        readonly Window w;
        readonly Border picture = new Border { Width = 66, Height = 48, VerticalAlignment = VerticalAlignment.Center };
        readonly TextBlock title = new TextBlock { FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = Ink(0xF2, 0xF3, 0xF6), TextTrimming = TextTrimming.CharacterEllipsis };
        readonly TextBlock text = new TextBlock { FontSize = 13.5, Margin = new Thickness(0, 3, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis };
        readonly TranslateTransform slide = new TranslateTransform();
        readonly Grid card;
        readonly DispatcherTimer hide = new DispatcherTimer { Interval = Visible };
        readonly Queue<Item> queue = new Queue<Item>();
        Item live;                        // показан прямо сейчас и ещё не уходит
        bool busy;

        static Brush Ink(byte r, byte g, byte b) { var s = new SolidColorBrush(Color.FromRgb(r, g, b)); s.Freeze(); return s; }
        static readonly Brush Calm = Ink(0xA6, 0xAC, 0xB9), Alarm = Ink(0xFF, 0x8F, 0x86);

        public Toast()
        {
            var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(98, 0, 18, 0) };
            words.Children.Add(title); words.Children.Add(text);
            picture.HorizontalAlignment = HorizontalAlignment.Left; picture.Margin = new Thickness(18, 0, 0, 0);
            card = new Grid { Width = W, Height = H, Margin = new Thickness(Shadow), RenderTransform = slide };
            card.Children.Add(new Border
            {
                Background = Ink(0x15, 0x17, 0x1D), CornerRadius = new CornerRadius(16), BorderBrush = Ink(0x3A, 0x3F, 0x4B), BorderThickness = new Thickness(1),
                Effect = new DropShadowEffect { BlurRadius = 18, ShadowDepth = 3, Direction = 270, Opacity = .5 }
            });
            card.Children.Add(new Halo { Width = 100, Height = 74, HorizontalAlignment = HorizontalAlignment.Left });
            card.Children.Add(picture); card.Children.Add(words);
            w = new Window
            {
                Title = "Уведомление устройства", WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent, ShowInTaskbar = false,
                ShowActivated = false, Topmost = true, Focusable = false, IsHitTestVisible = false, ResizeMode = ResizeMode.NoResize,
                Width = W + Shadow * 2, Height = H + Shadow * 2, FontFamily = new FontFamily("Bahnschrift"), Content = card
            };
            w.SourceInitialized += delegate
            {
                var h = new WindowInteropHelper(w).Handle;
                SetWindowLong(h, -20, GetWindowLong(h, -20) | 0x08000000 | 0x20 | 0x80); // NOACTIVATE | TRANSPARENT | TOOLWINDOW
            };
            hide.Tick += delegate { hide.Stop(); Leave(); };
        }

        static FrameworkElement Draw(DeviceKind k)
        {
            if (k == DeviceKind.Mouse) return new MouseView();
            if (k == DeviceKind.Gamepad) return new GamepadView();
            return new Viewbox { Child = new KeyboardView() };
        }

        public void Show(DeviceKind kind, string head, string line, bool alert)
        {
            queue.Enqueue(new Item { Kind = kind, Title = head, Text = line, Alert = alert });
            if (!busy) Next();
        }

        /// <summary>Короткий ответ на нажатие: новое значение сразу сменяет прежнее, а не ждёт очереди.</summary>
        public void Flash(DeviceKind kind, string head, string line)
        {
            if (live != null && live.Quick) { title.Text = head; text.Text = line; hide.Stop(); hide.Start(); return; }
            foreach (var i in queue) if (i.Quick) { i.Title = head; i.Text = line; return; }
            queue.Enqueue(new Item { Kind = kind, Title = head, Text = line, Quick = true });
            if (!busy) Next();
        }

        void Next()
        {
            if (queue.Count == 0) { busy = false; w.Hide(); return; }
            busy = true;
            var i = live = queue.Dequeue();
            hide.Interval = i.Quick ? TimeSpan.FromSeconds(2) : Visible;
            picture.Child = Draw(i.Kind);
            title.Text = i.Title; text.Text = i.Text; text.Foreground = i.Alert ? Alarm : Calm;
            var a = SystemParameters.WorkArea;
            w.Left = a.Right - w.Width - 14 + Shadow; w.Top = a.Bottom - w.Height - 14 + Shadow;
            w.Show();
            Animate(0, 1, 26, 0, 260, null);
            hide.Start();
        }

        void Leave() { live = null; Animate(1, 0, 0, 14, 200, Next); }

        void Animate(double o0, double o1, double x0, double x1, int ms, Action done)
        {
            var time = TimeSpan.FromMilliseconds(SystemParameters.ClientAreaAnimation ? ms : 1);
            var ease = new CubicEase { EasingMode = o1 > 0 ? EasingMode.EaseOut : EasingMode.EaseIn };
            var fade = new DoubleAnimation(o0, o1, time);
            if (done != null) fade.Completed += delegate { done(); };
            card.BeginAnimation(UIElement.OpacityProperty, fade);
            slide.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(x0, x1, time) { EasingFunction = ease });
        }

        [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int i);
        [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr h, int i, int v);
    }
}
