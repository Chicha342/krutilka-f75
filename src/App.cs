using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

[assembly: AssemblyTitle("Eclipse")]
[assembly: AssemblyProduct("Eclipse")]
[assembly: AssemblyVersion("3.0.0.0")]
[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8")]

namespace Krutilka
{
    public static class Program
    {
        [STAThread]
        public static void Main(string[] args)
        {
            bool first; // имена прежние, чтобы старая и новая версии не работали одновременно
            using (var mutex = new Mutex(true, "KrutilkaF75.Single", out first))
            using (var show = new EventWaitHandle(false, EventResetMode.AutoReset, "KrutilkaF75.Show"))
            {
                if (!first) { show.Set(); return; }

                var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                var ui = new Controller();
                ThreadPool.RegisterWaitForSingleObject(show, delegate { app.Dispatcher.BeginInvoke(new Action(ui.ShowWindow)); }, null, -1, false);
                ui.Start(Array.IndexOf(args, "--tray") < 0);
                app.Run();
                ui.Dispose();
                GC.KeepAlive(mutex);
            }
        }
    }

    public partial class Controller : IDisposable
    {
        readonly Settings settings = Settings.Load();
        readonly KeyboardService keyboard = new KeyboardService();
        readonly SpotifyService spotify = new SpotifyService();
        KnobHook hook;
        Overlay overlay;
        DiscordService discord;
        DiscordRpc rpc;
        bool rpcLive;
        DiscordBadge badge;
        Forms.NotifyIcon tray;
        Window win;
        KeyboardView board;

        KeyboardState state;                                        // null, пока клавиатура не прочитана
        readonly Dictionary<int, byte> dirtyLed = new Dictionary<int, byte>();
        readonly Dictionary<int, byte> dirtyPalette = new Dictionary<int, byte>();
        bool dirtyKeys, filling, saving, staleRead;
        double brushHue; double brushSat = 1; bool brushOff;        // «кисть» для своих цветов
        int brushSlot = -1;
        readonly DispatcherTimer flush = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(450) };
        readonly DispatcherTimer frame = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(33) };
        readonly Stopwatch clock = Stopwatch.StartNew();
        double lastFrame;

        static readonly Color[] Factory = {
            Color.FromRgb(255,0,0), Color.FromRgb(0,255,0), Color.FromRgb(0,0,255), Color.FromRgb(255,255,0),
            Color.FromRgb(255,0,255), Color.FromRgb(0,255,255), Color.FromRgb(255,255,255) };

        T F<T>(string name) where T : class { return (T)win.FindName(name); }

        static Stream Resource(string name) { return Assembly.GetExecutingAssembly().GetManifestResourceStream(name); }

        public void Start(bool visible)
        {
            using (var s = Resource("MainWindow.xaml")) win = (Window)XamlReader.Load(s);
            board = F<KeyboardView>("Board");
            overlay = new Overlay(spotify, settings);
            discord = new DiscordService(settings);
            rpc = new DiscordRpc(settings);
            badge = new DiscordBadge();
            WireWindow();
            WireLight();
            WireKnob();
            WireKeys();
            WireMore();
            WireDevices();
            WireSetup();
            WireTray();

            try { settings.SyncAutostart(); }
            catch (UnauthorizedAccessException) { }

            keyboard.Loaded += s => OnUi(delegate { OnLoaded(s); });
            keyboard.Changed += d => OnUi(delegate { OnDevice(d); });
            keyboard.Failed += m => OnUi(delegate { saving = false; if (keyboardOnline) SetStatus(m); keyboardFailed = true; });
            keyboard.Saved += () => OnUi(delegate { saving = false; if (HasPending) return; SetStatus("Сохранено"); if (staleRead) keyboard.Reload(); });
            spotify.Changed += (s, byKnob) => OnUi(delegate { OnSpotify(s, byKnob); });

            KeyboardGone("Ищу клавиатуру…");
            devices.Start();
            keyboard.Start();
            spotify.Start();
            // Пока официального подключения нет, то же самое читаем из окна Discord.
            discord.MuteChanged += s => OnUi(delegate { if (!rpcLive) badge.SetMute(s); });
            discord.PingChanged += (ms, about) => OnUi(delegate { if (!rpcLive) badge.SetPing(ms, about); });
            discord.PersonMoved += (name, joined) => OnUi(delegate { if (!rpcLive) badge.ShowPerson(name, joined); });
            rpc.StatusChanged += (s, text) => OnUi(delegate { OnRpc(s, text); });
            rpc.MuteChanged += s => OnUi(delegate { badge.SetMute(s); });
            rpc.PingChanged += ms => OnUi(delegate { badge.SetPing(ms, false); });
            rpc.PersonMoved += (name, joined) => OnUi(delegate { badge.ShowPerson(name, joined); });
            discord.Start();
            rpc.Start();
            hook = new KnobHook(settings, spotify) { DiscordKey = discord.KeyPressed, SearchPressed = () => OnUi(search.Toggle), PresetPressed = () => OnUi(NextPreset) };
            hook.Start();
            if (visible) ShowWindow();
        }

        bool keyboardFailed;

        void OnUi(Action a) { win.Dispatcher.BeginInvoke(a); }
        void SetStatus(string s) { F<TextBlock>("Status").Text = s; }

        // ---------- окно и трей ----------

        void WireWindow()
        {
            win.SourceInitialized += delegate
            {
                int round = 2;
                DwmSetWindowAttribute(new WindowInteropHelper(win).Handle, 33, ref round, 4); // скруглённые углы Windows 11
            };
            using (var i = Resource("app.ico")) win.Icon = System.Windows.Media.Imaging.BitmapFrame.Create(i,
                System.Windows.Media.Imaging.BitmapCreateOptions.None, System.Windows.Media.Imaging.BitmapCacheOption.OnLoad);
            F<Image>("Logo").Source = Logo();
            win.Closing += (s, e) => { if (!quitting) { e.Cancel = true; win.Hide(); } };
            win.IsVisibleChanged += delegate { UpdateActivity(); };
            win.StateChanged += delegate { UpdateActivity(); };
            win.Activated += delegate { ReloadKeyboard(); };
            F<Button>("Minimize").Click += delegate { win.WindowState = WindowState.Minimized; };
            F<Button>("CloseBtn").Click += delegate { win.Close(); };

            RoutedEventHandler tab = delegate
            {
                F<Grid>("PageLight").Visibility = Vis(F<RadioButton>("TabLight").IsChecked == true);
                F<Grid>("PageKeys").Visibility = Vis(F<RadioButton>("TabKeys").IsChecked == true);
            };
            foreach (var n in new[] { "TabLight", "TabKeys" }) F<RadioButton>(n).Checked += tab;

            frame.Tick += delegate
            {
                double now = clock.Elapsed.TotalSeconds;
                bool still = !SystemParameters.ClientAreaAnimation; // уважаем отключённые анимации Windows
                if (page == "PageHome" || page == "PageKeyboard") board.Advance(still ? 0 : Math.Min(.1, now - lastFrame));
                if (page == "PageHome") F<KeyboardView>("BoardSmall").CopyFrom(board);
                lastFrame = now;
            };
            flush.Tick += delegate { Flush(); };
        }

        static Visibility Vis(bool v) { return v ? Visibility.Visible : Visibility.Collapsed; }

        void UpdateActivity()
        {
            bool on = win.IsVisible && win.WindowState != WindowState.Minimized;
            frame.IsEnabled = on;
            spotify.FastPolling = on;
            keyboard.Wanted = on;
            UpdatePolling();
        }

        public void ShowWindow()
        {
            win.Show();
            if (win.WindowState == WindowState.Minimized) win.WindowState = WindowState.Normal;
            win.Activate();
        }

        /// <summary>Для заголовка берём крупный рисунок: уменьшенный, он чётче мелкого при любом масштабе Windows.</summary>
        static ImageSource Logo()
        {
            using (var i = Resource("app.ico"))
            {
                var all = System.Windows.Media.Imaging.BitmapDecoder.Create(i, System.Windows.Media.Imaging.BitmapCreateOptions.None, System.Windows.Media.Imaging.BitmapCacheOption.OnLoad).Frames;
                System.Windows.Media.Imaging.BitmapFrame best = all[0];
                foreach (var f in all) if (f.PixelWidth > best.PixelWidth && f.PixelWidth <= 64) best = f;
                return best;
            }
        }

        class DarkMenu : Forms.ToolStripProfessionalRenderer
        {
            class Colors : Forms.ProfessionalColorTable
            {
                static readonly System.Drawing.Color Back = System.Drawing.Color.FromArgb(0x15, 0x17, 0x1D), Over = System.Drawing.Color.FromArgb(0x2D, 0x31, 0x3C), Edge = System.Drawing.Color.FromArgb(0x3A, 0x3F, 0x4B);
                public override System.Drawing.Color ToolStripDropDownBackground { get { return Back; } }
                public override System.Drawing.Color MenuBorder { get { return Edge; } }
                public override System.Drawing.Color MenuItemBorder { get { return Over; } }
                public override System.Drawing.Color MenuItemSelected { get { return Over; } }
                public override System.Drawing.Color MenuItemSelectedGradientBegin { get { return Over; } }
                public override System.Drawing.Color MenuItemSelectedGradientEnd { get { return Over; } }
            }
            public DarkMenu() : base(new Colors()) { RoundedEdges = false; }
        }

        bool quitting;
        void WireTray()
        {
            var menu = new Forms.ContextMenuStrip { Renderer = new DarkMenu(), ShowImageMargin = false, ForeColor = System.Drawing.Color.FromArgb(0xF2, 0xF3, 0xF6), Font = new System.Drawing.Font("Bahnschrift", 10.5f) };
            menu.Items.Add("Открыть", null, delegate { ShowWindow(); });
            menu.Items.Add("Выйти", null, delegate
            {
                quitting = true;
                tray.Visible = false;
                Application.Current.Shutdown();
            });
            System.Drawing.Icon icon;
            using (var i = Resource("app.ico")) icon = new System.Drawing.Icon(i, Forms.SystemInformation.SmallIconSize);
            tray = new Forms.NotifyIcon { Icon = icon, Text = "Eclipse", ContextMenuStrip = menu, Visible = true };
            tray.MouseClick += (s, e) => { if (e.Button == Forms.MouseButtons.Left) ShowWindow(); };
        }

        public void Dispose() { tray.Dispose(); }

        // ---------- клавиатура ----------

        bool HasPending { get { return dirtyLed.Count > 0 || dirtyPalette.Count > 0 || dirtyKeys; } }

        void OnLoaded(KeyboardState s)
        {
            // Чтение по радио идёт секунды. Если за это время что-то изменили, ответ уже устарел: перечитаем после сохранения.
            if (HasPending || saving) { staleRead = true; return; }
            staleRead = false;
            state = s;
            board.Online = true;
            SetStatus("");
            loadedAt = Environment.TickCount;
            FixKnobMode();
            Fill();
            if (presetWaits) { presetWaits = false; NextPreset(); }
        }

        /// <summary>Менять настройки клавиатуры сейчас нельзя.</summary>
        void KeyboardGone(string why)
        {
            state = null; presetWaits = false;
            dirtyLed.Clear(); dirtyPalette.Clear(); dirtyKeys = false;
            board.Online = false;
            F<Grid>("PageLight").IsEnabled = false;
            F<Grid>("PageLight").Opacity = .45;
            KeyboardOnly(false);
            SetStatus(why);
        }

        void KeyboardOnly(bool on)
        {
            foreach (var n in new[] { "WinLock", "Sides", "Sleeps" })
            {
                F<FrameworkElement>(n).IsEnabled = on;
                F<FrameworkElement>(n).Opacity = on ? 1 : .45;
            }
        }

        // В режиме «подсветка» крутилка не присылает громкость, поэтому возвращаем обычный режим.
        void FixKnobMode()
        {
            if (state != null && settings.KnobEnabled && state.Led[F75.OffKnob] != 0) SetLed(F75.OffKnob, 0);
        }

        void SetLed(int offset, byte value)
        {
            if (state.Led[offset] == value) return;
            state.Led[offset] = value;
            dirtyLed[offset] = value;
            Touch();
        }

        void Touch()
        {
            SetStatus("Сохраняю…");
            flush.Stop(); flush.Start(); // пишем один раз, когда движение закончилось
        }

        void Flush()
        {
            if (saving) return;
            flush.Stop();
            if (!HasPending || state == null) return;
            saving = true;
            keyboard.Apply(new Dictionary<int, byte>(dirtyLed), new Dictionary<int, byte>(dirtyPalette),
                dirtyKeys ? (byte[])state.Keys.Clone() : null);
            dirtyLed.Clear(); dirtyPalette.Clear(); dirtyKeys = false;
        }

        // ---------- подсветка ----------

        int Effect { get { return state.Led[F75.OffEffect]; } }
        int Slot { get { return F75.SlotOffset(EffectDef.Get(Effect) != null ? Effect : 1); } }
        int ColorSlot { get { return state.Led[Slot + 1] & 15; } }

        Color PaletteColor(int effect, int i)
        {
            int o = effect * 21 + i * 3;
            if (PaletteEmpty(effect)) return Factory[i];
            return Color.FromRgb(state.Palette[o], state.Palette[o + 1], state.Palette[o + 2]);
        }

        // У части эффектов палитра в прошивке пустая (все цвета чёрные): показываем и записываем заводские.
        bool PaletteEmpty(int effect)
        {
            for (int o = effect * 21; o < effect * 21 + 21; o++) if (state.Palette[o] != 0) return false;
            return true;
        }

        void EnsurePalette(int effect)
        {
            if (!PaletteEmpty(effect)) return;
            for (int i = 0; i < 7; i++) SetPalette(effect, i, Factory[i]);
        }

        RadioButton Option(Panel parent, string group, string text, object tag, Action<object> pick)
        {
            var r = new RadioButton { Content = text, GroupName = group, Tag = tag, Style = (Style)win.FindResource("Chip") };
            r.Checked += delegate { if (!filling) pick(tag); };
            parent.Children.Add(r);
            return r;
        }

        static void Select(Panel p, object value)
        {
            foreach (RadioButton r in p.Children) r.IsChecked = r.Tag.Equals(value);
        }

        void WireLight()
        {
            foreach (var e in EffectDef.All)
                Option(F<Panel>("Effects"), "effect", e.Name, e.Id, v => { SetLed(F75.OffEffect, (byte)(int)v); Fill(); });

            string[] names = { "Цвет 1", "Цвет 2", "Цвет 3", "Цвет 4", "Цвет 5", "Цвет 6", "Цвет 7", "Радуга" };
            for (int i = 0; i < 8; i++)
            {
                int n = i;
                var r = new RadioButton { GroupName = "color", Tag = i, Style = (Style)win.FindResource("Swatch"), ToolTip = names[i] };
                System.Windows.Automation.AutomationProperties.SetName(r, names[i]);
                if (i == 7) r.Background = Gradient(6, 0, 1, 1, 1);
                r.Checked += delegate { if (!filling) PickSwatch(n); };
                F<Panel>("Swatches").Children.Add(r);
            }
            F<Slider>("Hue").Background = Gradient(12, 0, 1, 1, 1);

            F<Slider>("Bright").ValueChanged += (s, e) =>
            {
                if (filling || state == null) return;
                SetLed(Slot, (byte)e.NewValue); Fill();
            };
            F<Slider>("Speed").ValueChanged += (s, e) =>
            {
                if (filling || state == null) return;
                SetLed(Slot + 1, (byte)((int)e.NewValue << 4 | ColorSlot)); Fill();
            };
            RoutedPropertyChangedEventHandler<double> mix = delegate { if (!filling && state != null) MixColor(); };
            F<Slider>("Hue").ValueChanged += mix;
            F<Slider>("Sat").ValueChanged += mix;

            F<Button>("FactoryColors").Click += delegate
            {
                for (int i = 0; i < 7; i++) SetPalette(Effect, i, Factory[i]);
                Fill();
            };
            F<Button>("FillAll").Click += delegate { PaintKeys(KeyboardView.Keys, BrushColor); };
            F<Button>("ClearAll").Click += delegate { PaintKeys(KeyboardView.Keys, Colors.Black); };
            board.KeyPainted += k => PaintKeys(new[] { k }, BrushColor);
        }

        Color BrushColor { get { return brushOff ? Colors.Black : KeyboardView.Hsv(brushHue, brushSat, 1); } }

        void PaintKeys(IEnumerable<KeyDef> keys, Color c)
        {
            if (state == null) return;
            bool changed = false;
            foreach (var k in keys)
            {
                var a = state.Keys;
                if (a[k.Index] == c.R && a[126 + k.Index] == c.G && a[252 + k.Index] == c.B) continue;
                a[k.Index] = c.R; a[126 + k.Index] = c.G; a[252 + k.Index] = c.B;
                changed = true;
            }
            if (!changed) return;
            dirtyKeys = true;
            Touch();
        }

        void SetPalette(int effect, int i, Color c)
        {
            int o = effect * 21 + i * 3;
            byte[] rgb = { c.R, c.G, c.B };
            bool changed = false;
            for (int n = 0; n < 3; n++)
            {
                if (state.Palette[o + n] == rgb[n]) continue;
                state.Palette[o + n] = rgb[n];
                dirtyPalette[o + n] = rgb[n];
                changed = true;
            }
            if (changed) Touch();
        }

        void PickSwatch(int i)
        {
            if (state == null) return;
            if (Effect == EffectDef.PerKey)
            {
                brushSlot = i; brushOff = i == 7; // последний образец в этом режиме — «без света»
                if (i < 7) ToHueSat(Factory[i], out brushHue, out brushSat);
            }
            else
            {
                if (i < 7) EnsurePalette(Effect);
                SetLed(Slot + 1, (byte)(state.Led[Slot + 1] & 0xF0 | i));
            }
            Fill();
        }

        void MixColor()
        {
            double h = F<Slider>("Hue").Value, s = F<Slider>("Sat").Value;
            if (Effect == EffectDef.PerKey) { brushHue = h; brushSat = s; brushOff = false; brushSlot = -1; }
            else if (ColorSlot < 7) { EnsurePalette(Effect); SetPalette(Effect, ColorSlot, KeyboardView.Hsv(h, s, 1)); }
            Fill(false);
        }

        static void ToHueSat(Color c, out double h, out double s)
        {
            double r = c.R, g = c.G, b = c.B, max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b)), d = max - min;
            s = max == 0 ? 0 : d / max;
            if (d == 0) { h = 0; return; }
            h = max == r ? (g - b) / d : max == g ? 2 + (b - r) / d : 4 + (r - g) / d;
            h /= 6; if (h < 0) h += 1;
        }

        static Brush Gradient(int stops, double h0, double h1, double s0, double s1)
        {
            var g = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 0) };
            for (int i = 0; i <= stops; i++)
            {
                double t = (double)i / stops;
                g.GradientStops.Add(new GradientStop(KeyboardView.Hsv(Math.Min(.9999, h0 + (h1 - h0) * t), s0 + (s1 - s0) * t, 1), t));
            }
            return g;
        }

        /// <summary>Переносит состояние клавиатуры в элементы окна.</summary>
        void Fill(bool moveMixer = true)
        {
            filling = true;
            F<Grid>("PageLight").IsEnabled = true;
            F<Grid>("PageLight").Opacity = 1;
            KeyboardOnly(true);

            var e = EffectDef.Get(Effect) ?? new EffectDef(Effect, "", false, false);
            bool perKey = e.Id == EffectDef.PerKey;
            int bright = state.Led[Slot], speed = state.Led[Slot + 1] >> 4, slot = Math.Min(7, ColorSlot);
            Select(F<Panel>("Effects"), e.Id);
            F<Slider>("Bright").Value = bright;
            F<TextBlock>("BrightValue").Text = bright == 0 ? "выкл" : bright + " из 9";
            F<Slider>("Speed").Value = speed;
            F<TextBlock>("SpeedValue").Text = speed + 1 + " из 5";
            F<FrameworkElement>("SpeedBox").Visibility = e.Speed ? Visibility.Visible : Visibility.Hidden;
            F<FrameworkElement>("ColorBox").Visibility = Vis(e.Color || perKey);
            F<FrameworkElement>("NoColor").Visibility = Vis(!e.Color && !perKey);
            F<FrameworkElement>("PaintTools").Visibility = Vis(perKey);
            F<FrameworkElement>("FactoryColors").Visibility = Vis(!perKey);
            F<TextBlock>("ColorTitle").Text = perKey ? "Выберите цвет и проведите по клавишам" : "Цвет";

            var sw = F<Panel>("Swatches").Children;
            for (int i = 0; i < 7; i++)
                ((RadioButton)sw[i]).Background = new SolidColorBrush(e.Color ? PaletteColor(e.Id, i) : Factory[i]);
            var last = (RadioButton)sw[7];
            last.Background = perKey ? Brushes.Black : Gradient(6, 0, 1, 1, 1);
            last.ToolTip = perKey ? "Без света" : "Радуга";
            int chosen = perKey ? brushSlot : slot;
            for (int i = 0; i < 8; i++) ((RadioButton)sw[i]).IsChecked = i == chosen;

            Color tint = e.Color && slot < 7 ? PaletteColor(e.Id, slot) : Colors.White;
            double h = brushHue, s = brushSat;
            if (!perKey) ToHueSat(tint, out h, out s);
            if (moveMixer)
            {
                if (s > 0) F<Slider>("Hue").Value = h;
                F<Slider>("Sat").Value = s;
            }
            double hue = F<Slider>("Hue").Value;
            F<Slider>("Sat").Background = Gradient(1, hue, hue, 0, 1);
            F<Slider>("Hue").IsEnabled = F<Slider>("Sat").IsEnabled = perKey || slot < 7;

            board.EffectId = e.Id; board.Brightness = bright; board.Speed = speed;
            board.Rainbow = !e.Color || slot == 7; board.Tint = tint; board.KeyColors = state.Keys;

            F<CheckBox>("WinLock").IsChecked = state.Led[F75.OffWinLock] != 0;
            Select(F<Panel>("Sides"), (int)state.Led[F75.OffSide]);
            Select(F<Panel>("Sleeps"), (int)state.Led[F75.OffSleep]);
            filling = false;
        }

        // ---------- сохранение ----------

        void Switch(string name, bool value, Action<bool> set)
        {
            var c = F<CheckBox>(name);
            c.IsChecked = value;
            RoutedEventHandler h = delegate { if (filling) return; set(c.IsChecked == true); SaveSettings(); };
            c.Checked += h; c.Unchecked += h;
        }

        void SaveSettings()
        {
            try { settings.Save(); }
            catch (IOException) { toast.Show(DeviceKind.Keyboard, "Настройки не сохранены", "Windows не дала записать файл", true); }
            catch (UnauthorizedAccessException) { toast.Show(DeviceKind.Keyboard, "Настройки не сохранены", "Windows не дала записать файл", true); }
        }

        // ---------- настройки ----------

        void WireMore()
        {
            Switch("Auto", settings.Autostart, v =>
            {
                settings.Autostart = v;
                try { settings.SyncAutostart(); }
                catch (UnauthorizedAccessException) { toast.Show(DeviceKind.Keyboard, "Автозапуск не изменён", "Windows не разрешила", true); }
            });
            Switch("NotifyOn", settings.Notify, v => settings.Notify = v);
            Switch("DiscordOn", settings.ShowDiscord, v => { settings.ShowDiscord = v; discord.Recheck(); rpc.Recheck(); });
            Switch("PingOn", settings.ShowPing, v => { settings.ShowPing = v; discord.Recheck(); });
            Switch("JoinsOn", settings.ShowJoins, v => { settings.ShowJoins = v; discord.Recheck(); });
            foreach (int ms in new[] { 60, 80, 100, 150, 200 })
                Option(F<Panel>("Pings"), "ping", ms + " мс", ms, v => { settings.PingLimit = (int)v; SaveSettings(); });
            filling = true;
            Select(F<Panel>("Pings"), settings.PingLimit);
            filling = false;
            var lockBox = F<CheckBox>("WinLock");
            RoutedEventHandler h = delegate { if (!filling && state != null) SetLed(F75.OffWinLock, (byte)(lockBox.IsChecked == true ? 1 : 0)); };
            lockBox.Checked += h; lockBox.Unchecked += h;

            string[] sides = { "Выключена", "Заливка", "Дыхание", "Постоянная" };
            for (int i = 0; i < 4; i++)
                Option(F<Panel>("Sides"), "side", sides[i], i, v => { if (state != null) SetLed(F75.OffSide, (byte)(int)v); });
            // единица в прошивке = 30 секунд, 0 = не засыпать
            foreach (int min in new[] { 1, 3, 5, 10, 20, 0 })
                Option(F<Panel>("Sleeps"), "sleep", min == 0 ? "Не засыпать" : min + " мин", min * 2, v => { if (state != null) SetLed(F75.OffSleep, (byte)(int)v); });
        }

        // ---------- подключение к Discord ----------

        void ShowSetup(bool on)
        {
            F<Grid>("PageSetup").Visibility = Vis(on);
            F<Grid>("PageDiscord").Visibility = Vis(!on);
        }

        void WireSetup()
        {
            var id = F<TextBox>("AppId");
            id.Text = settings.DiscordAppId;
            F<Button>("RpcOpen").Click += delegate { ShowSetup(true); };
            F<Button>("SetupBack").Click += delegate { ShowSetup(false); };
            F<Button>("OpenPortal").Click += delegate
            {
                try { Process.Start("https://discord.com/developers/applications"); }
                catch (System.ComponentModel.Win32Exception) { F<TextBlock>("SetupStatus").Text = "Откройте в браузере discord.com/developers/applications"; }
            };
            F<Button>("CopyRedirect").Click += delegate
            {
                try { Clipboard.SetText(DiscordRpc.Redirect); F<TextBlock>("SetupStatus").Text = "Адрес скопирован"; }
                catch (COMException) { F<TextBlock>("SetupStatus").Text = "Буфер обмена занят, попробуйте ещё раз"; }
            };
            F<Button>("RpcConnect").Click += delegate
            {
                var text = id.Text.Trim();
                ulong number;
                if (text.Length < 17 || text.Length > 20 || !ulong.TryParse(text, out number))
                {
                    F<TextBlock>("SetupStatus").Text = "Application ID состоит из 17–20 цифр. Скопируйте его на странице General Information";
                    return;
                }
                settings.DiscordAppId = text;
                SaveSettings();
                F<TextBlock>("SetupStatus").Text = "Подключаюсь…";
                rpc.Connect();
            };
            F<Button>("RpcOff").Click += delegate
            {
                settings.DiscordAppId = "";
                SaveSettings();
                id.Text = "";
                rpc.Disconnect();
            };
            OnRpc(RpcStatus.Off, "");
        }

        void OnRpc(RpcStatus s, string text)
        {
            bool live = s == RpcStatus.Live;
            if (live != rpcLive)
            {
                rpcLive = live;
                discord.Suspended = live;
                badge.SetMute(new MuteState());
                badge.SetPing(0, false);
                discord.Recheck();
                if (live && F<Grid>("PageSetup").Visibility == Visibility.Visible) ShowSetup(false);
            }
            string line =
                live ? "Подключено к Discord. Мут, пинг, входы и выходы видны и во время игры." :
                s == RpcStatus.NoDiscord ? "Жду, когда запустится Discord." :
                s == RpcStatus.NeedAuth ? "Нужно ещё раз разрешить доступ в Discord." :
                s == RpcStatus.Authorizing ? "Разрешите доступ в окне Discord." :
                s == RpcStatus.Failed ? text :
                "Сейчас данные читаются из окна Discord. Пока оно закрыто игрой, входы и выходы не видны, а пинг примерный.";
            F<TextBlock>("RpcStatus").Text = line;
            F<TextBlock>("SetupStatus").Text = s == RpcStatus.Off ? "" : line;
            F<Button>("RpcOpen").Visibility = Vis(!live);
            F<Button>("RpcOff").Visibility = Vis(s != RpcStatus.Off);
        }

        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int v, int size);
    }
}
