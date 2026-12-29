using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace Krutilka
{
    // Музыка: крутилка, карточка трека и её настройка, полоса на главном экране, быстрые клавиши.
    public partial class Controller
    {
        const string PlayShape = "M0,0 L14,8 L0,16 Z", PauseShape = "M0,0 L4.5,0 L4.5,15 L0,15 Z M9,0 L13.5,0 L13.5,15 L9,15 Z";

        CardFace preview;
        SearchBox search;
        SpotifyState lastSpotify = new SpotifyState();
        string trackKey = "";
        ImageSource homeCover;
        readonly DispatcherTimer previewTimer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(16) };
        readonly DispatcherTimer homeTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        double previewAt;

        void WireKnob()
        {
            spotify.Mode = settings.Source;
            Switch("KnobOn", settings.KnobEnabled, v => { settings.KnobEnabled = v; FixKnobMode(); });
            Switch("Fallback", settings.FallbackToSystem, v => settings.FallbackToSystem = v);
            foreach (int n in new[] { 1, 2, 4, 5, 10 })
                Option(F<Panel>("Steps"), "step", n + "%", n, v => { settings.Step = (int)v; SaveSettings(); });
            Action<string, PressAction> press = (t, a) =>
                Option(F<Panel>("Presses"), "press", t, a, v => { settings.Press = (PressAction)v; SaveSettings(); });
            press("Пауза и треки", PressAction.Player);
            press("Без звука", PressAction.Mute);
            Action<string, MusicSource> source = (t, m) =>
                Option(F<Panel>("Sources"), "source", t, m, v => { settings.Source = spotify.Mode = (MusicSource)v; SaveSettings(); FillSource(); spotify.Recheck(); });
            source("Что играет", MusicSource.Auto); source("Spotify", MusicSource.Spotify); source("SoundCloud", MusicSource.SoundCloud);
            filling = true;
            Select(F<Panel>("Steps"), settings.Step);
            Select(F<Panel>("Presses"), settings.Press);
            Select(F<Panel>("Sources"), settings.Source);
            filling = false;
            FillSource();

            board.KnobTurned += d => spotify.Turn(d * settings.Step);
            board.KnobPressed += delegate { hook.Press(); };
            F<Button>("HomePrev").Click += delegate { spotify.Previous(); };
            F<Button>("HomePlay").Click += delegate { spotify.PlayPause(); };
            F<Button>("HomeNext").Click += delegate { spotify.Next(); };
            homeTimer.Tick += delegate { FillHomeTime(); };
            WireCard();
        }

        void FillSource()
        {
            string fox = lastSpotify.Linked ? " Расширение Firefox подключено: двигается громкость самого SoundCloud, другие вкладки не затрагиваются." :
                " Громкость SoundCloud меняется вместе с остальными вкладками Firefox. Чтобы двигать ползунок самого сайта, поставьте расширение Eclipse.";
            F<TextBlock>("SourceNote").Text =
                settings.Source == MusicSource.Spotify ? "Крутилка и карточка работают только со Spotify." :
                settings.Source == MusicSource.SoundCloud ? "Крутилка и карточка работают с вкладкой SoundCloud в Firefox." + fox :
                "Крутилка сама переходит на то, что играет: Spotify или вкладку SoundCloud в Firefox." + fox;
        }

        void OnSpotify(SpotifyState s, bool byKnob)
        {
            bool linked = s.Linked != lastSpotify.Linked;
            lastSpotify = s;
            if (linked) FillSource();
            if (byKnob && s.HasSound && s.Volume != board.Volume) board.Spin(s.Volume > board.Volume ? 1 : -1);
            board.HasSound = s.HasSound; board.Volume = s.Volume; board.Muted = s.Muted;
            bool cloud = s.Source == MusicSource.SoundCloud;
            string title = !s.Running ? s.OffTitle : s.Track.Length > 0 ? s.Track : s.HasSound ? s.SourceName : "Включите трек",
                artist = !s.Running ? (cloud ? "Включите трек во вкладке Firefox" : "Откройте его, и крутилка подхватит громкость") : s.Artist.Length > 0 ? s.Artist : s.SourceName;
            F<TextBlock>("BigVolume").Text = F<TextBlock>("HomeVolume").Text = !s.HasSound ? "–" : s.Muted ? "Тихо" : s.Volume + "%";
            F<TextBlock>("Track").Text = F<TextBlock>("HomeTrack").Text = title;
            F<TextBlock>("Artist").Text = F<TextBlock>("HomeArtist").Text = artist;
            foreach (var n in new[] { "HomePrev", "HomePlay", "HomeNext" }) { F<Button>(n).IsEnabled = s.Running && s.Track.Length > 0; F<Button>(n).Opacity = F<Button>(n).IsEnabled ? 1 : .4; }
            F<Button>("HomePlay").Tag = s.Playing ? PauseShape : PlayShape;
            var image = s.Running ? s.Cover.Image : null;
            if (image != homeCover)
            {
                homeCover = image;
                F<Border>("HomeCover").Background = image == null ? (Brush)win.FindResource("Paper") : new ImageBrush(image) { Stretch = Stretch.UniformToFill };
            }
            FillHomeTime();
            if (previewTimer.IsEnabled) preview.Fill(s, true);

            string key = s.Track.Length > 0 ? s.Artist + "\n" + s.Track : "";
            bool changed = trackKey.Length > 0 && key.Length > 0 && key != trackKey;
            if (key.Length > 0) trackKey = key;
            if (settings.ShowOverlay && (byKnob || changed && s.Playing && settings.ActiveLook.OnTrack)) overlay.Show(s);
            else overlay.Refresh(s);
        }

        void FillHomeTime()
        {
            F<Border>("HomeLine").Width = 300 * lastSpotify.Progress;
            F<TextBlock>("HomeTime").Text = lastSpotify.Running ? lastSpotify.TimeText : "";
        }

        // ---------- вид карточки ----------

        void WireCard()
        {
            preview = new CardFace(() => spotify.Level);
            F<Viewbox>("Preview").Child = preview;
            Action<string, int> card = (t, v) => Option(F<Panel>("Cards"), "card", t, v, x =>
            {
                settings.ShowOverlay = (int)x > 0;
                if ((int)x > 0) settings.Card = (int)x == 2 ? CardStyle.Vinyl : CardStyle.Cover;
                LookChanged();
            });
            card("Обложка", 1); card("Пластинка", 2); card("Не показывать", 0);
            Switch("LookOn", settings.Look.On, v => { settings.Look.On = v; LookChanged(); });
            Switch("LookCursor", settings.Look.AtCursor, v => settings.Look.AtCursor = v);
            Switch("LookTrack", settings.Look.OnTrack, v => settings.Look.OnTrack = v);

            Action<string, CardPart> part = (t, p) =>
            {
                var c = new CheckBox { Content = t, Tag = p, Style = (Style)win.FindResource("Part") };
                RoutedEventHandler h = delegate
                {
                    if (filling) return;
                    settings.Look.Parts = c.IsChecked == true ? settings.Look.Parts | p : settings.Look.Parts & ~p;
                    LookChanged();
                };
                c.Checked += h; c.Unchecked += h;
                F<Panel>("Parts").Children.Add(c);
            };
            part("Обложка", CardPart.Cover); part("Исполнитель", CardPart.Artist); part("Время", CardPart.Time);
            part("Громкость", CardPart.Volume); part("Волны", CardPart.Waves); part("Вращение", CardPart.Spin);
            Action<string, CardColor> back = (t, c) => Option(F<Panel>("Backs"), "back", t, c, v => { settings.Look.Color = (CardColor)v; LookChanged(); });
            back("Из обложки", CardColor.Cover); back("Тёмный", CardColor.Dark); back("Свой цвет", CardColor.Own);

            string[] places = { "Слева сверху", "Сверху", "Справа сверху", "Слева", "По центру", "Справа", "Слева снизу", "Снизу", "Справа снизу" };
            for (int i = 0; i < 9; i++)
            {
                int n = i;
                var r = new RadioButton { GroupName = "place", Tag = i, Style = (Style)win.FindResource("Spot"), ToolTip = places[i] };
                AutomationProperties.SetName(r, places[i]);
                r.Checked += delegate { if (!filling) { settings.Look.Place = n; LookChanged(); } };
                F<Panel>("Places").Children.Add(r);
            }
            Action<string, Action<int>> slide = (name, set) => F<Slider>(name).ValueChanged += (s, e) => { if (!filling) { set((int)Math.Round(e.NewValue)); LookChanged(); } };
            slide("LookScale", v => settings.Look.Scale = v); slide("LookTime", v => settings.Look.Tenths = v); slide("LookOpacity", v => settings.Look.Opacity = v);
            slide("LookCorner", v => settings.Look.Corner = v); slide("LookHue", v => settings.Look.Hue = v);
            F<Slider>("LookHue").Background = Gradient(12, 0, 1, .75, .75);
            F<Button>("LookReset").Click += delegate { settings.Look = new CardLook { On = true }; LookChanged(); };
            F<Button>("ShowCard").Click += delegate { overlay.Show(lastSpotify); };
            F<Button>("ToKnob").Click += delegate { F<RadioButton>("TabKnob").IsChecked = true; F<RadioButton>("NavMusic").IsChecked = true; };
            RoutedEventHandler tab = delegate
            {
                bool c = F<RadioButton>("TabCard").IsChecked == true;
                F<Grid>("PageCard").Visibility = Vis(c); F<Grid>("PageKnob").Visibility = Vis(!c); F<Button>("ShowCard").Visibility = Vis(c);
                UpdatePolling();
            };
            F<RadioButton>("TabCard").Checked += tab; F<RadioButton>("TabKnob").Checked += tab;
            previewTimer.Tick += delegate
            {
                double now = clock.Elapsed.TotalSeconds, dt = Math.Min(.05, now - previewAt);
                previewAt = now;
                if (SystemParameters.ClientAreaAnimation) preview.Advance(dt);
            };
            lookSave.Tick += delegate { lookSave.Stop(); SaveSettings(); };
            FillLook();
        }

        // Ползунок меняет значение десятки раз подряд, а файл достаточно записать один раз.
        readonly DispatcherTimer lookSave = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };

        void LookChanged() { FillLook(); lookSave.Stop(); lookSave.Start(); }

        void FillLook()
        {
            filling = true;
            var l = settings.Look;
            bool vinyl = settings.Card == CardStyle.Vinyl, on = l.On && settings.ShowOverlay;
            Select(F<Panel>("Cards"), !settings.ShowOverlay ? 0 : vinyl ? 2 : 1);
            F<CheckBox>("LookOn").IsChecked = l.On;
            F<CheckBox>("LookOn").IsEnabled = settings.ShowOverlay; F<CheckBox>("LookOn").Opacity = settings.ShowOverlay ? 1 : .45;
            F<TextBlock>("LookNote").Text = !settings.ShowOverlay ? "Карточка не появляется, крутилка работает как обычно." :
                l.On ? "Карточка выглядит так, как вы настроили ниже." : "Сейчас стандартный вид. Включите, чтобы изменить его под себя.";
            foreach (var n in new[] { "LookLeft", "LookRight" }) { F<UIElement>(n).IsEnabled = on; F<UIElement>(n).Opacity = on ? 1 : .4; }
            foreach (CheckBox c in F<Panel>("Parts").Children)
            {
                var p = (CardPart)c.Tag;
                c.IsChecked = l.Has(p);
                c.Visibility = Vis(p == CardPart.Waves ? !vinyl : p == CardPart.Spin ? vinyl : true);
            }
            Select(F<Panel>("Backs"), l.Color);
            F<UIElement>("LookHue").Visibility = l.Color == CardColor.Own ? Visibility.Visible : Visibility.Hidden;
            foreach (RadioButton r in F<Panel>("Places").Children) r.IsChecked = (int)r.Tag == l.Place;
            F<CheckBox>("LookCursor").IsChecked = l.AtCursor; F<CheckBox>("LookTrack").IsChecked = l.OnTrack;
            F<Slider>("LookScale").Value = l.Scale; F<TextBlock>("ScaleText").Text = l.Scale + "%";
            F<Slider>("LookTime").Value = l.Tenths; F<TextBlock>("TimeText").Text = (l.Tenths / 10.0).ToString("0.0") + " с";
            F<Slider>("LookOpacity").Value = l.Opacity; F<TextBlock>("OpacityText").Text = l.Opacity + "%";
            F<Slider>("LookCorner").Value = l.Corner; F<TextBlock>("CornerText").Text = l.Corner == 0 ? "нет" : l.Corner.ToString();
            F<UIElement>("CornerBox").Visibility = vinyl ? Visibility.Hidden : Visibility.Visible;
            F<Slider>("LookHue").Value = l.Hue;
            filling = false;
            preview.Apply(settings.Card, settings.ActiveLook);
            preview.Fill(lastSpotify, false);
            F<Viewbox>("Preview").Opacity = settings.ShowOverlay ? 1 : .35;
        }

        /// <summary>Волны и пластинка в окне двигаются, только пока их видно.</summary>
        void UpdateMusic(bool open)
        {
            bool card = open && page == "PageMusic" && F<RadioButton>("TabCard").IsChecked == true;
            if (card && !previewTimer.IsEnabled) { previewAt = clock.Elapsed.TotalSeconds; preview.Fill(lastSpotify, false); }
            previewTimer.IsEnabled = card;
            spotify.PreviewVisible = card;
            homeTimer.IsEnabled = open && page == "PageHome";
        }

        // ---------- быстрые клавиши ----------

        void WireKeys()
        {
            search = new SearchBox();
            Switch("SearchOn", settings.SearchOn, v => settings.SearchOn = v);
            Switch("PresetOn", settings.PresetOn, v => settings.PresetOn = v);
            F<Button>("TrySearch").Click += delegate { search.Show(); };
            F<Button>("SearchKey").Click += delegate { Record("SearchKey", h => settings.SearchKey = h); };
            F<Button>("PresetKey").Click += delegate { Record("PresetKey", h => settings.PresetKey = h); };
            win.Deactivated += delegate { if (hook != null && hook.Capture != null) { hook.Capture = null; FillKeys(); } };
            FillKeys();
        }

        void FillKeys()
        {
            F<Button>("SearchKey").Content = settings.SearchKey.Text;
            F<Button>("PresetKey").Content = settings.PresetKey.Text;
        }

        void Record(string button, Action<Hotkey> set)
        {
            FillKeys();
            F<Button>(button).Content = "Нажмите сочетание, Esc отменит";
            hook.Capture = h => OnUi(delegate
            {
                bool taken = h != null && h.ToString() == (button == "SearchKey" ? settings.PresetKey : settings.SearchKey).ToString();
                if (h != null && !taken) { set(h); SaveSettings(); }
                FillKeys();
                if (taken) F<Button>(button).Content = "Уже занято, нажмите ещё раз";
            });
        }

        bool presetWaits;

        /// <summary>Включает следующий встроенный эффект. Работает и при закрытом окне.</summary>
        void NextPreset()
        {
            if (!keyboardOnline) { toast.Flash(DeviceKind.Keyboard, "Подсветка", "Клавиатура не на связи"); return; }
            if (state == null) // ещё не прочитали: переключим, как только узнаем, что включено сейчас
            {
                if (!presetWaits) { presetWaits = true; toast.Flash(DeviceKind.Keyboard, "Подсветка", "Читаю настройки клавиатуры…"); keyboard.Reload(); }
                return;
            }
            var list = new List<EffectDef>();
            foreach (var e in EffectDef.All) if (e.Id != EffectDef.PerKey) list.Add(e);
            var next = list[(list.FindIndex(e => e.Id == Effect) + 1) % list.Count];
            byte bright = state.Led[Slot];
            SetLed(F75.OffEffect, (byte)next.Id);
            if (state.Led[Slot] == 0 && bright > 0) SetLed(Slot, bright); // яркость у каждого эффекта своя, иначе свет бы просто погас
            Fill();
            toast.Flash(DeviceKind.Keyboard, "Подсветка", next.Name);
        }
    }
}