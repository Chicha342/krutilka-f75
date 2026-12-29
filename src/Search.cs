using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Threading;

namespace Krutilka
{
    /// <summary>
    /// Находит трек в самом Spotify и включает его. Ключи и вход не нужны: открываем поиск официальной ссылкой spotify:search
    /// и нажимаем кнопку «Слушать» у первого найденного трека.
    /// </summary>
    static class SpotifySearch
    {
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
        [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int cmd);

        static readonly string[] PlayWords = { "Слушать", "Воспроизвести", "Включить", "Play", "Відтворити", "Слухати" };

        class Item { public string Name, Url; public bool Link; public AutomationElement Element; }

        /// <summary>Возвращает название включённого трека. Не получилось: KeyboardException с понятным текстом.</summary>
        /// <param name="back">Окно, в которое надо вернуть человека, когда Spotify выйдет вперёд.</param>
        public static string Play(string query, IntPtr back, Action<string> found = null)
        {
            var window = SpotifyWindow();
            bool started = window != null, hidden = started && IsIconic((IntPtr)window.Current.NativeWindowHandle);
            string old = "", seen = ""; // первый трек на странице до поиска и при прошлом взгляде на неё
            bool same = false;
            if (started)
                try { int page; var items = Look(window, query, out page, out same); int i = Track(items, page); if (i >= 0) old = items[i].Url; }
                catch (ElementNotAvailableException) { }
                catch (COMException) { }
                catch (InvalidOperationException) { }
                catch (TimeoutException) { }
            try { Process.Start("spotify:search:" + Uri.EscapeDataString(query)); }
            catch (System.ComponentModel.Win32Exception) { throw new KeyboardException("Spotify не установлен"); }

            var clock = Stopwatch.StartNew();
            bool returned = back == IntPtr.Zero;
            string name = null;
            while (name == null && clock.Elapsed.TotalSeconds < (started ? 9 : 25))
            {
                Thread.Sleep(200);
                try
                {
                    window = SpotifyWindow();
                    if (window == null) continue;
                    var h = (IntPtr)window.Current.NativeWindowHandle;
                    if (!returned) returned = GoBack(h, back);
                    int page; bool match;
                    var items = Look(window, query, out page, out match);
                    int track = Track(items, page);
                    var url = track < 0 ? "" : items[track].Url;
                    // Spotify обновляет страницу по частям: ждём, пока первый трек сменится и дважды подряд окажется тем же.
                    bool fresh = same || url != old || match && clock.Elapsed.TotalSeconds > 2.5;
                    if (url.Length > 0 && fresh && url == seen) { name = PlayTrack(items, page, track); if (name != null && found != null) found(name); }
                    seen = url;
                }
                catch (ElementNotAvailableException) { }
                catch (COMException) { }
                catch (InvalidOperationException) { }
                catch (TimeoutException) { }
            }
            // Нажатие на «Слушать» ещё раз выводит Spotify вперёд, поэтому следим за этим чуть дольше.
            for (int i = 0; i < 15 && back != IntPtr.Zero && window != null; i++) { GoBack((IntPtr)window.Current.NativeWindowHandle, back); Thread.Sleep(100); }
            if (hidden && window != null) ShowWindow((IntPtr)window.Current.NativeWindowHandle, 7); // свернуть, не меняя фокус
            if (name == null) throw new KeyboardException("Такой трек не нашёлся");
            return name;
        }

        static bool GoBack(IntPtr spotify, IntPtr back)
        {
            if (back == spotify || GetForegroundWindow() != spotify) return back == spotify;
            Front.Give(back);
            return Front.GetForegroundWindow() == back; // не вышло: попробуем ещё раз
        }

        static AutomationElement SpotifyWindow()
        {
            var ids = new HashSet<int>();
            foreach (var p in Process.GetProcessesByName("Spotify")) { ids.Add(p.Id); p.Dispose(); }
            foreach (AutomationElement w in AutomationElement.RootElement.FindAll(TreeScope.Children, new PropertyCondition(AutomationElement.ClassNameProperty, "Chrome_WidgetWin_1")))
                if (ids.Contains(w.Current.ProcessId)) return w;
            return null;
        }

        static string Plain(string s) { return Uri.UnescapeDataString(s).Replace('+', ' ').Trim(); }

        static int Track(List<Item> items, int page) { return page < 0 ? -1 : items.FindIndex(page, i => i.Url.Contains("/track/")); }

        /// <summary>Кнопки и ссылки окна Spotify. page: где начинается страница поиска; match: на ней уже наш запрос.</summary>
        static List<Item> Look(AutomationElement window, string query, out int page, out bool match)
        {
            var c = new CacheRequest();
            c.Add(AutomationElement.NameProperty); c.Add(AutomationElement.ControlTypeProperty);
            c.Add(ValuePattern.Pattern); c.Add(ValuePattern.ValueProperty);
            AutomationElementCollection all;
            using (c.Activate())
                all = window.FindAll(TreeScope.Descendants, new OrCondition(
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Hyperlink),
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button)));
            var items = new List<Item>();
            foreach (AutomationElement e in all)
            {
                object v;
                bool link = e.Cached.ControlType == ControlType.Hyperlink;
                items.Add(new Item { Element = e, Link = link, Name = e.Cached.Name ?? "",
                    Url = link && e.TryGetCachedPattern(ValuePattern.Pattern, out v) ? ((ValuePattern)v).Cached.Value ?? "" : "" });
            }

