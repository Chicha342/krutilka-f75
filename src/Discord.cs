using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Krutilka
{
    public struct MuteState
    {
        public bool Mic, Deaf;
        public MuteState(bool mic, bool deaf) { Mic = mic; Deaf = deaf; }
        public bool Same(MuteState o) { return Mic == o.Mic && Deaf == o.Deaf; }
    }

    /// <summary>
    /// Читает состояние кнопок «микрофон» и «наушники» в окне Discord через специальные возможности Windows.
    /// Ничего не нажимает и не читает больше ничего из окна.
    /// </summary>
    public class DiscordService
    {
        public const int KeyDeafen = 0xDD, KeyMute = 0xDC; // ъ и \
        static readonly string[] ProcessNames = { "Discord", "DiscordPTB", "DiscordCanary", "Vesktop" };

        readonly Settings settings;
        readonly ConcurrentQueue<int> keys = new ConcurrentQueue<int>();
        readonly AutoResetEvent wake = new AutoResetEvent(false);
        TogglePattern mic, deaf;
        IntPtr window;
        MuteState? truth;            // последнее, что сказал сам Discord
        MuteState? guess;            // догадка по нажатию, пока свёрнутый Discord не обновил кнопки
        MuteState sent;
        bool micBeforeDeaf;
        readonly Dictionary<int, bool> keyDeafens = new Dictionary<int, bool> { { KeyDeafen, true }, { KeyMute, false } };

        public event Action<MuteState> Changed;

        public DiscordService(Settings s) { settings = s; }

        public void Start()
        {
            var t = new Thread(Loop) { IsBackground = true, Name = "discord" };
            t.SetApartmentState(ApartmentState.MTA);
            t.Start();
        }

        /// <summary>Вызывается из перехвата клавиш, поэтому только ставит отметку.</summary>
        public void KeyPressed(int vk) { if (settings.ShowDiscord) { keys.Enqueue(vk); wake.Set(); } }
        public void Recheck() { wake.Set(); }

        void Loop()
        {
            while (true)
            {
                int key;
                if (!settings.ShowDiscord)
                {
                    while (keys.TryDequeue(out key)) { }
                    Forget();
                }
                else if (keys.TryDequeue(out key)) AfterKey(key);
                else Poll();
                Publish();
                if (keys.IsEmpty) wake.WaitOne(settings.ShowDiscord && mic != null ? 400 : 3000);
            }
        }

        void Forget() { mic = deaf = null; truth = guess = null; }

        void Publish()
        {
            var now = guess ?? truth ?? new MuteState();
            if (now.Same(sent)) return;
            sent = now;
            if (Changed != null) Changed(now);
        }

        void Poll()
        {
            var fresh = Read();
            if (fresh == null) { Forget(); return; }
            if (truth == null || !fresh.Value.Same(truth.Value) || !WindowHidden()) guess = null;
            truth = fresh;
        }

        void AfterKey(int key)
        {
            if (truth == null) Poll();
            if (truth == null) return;
            var before = truth.Value;
            for (int i = 0; i < 8; i++)
            {
                Thread.Sleep(70);
                Poll();
                if (truth == null) return;
                if (truth.Value.Same(before)) continue;
                keyDeafens[key] = truth.Value.Deaf != before.Deaf; // запоминаем, что клавиша делает на самом деле
                return;
            }
            // Свёрнутое окно может не обновлять кнопки. Тогда считаем, что сочетание сработало.
            if (WindowHidden()) guess = Predict(guess ?? truth.Value, keyDeafens[key]);
        }

        MuteState Predict(MuteState s, bool deafens)
        {
            if (!deafens) return s.Deaf ? new MuteState(false, false) : new MuteState(!s.Mic, false);
            if (s.Deaf) return new MuteState(micBeforeDeaf, false);
            micBeforeDeaf = s.Mic;
            return new MuteState(true, true);
        }

        MuteState? Read()
        {
            try
            {
                if (mic == null && !FindButtons()) return null;
                bool d = deaf.Current.ToggleState == ToggleState.On;
                return new MuteState(d || mic.Current.ToggleState == ToggleState.On, d);
            }
            // Окно могли закрыть или перерисовать: кнопки найдём заново при следующем опросе.
            catch (ElementNotAvailableException) { }
            catch (InvalidOperationException) { }
            catch (COMException) { }
            catch (TimeoutException) { }
            catch (ArgumentException) { }
            mic = deaf = null;
            return null;
        }

        bool FindButtons()
        {
            foreach (var h in Windows())
            {
                var buttons = AutomationElement.FromHandle(h).FindAll(TreeScope.Descendants,
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button));
                TogglePattern first = null;
                foreach (AutomationElement b in buttons)
                {
                    // Эти две кнопки внизу слева идут подряд: сначала микрофон, потом наушники.
                    if (b.Current.ClassName.IndexOf("audioButton", StringComparison.Ordinal) < 0) continue;
                    object p;
                    if (!b.TryGetCurrentPattern(TogglePattern.Pattern, out p)) continue;
                    if (first == null) { first = (TogglePattern)p; continue; }
                    mic = first; deaf = (TogglePattern)p; window = h;
                    return true;
                }
            }
            return false;
        }

        static List<IntPtr> Windows()
        {
            var ids = new HashSet<int>();
            foreach (var n in ProcessNames)
                foreach (var p in Process.GetProcessesByName(n)) { ids.Add(p.Id); p.Dispose(); }
            var res = new List<IntPtr>();
            if (ids.Count == 0) return res;
            EnumWindows((h, l) =>
            {
                int pid;
                GetWindowThreadProcessId(h, out pid);
                if (ids.Contains(pid) && GetWindowTextLength(h) > 0)
                {
                    var c = new System.Text.StringBuilder(64);
                    GetClassName(h, c, 64);
                    if (c.ToString().StartsWith("Chrome_WidgetWin", StringComparison.Ordinal)) res.Add(h);
                }
                return true;
            }, IntPtr.Zero);
            return res;
        }

        bool WindowHidden() { return IsIconic(window) || !IsWindowVisible(window); }

        delegate bool EnumProc(IntPtr h, IntPtr l);
        [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc p, IntPtr l);
        [DllImport("user32.dll")] static extern int GetWindowThreadProcessId(IntPtr h, out int pid);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowTextLength(IntPtr h);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, System.Text.StringBuilder s, int n);
        [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    }

    /// <summary>Маленькие иконки мута в правом верхнем углу. Видны, только когда что-то выключено.</summary>
    public class MuteBadge
    {
        const string MicSolid = "M8,1.5 C6.6,1.5 5.6,2.5 5.6,3.9 L5.6,7.4 C5.6,8.8 6.6,9.8 8,9.8 C9.4,9.8 10.4,8.8 10.4,7.4 L10.4,3.9 C10.4,2.5 9.4,1.5 8,1.5 Z", MicLine = "M3.3,7.4 C3.3,10.2 5.3,12.2 8,12.2 C10.7,12.2 12.7,10.2 12.7,7.4 M8,12.2 L8,14.6";
        const string EarSolid = "M2,8.8 L4.6,8.8 L4.6,13.8 L3.4,13.8 C2.6,13.8 2,13.2 2,12.4 Z M14,8.8 L11.4,8.8 L11.4,13.8 L12.6,13.8 C13.4,13.8 14,13.2 14,12.4 Z", EarLine = "M2,9.5 L2,8 C2,4.6 4.6,2 8,2 C11.4,2 14,4.6 14,8 L14,9.5";
        readonly Window w;
        readonly FrameworkElement micIcon = Icon(MicSolid, MicLine), earIcon = Icon(EarSolid, EarLine);
        IntPtr handle;
        bool wanted;

        static FrameworkElement Icon(string solid, string outline)
        {
            var g = new Grid { Width = 16, Height = 16, Margin = new Thickness(4, 0, 4, 0) };
            Func<string, Brush, double, System.Windows.Shapes.Path> line = (d, b, t) => new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse(d), Stroke = b, StrokeThickness = t,
                StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round
            };
            const string Slash = "M1.5,1.5 L14.5,14.5";
            g.Children.Add(line(outline, Brushes.White, 1.4));
            var body = line(solid, Brushes.White, .6);
            body.Fill = Brushes.White;
            g.Children.Add(body);
            g.Children.Add(line(Slash, new SolidColorBrush(Color.FromRgb(0x1B, 0x21, 0x2E)), 3.4)); // зазор вокруг черты
            g.Children.Add(line(Slash, new SolidColorBrush(Color.FromRgb(0xFF, 0x8F, 0x86)), 1.7));
            return g;
        }

        public MuteBadge()
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(micIcon); row.Children.Add(earIcon);
            w = new Window
            {
                Title = "Мут Discord", WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent, ShowInTaskbar = false,
                ShowActivated = false, Topmost = true, Focusable = false, IsHitTestVisible = false, ResizeMode = ResizeMode.NoResize,
                SizeToContent = SizeToContent.WidthAndHeight, Opacity = 0,
                Content = new Border { CornerRadius = new CornerRadius(13), Height = 26, Padding = new Thickness(5, 0, 5, 0), Background = new SolidColorBrush(Color.FromRgb(0x1B, 0x21, 0x2E)), Child = row }
            };
            w.SourceInitialized += delegate
            {
                handle = new WindowInteropHelper(w).Handle;
                SetWindowLong(handle, -20, GetWindowLong(handle, -20) | 0x08000000 | 0x20 | 0x80); // NOACTIVATE | TRANSPARENT | TOOLWINDOW
            };
            w.SizeChanged += delegate { Place(); };
            // Игры без рамки любят вставать поверх всех, поэтому время от времени возвращаемся наверх.
            var top = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            top.Tick += delegate { if (w.IsVisible) { Place(); SetWindowPos(handle, (IntPtr)(-1), 0, 0, 0, 0, 0x13); } };
            top.Start();
        }

        void Place()
        {
            var a = SystemParameters.WorkArea;
            w.Left = a.Right - w.ActualWidth - 12;
            w.Top = a.Top + 42; // ниже кнопок развёрнутого окна
        }

        public void Update(MuteState s)
        {
            wanted = s.Mic || s.Deaf;
            if (wanted)
            {
                micIcon.Visibility = s.Mic ? Visibility.Visible : Visibility.Collapsed;
                earIcon.Visibility = s.Deaf ? Visibility.Visible : Visibility.Collapsed;
                if (!w.IsVisible) w.Show();
                Place();
            }
            var a = new DoubleAnimation(wanted ? .72 : 0, TimeSpan.FromMilliseconds(140));
            a.Completed += delegate { if (!wanted) w.Hide(); };
            w.BeginAnimation(UIElement.OpacityProperty, a);
        }

        [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int i);
        [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr h, int i, int v);
        [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
    }
}
