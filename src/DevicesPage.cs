using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace Krutilka
{
    // Страницы окна, список устройств, мышь и джойстик.
    public partial class Controller
    {
        static readonly string[] Pages = { "PageHome", "PageKeyboard", "PageMouse", "PagePad", "PageMusic", "PageDiscord", "PageSetup", "PageMore" };
        static readonly SolidColorBrush Good = new SolidColorBrush(Color.FromRgb(0xF2, 0xF3, 0xF6)), Bad = new SolidColorBrush(Color.FromRgb(0xFF, 0x8F, 0x86)),
            // Цвета самих устройств: жёлтые клавиши, синий огонёк мыши, розовый корпус джойстика.
            KbColor = new SolidColorBrush(Color.FromRgb(0xFF, 0xB1, 0x3D)), MsColor = new SolidColorBrush(Color.FromRgb(0x35, 0xB7, 0xFF)), GpColor = new SolidColorBrush(Color.FromRgb(0xF5, 0x56, 0x8F));

        readonly DeviceWatch devices = new DeviceWatch();
        readonly DeviceNotifier notifier = new DeviceNotifier();
        readonly Toast toast = new Toast();
        readonly Dictionary<DeviceKind, DeviceInfo> known = new Dictionary<DeviceKind, DeviceInfo>();
        string page = "PageHome";
        bool keyboardOnline;
        int loadedAt;

        void Go(string to)
        {
            page = to;
            foreach (var p in Pages) F<FrameworkElement>(p).Visibility = Vis(p == to);
            bool inside = to == "PageKeyboard" || to == "PageMouse" || to == "PagePad";
            F<Button>("Back").Visibility = Vis(inside); F<Image>("Logo").Visibility = Vis(!inside);
            FillTitle();
            UpdatePolling();
            if (to == "PageKeyboard") ReloadKeyboard();
        }

        void FillTitle()
        {
            DeviceInfo d = null;
            if (page == "PageKeyboard") known.TryGetValue(DeviceKind.Keyboard, out d);
            else if (page == "PageMouse") known.TryGetValue(DeviceKind.Mouse, out d);
            else if (page == "PagePad") known.TryGetValue(DeviceKind.Gamepad, out d);
            F<TextBlock>("Title").Text = d == null ? "Eclipse" : d.Name;
            F<TextBlock>("Sub").Text = d == null ? "" : d.Online && d.PercentText.Length > 0 ? d.StateText + ", " + d.PercentText : d.StateText;
        }

        void UpdatePolling()
        {
            bool open = win.IsVisible && win.WindowState != WindowState.Minimized;
            devices.WatchDpi = open && page == "PageMouse";
            padTimer.IsEnabled = open && page == "PagePad";
            UpdateMusic(open);
        }

        // Настройки могли поменять кнопками самой клавиатуры. По радио чтение дольше, поэтому реже.
        void ReloadKeyboard()
        {
            if (HasPending || saving) return;
            DeviceInfo d;
            bool radio = known.TryGetValue(DeviceKind.Keyboard, out d) && d.Link == LinkKind.Radio;
            if (!keyboardFailed && (state == null || Environment.TickCount - loadedAt < (radio ? 60000 : 0))) return;
            keyboardFailed = false;
            keyboard.Reload();
        }

        void WireDevices()
        {
            F<RadioButton>("NavHome").Click += delegate { Go("PageHome"); }; // и повторное нажатие возвращает к списку
            F<RadioButton>("NavHome").Checked += delegate { Go("PageHome"); };
            F<RadioButton>("NavMusic").Checked += delegate { Go("PageMusic"); };
            F<RadioButton>("NavDiscord").Checked += delegate { Go("PageDiscord"); };
            F<RadioButton>("NavMore").Checked += delegate { Go("PageMore"); };
            F<Button>("Back").Click += delegate { Go("PageHome"); };
            F<Button>("TileKb").Click += delegate { Go("PageKeyboard"); };
            F<Button>("TileMs").Click += delegate { Go("PageMouse"); };
            F<Button>("TileGp").Click += delegate { Go("PagePad"); };
            win.PreviewKeyDown += (s, e) =>
            {
                if (e.Key == System.Windows.Input.Key.Escape && F<Button>("Back").Visibility == Visibility.Visible) { Go("PageHome"); e.Handled = true; }
            };

            devices.Changed += d => OnUi(delegate { OnDevice(d); });
            devices.DpiChanged += (dpi, min, max, step) => OnUi(delegate { OnDpi(dpi, min, max, step); });
            devices.DpiSaved += ok => OnUi(delegate { OnDpiSaved(ok); });
            notifier.Notify += (d, title, text, alert) => { if (settings.Notify) toast.Show(d.Kind, title, text, alert); };
            foreach (var k in new[] { DeviceKind.Keyboard, DeviceKind.Mouse, DeviceKind.Gamepad }) FillTile(new DeviceInfo { Kind = k }, true);
            WireMouse();
            WirePad();
        }

        void OnDevice(DeviceInfo d)
        {
            known[d.Kind] = d;
            FillTile(d, false);
            FillTitle();
            notifier.Update(d);
            if (d.Kind == DeviceKind.Keyboard) OnKeyboardLink(d);
            else if (d.Kind == DeviceKind.Mouse) FillMouse();
            else FillPad();
        }

        void FillTile(DeviceInfo d, bool searching)
        {
            string s = d.Kind == DeviceKind.Keyboard ? "Kb" : d.Kind == DeviceKind.Mouse ? "Ms" : "Gp";
            if (d.Name != null) F<TextBlock>("Name" + s).Text = d.Name;
            F<TextBlock>("State" + s).Text = searching ? "Ищу…" : d.StateText;
            F<FrameworkElement>("Pic" + s).Opacity = d.Online ? 1 : .35;

            // Процент показываем и у уснувшего устройства, но с пометкой, когда он получен.
            bool has = d.PercentText.Length > 0;
            var charge = F<TextBlock>("Charge" + s);
            charge.Text = has ? d.PercentText : "–";
            charge.FontSize = d.Percent >= 0 || !has ? 40 : 25;
            bool low = d.Percent >= 0 && d.Percent <= 20 && !d.Charging || d.Level == "Низкий" || d.Level == "Почти пусто";
            charge.Foreground = low ? Bad : Good;
            charge.Opacity = d.Online ? 1 : .5;
            var bar = F<Border>("Bar" + s);
            bar.Width = d.Percent >= 0 ? 130 * d.Percent / 100.0 : 0;
            bar.Background = low ? Bad : d.Kind == DeviceKind.Keyboard ? KbColor : d.Kind == DeviceKind.Mouse ? MsColor : GpColor;
            ((FrameworkElement)bar.Parent).Visibility = d.Percent >= 0 ? Visibility.Visible : Visibility.Hidden;

            string note = "";
            if (searching) { }
            else if (d.Charging) note = "Заряжается";
            else if (has && !d.Online) note = "Было в " + d.ReadAt.ToString("HH:mm");
            else if (!has && d.Online && d.Kind == DeviceKind.Keyboard && d.Link == LinkKind.Cable) note = "По кабелю клавиатура не сообщает заряд";
            else if (!has && d.Online && d.Kind == DeviceKind.Keyboard && d.Link == LinkKind.Bluetooth) note = "Заряд виден через приёмник 2,4 ГГц";
            else if (!has && d.Online) note = d.Link == LinkKind.Cable ? "По кабелю заряд не сообщается" : "Узнаю заряд…";
            F<TextBlock>("Note" + s).Text = note;
        }

        void OnKeyboardLink(DeviceInfo d)
        {
            bool can = d.Online && d.Link != LinkKind.Bluetooth;
            if (can && !keyboardOnline) SetStatus("Читаю настройки…");
            keyboardOnline = can;
            if (can) return;
            KeyboardGone(d.Link == LinkKind.Bluetooth ? "По Bluetooth подсветка не меняется, нужен кабель или 2,4 ГГц" :
                d.Asleep ? "Клавиатура спит, нажмите любую клавишу" :
                d.Link == LinkKind.Radio ? "Клавиатура не на связи, нажмите любую клавишу" : "Подключите кабель или приёмник клавиатуры");
        }

        // ---------- мышь ----------

        int dpi, dpiMin = 200, dpiMax = 12000, dpiStep = 50, dpiShown;
        bool dpiFilling, dpiWaiting;
        readonly DispatcherTimer dpiSend = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };

        void WireMouse()
        {
            foreach (int v in new[] { 400, 800, 1200, 1600, 3200 }) Option(F<Panel>("Dpis"), "dpi", v.ToString(), v, x => PickDpi((int)x));
            F<Slider>("DpiSlider").ValueChanged += (s, e) =>
            {
                if (dpiFilling) return;
                // Шкала логарифмическая: малые значения важнее, чем разница между 11000 и 12000.
                double v = dpiMin * Math.Pow((double)dpiMax / dpiMin, e.NewValue);
                int step = v < 2000 ? dpiStep : dpiStep * 2;
                PickDpi((int)Math.Round(v / step) * step);
            };
            F<Button>("DpiPlus").Click += delegate { PickDpi(dpiShown + dpiStep); };
            F<Button>("DpiMinus").Click += delegate { PickDpi(dpiShown - dpiStep); };
            dpiSend.Tick += delegate { dpiSend.Stop(); dpiWaiting = true; devices.SetDpi(dpiShown); };
            FillMouse();
        }

        void PickDpi(int v)
        {
            v = Math.Max(dpiMin, Math.Min(dpiMax, v));
            if (dpi == 0 || v == dpiShown) return;
            ShowDpi(v);
            dpiSend.Stop(); dpiSend.Start();
        }

        void ShowDpi(int v)
        {
            dpiShown = v;
            dpiFilling = filling = true;
            F<TextBlock>("DpiValue").Text = v > 0 ? v.ToString() : "–";
            if (v > 0) F<Slider>("DpiSlider").Value = Math.Log((double)v / dpiMin) / Math.Log((double)dpiMax / dpiMin);
            Select(F<Panel>("Dpis"), v);
            dpiFilling = filling = false;
        }

        void OnDpi(int now, int min, int max, int step)
        {
            dpi = now; dpiMin = min; dpiMax = max; dpiStep = step;
            if (!dpiSend.IsEnabled && !dpiWaiting) ShowDpi(now);
            FillMouse();
        }

        void OnDpiSaved(bool ok)
        {
            dpiWaiting = false;
            if (dpiSend.IsEnabled) return; // ползунок уже повели дальше
            if (ok) dpi = dpiShown; else ShowDpi(dpi);
            FillMouse();
            if (!ok) F<TextBlock>("DpiNote").Text = "Мышь не приняла значение. Подвигайте ею и попробуйте ещё раз.";
        }

        void FillMouse()
        {
            DeviceInfo d;
            known.TryGetValue(DeviceKind.Mouse, out d);
            bool on = d != null && d.Online && dpi > 0;
            F<FrameworkElement>("DpiBox").IsEnabled = on;
            F<FrameworkElement>("DpiBox").Opacity = on ? 1 : .45;
            if (dpiShown == 0) F<TextBlock>("DpiValue").Text = "–";
            F<TextBlock>("DpiMinText").Text = dpiMin.ToString(); F<TextBlock>("DpiMaxText").Text = dpiMax.ToString();
            bool hub = false;
            foreach (var p in Process.GetProcessesByName("lghub_agent")) { hub = true; p.Dispose(); }
            F<TextBlock>("DpiNote").Text = !on ? (d == null || d.Link == LinkKind.None ? "Вставьте приёмник мыши." : "Мышь спит или выключена. Подвигайте ею.") :
                hub ? "Запущен G HUB. При смене профиля или кнопкой DPI он может вернуть своё значение." :
                "Мышь помнит это значение, пока её не выключат.";
        }

        // ---------- джойстик ----------

        const int PadButtons = 17;
        readonly DispatcherTimer padTimer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(16) };

        void WirePad()
        {
            padTimer.Tick += delegate
            {
                PadState s;
                DeviceInfo d;
                if (!known.TryGetValue(DeviceKind.Gamepad, out d) || !d.Online || !Gamepad.Read(out s)) s = new PadState();
                ShowPad(s);
            };
            F<Button>("PadReset").Click += delegate { F<GamepadView>("PadBig").Seen = 0; FillPad(); };
            FillPad();
        }

        internal void ShowPad(PadState s)
        {
            var v = F<GamepadView>("PadBig");
            if (s.Equals(v.State)) return;
            var seen = v.Seen | s.Buttons;
            bool news = seen != v.Seen;
            v.State = s; v.Seen = seen;
            v.InvalidateVisual();
            if (news) FillPad(); else FillSticks();
        }

        void FillSticks()
        {
            var s = F<GamepadView>("PadBig").State;
            F<TextBlock>("StickL").Text = Stick(s.LX, s.LY); F<TextBlock>("StickR").Text = Stick(s.RX, s.RY);
        }

        static string Stick(double x, double y)
        {
            return "отклонён на " + (int)Math.Round(Math.Min(1, Math.Sqrt(x * x + y * y)) * 100) + "%";
        }

        void FillPad()
        {
            var v = F<GamepadView>("PadBig");
            DeviceInfo d;
            bool on = known.TryGetValue(DeviceKind.Gamepad, out d) && d.Online;
            int n = 0;
            for (int b = (int)v.Seen; b != 0; b &= b - 1) n++;
            v.Opacity = on ? 1 : .35;
            F<TextBlock>("PadCount").Text = n >= PadButtons ? "Все кнопки работают" : "Проверено " + n + " из " + PadButtons;
            F<TextBlock>("PadHint").Text = !on ? "Включите джойстик кнопкой Xbox." : n >= PadButtons ? "Каждая кнопка сработала хотя бы раз." : "Нажимайте кнопки, курки и стики. Проверенные обводятся белым.";
            F<UIElement>("PadReset").Visibility = n > 0 ? Visibility.Visible : Visibility.Hidden;
            FillSticks();
            v.InvalidateVisual();
        }
    }
}