            page = items.FindIndex(i => i.Url.Contains("/search/"));
            // Часть ссылок ещё хранит прошлый запрос, поэтому достаточно одной с нашим.
            match = items.Exists(i => i.Url.Contains("/search/") && Plain(Plain(i.Url.Substring(i.Url.IndexOf("/search/") + 8).Split((char)47)[0])) == Plain(query));
            return items;
        }

        static string PlayTrack(List<Item> items, int page, int track)
        {
            string title = items[track].Name;

            // Кнопка подписана просто «Слушать» рядом с главным результатом или «Слушать … название» в строке списка.
            Item button = null;
            for (int i = track + 1; i < items.Count && i <= track + 6 && button == null; i++)
                if (Array.IndexOf(PlayWords, items[i].Name) >= 0) button = items[i];
            for (int i = page; i < items.Count && button == null; i++)
                if (!items[i].Link && items[i].Name.Contains(title) && Array.Exists(PlayWords, w => items[i].Name.StartsWith(w + " ", StringComparison.OrdinalIgnoreCase))) button = items[i];
            if (button == null) return null;
            ((InvokePattern)button.Element.GetCurrentPattern(InvokePattern.Pattern)).Invoke();

            string artist = track + 1 < items.Count && items[track + 1].Url.Contains("/artist/") ? items[track + 1].Name : "";
            return artist.Length > 0 ? title + ", " + artist : title;
        }
    }

    /// <summary>Windows не даёт выводить окна вперёд кому попало, поэтому просим от имени того окна, которое сейчас впереди.</summary>
    static class Front
    {
        [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [DllImport("user32.dll")] static extern bool AttachThreadInput(uint a, uint b, bool on);
        [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
        [DllImport("user32.dll")] static extern void mouse_event(uint flags, int x, int y, uint data, UIntPtr extra);

        /// <summary>1: другим программам нельзя выходить вперёд, 2: снова можно. Windows сама снимает запрет, когда человек переключает окна.</summary>
        [DllImport("user32.dll")] public static extern bool LockSetForegroundWindow(uint code);

        public static void Give(IntPtr h)
        {
            mouse_event(0, 0, 0, 0, UIntPtr.Zero); // пустое событие ввода: после него Windows разрешает нам переключить окно
            uint pid, other = GetWindowThreadProcessId(GetForegroundWindow(), out pid), mine = GetCurrentThreadId();
            bool joined = other != 0 && other != mine && AttachThreadInput(mine, other, true);
            SetForegroundWindow(h);
            if (joined) AttachThreadInput(mine, other, false);
        }
    }

    /// <summary>Одно поле поверх окон: ввёл название, нажал Enter, трек заиграл в Spotify.</summary>
    public class SearchBox
    {
        const double W = 560, H = 68, Shadow = 26;
        readonly Window w;
        readonly TextBox box;
        readonly TextBlock hint, note;
        readonly Border noteBox;
        readonly Grid root;
        readonly TranslateTransform slide = new TranslateTransform();
        readonly DispatcherTimer close = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.2) };
        bool busy, closing;
        IntPtr back;                      // где человек был до поиска

        static Brush B(uint c) { var b = new SolidColorBrush(Color.FromRgb((byte)(c >> 16), (byte)(c >> 8), (byte)c)); b.Freeze(); return b; }

        public SearchBox()
        {
            box = new TextBox
            {
                FontSize = 23, Foreground = B(0xF2F3F6), CaretBrush = B(0xF2F3F6), Background = Brushes.Transparent, BorderThickness = new Thickness(0),
                VerticalContentAlignment = VerticalAlignment.Center, MaxLength = 150, SelectionBrush = B(0x7C8698)
            };
            AutomationProperties.SetName(box, "Название трека");
            hint = new TextBlock { Text = "Какой трек включить?", FontSize = 23, Foreground = B(0x8D94A3), VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false, Margin = new Thickness(3, 0, 0, 0) };
            var lens = new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse("M9,1 A8,8 0 1 0 9,17 A8,8 0 1 0 9,1 M15,15 L21,21"), Stroke = B(0xA6ACB9), StrokeThickness = 2.4,
                StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 16, 0)
            };
            var row = new DockPanel { Margin = new Thickness(24, 0, 22, 2) };
            DockPanel.SetDock(lens, Dock.Left);
            var field = new Grid(); field.Children.Add(hint); field.Children.Add(box);
            row.Children.Add(lens); row.Children.Add(field);

            note = new TextBlock { FontSize = 14.5, Foreground = B(0xF2F3F6), TextTrimming = TextTrimming.CharacterEllipsis };
            noteBox = new Border
            {
                Background = B(0x22252E), CornerRadius = new CornerRadius(11), Padding = new Thickness(14, 7, 14, 8), Margin = new Thickness(0, H + 10, 0, 0), Child = note,
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Visibility = Visibility.Collapsed
            };
            root = new Grid { Width = W, Height = H + 54, Margin = new Thickness(Shadow), RenderTransform = slide };
            root.Children.Add(new Border
            {
                Height = H, VerticalAlignment = VerticalAlignment.Top, Background = B(0x15171D), CornerRadius = new CornerRadius(H / 2),
                BorderBrush = B(0x3A3F4B), BorderThickness = new Thickness(1), Effect = new DropShadowEffect { BlurRadius = 26, ShadowDepth = 5, Direction = 270, Opacity = .55 }
            });
            root.Children.Add(new Border { Height = H, VerticalAlignment = VerticalAlignment.Top, Child = row });
            root.Children.Add(noteBox);
            w = new Window
            {
                Title = "Поиск трека", WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent, ShowInTaskbar = false, Topmost = true,
                ResizeMode = ResizeMode.NoResize, SizeToContent = SizeToContent.WidthAndHeight, FontFamily = new FontFamily("Bahnschrift"), Content = root
            };
            w.SourceInitialized += delegate
            {
                var h = new WindowInteropHelper(w).Handle;
                SetWindowLong(h, -20, GetWindowLong(h, -20) | 0x80); // TOOLWINDOW: не показывать в Alt+Tab
            };
            box.TextChanged += delegate { hint.Visibility = box.Text.Length == 0 ? Visibility.Visible : Visibility.Hidden; if (!busy) Say(""); };
            w.PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.Escape) { Hide(); e.Handled = true; }
                else if (e.Key == Key.Enter) { Go(); e.Handled = true; }
            };
            w.Deactivated += delegate { if (!busy) Hide(); };
            w.Closing += (s, e) => { e.Cancel = true; Hide(); };
            close.Tick += delegate { Hide(); };
            new WindowInteropHelper(w).EnsureHandle(); // окно готово заранее, поэтому и в первый раз открывается сразу
        }

        void Say(string s) { note.Text = s; noteBox.Visibility = s.Length > 0 ? Visibility.Visible : Visibility.Collapsed; }

        public void Toggle() { if (w.IsVisible && !closing) Hide(); else Show(); }

        public void Show()
        {
            if (busy) return;
            close.Stop(); closing = false;
            box.Text = ""; box.IsReadOnly = false; Say("");
            double k = SystemParameters.PrimaryScreenWidth / System.Windows.Forms.Screen.PrimaryScreen.Bounds.Width;
            var a = System.Windows.Forms.Screen.FromPoint(System.Windows.Forms.Cursor.Position).WorkingArea;
            w.Left = (a.X + a.Width / 2.0) * k - W / 2 - Shadow;
            w.Top = (a.Y + a.Height * .3) * k - Shadow;
            var now = Front.GetForegroundWindow();
            if (now != new WindowInteropHelper(w).Handle) back = now;
            w.Show();
            Animate(0, 1, -12, 0, 170, null);
            // Окно открывается по клавише из чужого окна, поэтому Windows нужно попросить отдать ввод явно.
            var h = new WindowInteropHelper(w).Handle;
            Front.Give(h);
            w.Activate();
            box.Focus(); Keyboard.Focus(box);
        }

        void Hide()
        {
            if (!w.IsVisible || closing) return;
            close.Stop(); closing = true;
            Animate(1, 0, 0, -8, 130, delegate { if (closing) { closing = false; w.Hide(); } });
        }

        void Go()
        {
            var q = box.Text.Trim();
            if (q.Length == 0 || busy) return;
            busy = true; box.IsReadOnly = true;
            Say("Ищу в Spotify…");
            Front.LockSetForegroundWindow(1);
            var t = new Thread(delegate()
            {
                string said; bool ok = false;
                try { said = "Включаю: " + SpotifySearch.Play(q, back, name => w.Dispatcher.BeginInvoke(new Action(delegate { Say("Включаю: " + name); }))); ok = true; }
                catch (KeyboardException e) { said = e.Message; }
                catch (Exception e) { said = "Не получилось: " + e.Message; }
                w.Dispatcher.BeginInvoke(new Action(delegate
                {
                    Front.LockSetForegroundWindow(2);
                    busy = false; box.IsReadOnly = false;
                    Say(said);
                    if (ok || !w.IsActive) { close.Stop(); close.Start(); } else box.SelectAll();
                }));
            }) { IsBackground = true, Name = "search" };
            t.SetApartmentState(ApartmentState.MTA);
            t.Start();
        }

        void Animate(double o0, double o1, double y0, double y1, int ms, Action done)
        {
            var time = TimeSpan.FromMilliseconds(SystemParameters.ClientAreaAnimation ? ms : 1);
            var fade = new DoubleAnimation(o0, o1, time);
            if (done != null) fade.Completed += delegate { done(); };
            root.BeginAnimation(UIElement.OpacityProperty, fade);
            slide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(y0, y1, time) { EasingFunction = new CubicEase() });
        }

        [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int i);
        [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr h, int i, int v);
    }
}