using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Krutilka
{
    /// <summary>Обложка трека и два её главных цвета, затемнённые так, чтобы белый текст читался.</summary>
    public class CoverArt
    {
        public static readonly CoverArt Empty = new CoverArt { A = Color.FromRgb(0x3A, 0x44, 0x59), B = Color.FromRgb(0x1B, 0x21, 0x2E) };
        public BitmapSource Image;
        public Color A, B;

        /// <summary>Вызывается из фонового потока, поэтому картинка замораживается.</summary>
        public static CoverArt From(byte[] file)
        {
            BitmapSource img;
            try
            {
                using (var ms = new MemoryStream(file))
                    img = BitmapDecoder.Create(ms, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
            }
            catch (NotSupportedException) { return Empty; }
            catch (FileFormatException) { return Empty; }

            var small = new FormatConvertedBitmap(new TransformedBitmap(img, new ScaleTransform(40.0 / img.PixelWidth, 40.0 / img.PixelHeight)), PixelFormats.Bgra32, null, 0);
            int w = small.PixelWidth, h = small.PixelHeight;
            var px = new byte[w * h * 4];
            small.CopyPixels(px, w * 4, 0);

            // Корзины по оттенку; последняя собирает серые пиксели.
            const int Bins = 18;
            var sum = new double[Bins + 1, 4];
            for (int i = 0; i < px.Length; i += 4)
            {
                if (px[i + 3] < 128) continue;
                double b = px[i], g = px[i + 1], r = px[i + 2], max = Math.Max(r, Math.Max(g, b)), d = max - Math.Min(r, Math.Min(g, b));
                double sat = max == 0 ? 0 : d / max;
                int bin = Bins; double weight = .12;
                if (sat > .2 && max > 40)
                {
                    double hue = max == r ? (g - b) / d : max == g ? 2 + (b - r) / d : 4 + (r - g) / d;
                    bin = (int)(((hue + 6) % 6) / 6 * Bins) % Bins;
                    weight = sat * max / 255;
                }
                sum[bin, 0] += r * weight; sum[bin, 1] += g * weight; sum[bin, 2] += b * weight; sum[bin, 3] += weight;
            }

            int first = Best(sum, -1), second = Best(sum, first);
            var a = Average(sum, first);
            // Одноцветной обложке вторым цветом служит более тёмный оттенок того же.
            var c = second >= 0 && sum[second, 3] > sum[first, 3] * .12 ? Average(sum, second) : Scale(a, .5);
            img.Freeze();
            return new CoverArt { Image = img, A = Lift(Darken(a, .17), .035), B = Lift(Darken(c, .07), .008) };
        }

        // Почти чёрная обложка: подсвечиваем её же оттенком с примесью холодного серого, чтобы градиент остался виден.
        static Color Lift(Color c, double minLuminance)
        {
            for (int i = 0; i < 60 && .2126 * Linear(c.R) + .7152 * Linear(c.G) + .0722 * Linear(c.B) < minLuminance; i++)
                c = Color.FromRgb((byte)Math.Ceiling(c.R + (0x40 - c.R) * .06), (byte)Math.Ceiling(c.G + (0x44 - c.G) * .06), (byte)Math.Ceiling(c.B + (0x4E - c.B) * .06));
            return c;
        }

        static int Best(double[,] sum, int except)
        {
            int best = -1, bins = sum.GetLength(0) - 1;
            for (int i = 0; i <= bins; i++)
            {
                if (except >= 0)
                {
                    int gap = Math.Abs(i - except);
                    if (i == except || except < bins && i < bins && Math.Min(gap, bins - gap) < 2) continue;
                }
                if (sum[i, 3] > 0 && (best < 0 || sum[i, 3] > sum[best, 3])) best = i;
            }
            return best < 0 && except < 0 ? bins : best;
        }

        static Color Average(double[,] s, int i)
        {
            double n = Math.Max(s[i, 3], 1e-6);
            return Color.FromRgb((byte)(s[i, 0] / n), (byte)(s[i, 1] / n), (byte)(s[i, 2] / n));
        }

        static double Linear(byte v) { double c = v / 255.0; return c <= .03928 ? c / 12.92 : Math.Pow((c + .055) / 1.055, 2.4); }
        static Color Scale(Color c, double k) { return Color.FromRgb((byte)(c.R * k), (byte)(c.G * k), (byte)(c.B * k)); }
        public static Color Darken(Color c, double maxLuminance)
        {
            while (.2126 * Linear(c.R) + .7152 * Linear(c.G) + .0722 * Linear(c.B) > maxLuminance) c = Scale(c, .95);
            return c;
        }
    }

    /// <summary>Волны, высота которых следует за звуком Spotify.</summary>
    class Waves : FrameworkElement
    {
        public Func<float> Level;
        double time, level, peak = .2;
        static readonly double[,] Shape = {
            // высота, частота 1, скорость 1, частота 2, скорость 2, прозрачность
            { 1.00, .016, 1.1, .031, -1.7, .10 },
            { .80, .021, -1.5, .043, 2.1, .13 },
            { .58, .028, 2.0, .057, -2.6, .17 } };

        public void Advance(double dt)
        {
            double raw = Level == null ? 0 : Level();
            // Тихие и громкие записи должны двигаться одинаково заметно.
            peak = Math.Max(Math.Max(raw, .05), peak - dt * .06);
            double target = raw / peak;
            level += (target - level) * Math.Min(1, dt * (target > level ? 16 : 4.5)); // резкий подъём, мягкий спад
            time += dt * (.5 + level * 1.3);
            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext dc)
        {
            double w = ActualWidth, h = ActualHeight;
            for (int n = 0; n < Shape.GetLength(0); n++)
            {
                double amp = Shape[n, 0] * (3 + level * h * .36), mid = h * .74 - level * h * .12;
                var top = new Point[(int)(w / 5) + 2];
                for (int i = 0; i < top.Length; i++)
                {
                    double x = i * 5;
                    double y = .62 * Math.Sin(x * Shape[n, 1] + time * Shape[n, 2] + n) + .38 * Math.Sin(x * Shape[n, 3] + time * Shape[n, 4]);
                    double envelope = .45 + .55 * Math.Sin(Math.PI * Math.Min(1, x / w)); // к краям волна ниже
                    top[i] = new Point(x, mid + y * amp * envelope);
                }
                byte alpha = (byte)(255 * Shape[n, 5]);
                Draw(dc, top, h, alpha);
            }
        }

        static void Draw(DrawingContext dc, Point[] top, double h, byte alpha)
        {
            var fill = new LinearGradientBrush(Color.FromArgb(alpha, 255, 255, 255), Color.FromArgb(0, 255, 255, 255), 90);
            var body = new StreamGeometry();
            using (var c = body.Open())
            {
                c.BeginFigure(new Point(0, h), true, true);
                c.PolyLineTo(top, false, true);
                c.LineTo(new Point(top[top.Length - 1].X, h), false, false);
            }
            dc.DrawGeometry(fill, null, body);
            var line = new StreamGeometry();
            using (var c = line.Open())
            {
                c.BeginFigure(top[0], false, false);
                c.PolyLineTo(top, true, true);
            }
            dc.DrawGeometry(null, new Pen(new SolidColorBrush(Color.FromArgb((byte)Math.Min(255, alpha * 2.2), 255, 255, 255)), 1.3), line);
        }
    }

    /// <summary>Пластинка: обложка вращается, блик стоит на месте, по краю белая дуга громкости.</summary>
    class Vinyl : FrameworkElement
    {
        public const double Size = 140;
        const double R = Size / 2, Label = 47, SecondsPerTurn = 5;
        readonly RotateTransform turn = new RotateTransform(0, R, R);
        ImageSource cover;
        double part, speed;
        public bool Playing;
        public bool ShowVolume = true;

        static readonly Brush Black = Frozen(new RadialGradientBrush(Color.FromRgb(0x26, 0x27, 0x2B), Color.FromRgb(0x0C, 0x0D, 0x0F)));
        static readonly Brush Empty = Frozen(new SolidColorBrush(Color.FromRgb(0x4B, 0x50, 0x5C))), Hole = Frozen(new SolidColorBrush(Color.FromRgb(0xEE, 0xEF, 0xF2)));
        static readonly Pen Groove = Line(16, .8), Track = Line(50, 4), Rim = Line(60, 1), Volume = Line(255, 4);

        static Brush Frozen(Brush b) { b.Freeze(); return b; }
        static Pen Line(byte alpha, double w)
        {
            var p = new Pen(new SolidColorBrush(Color.FromArgb(alpha, 255, 255, 255)), w) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            p.Freeze(); return p;
        }

        public Vinyl() { Width = Height = Size; RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality); }

        public void Set(ImageSource image, double volume)
        {
            if (image == cover && volume == part) return;
            cover = image; part = volume; InvalidateVisual();
        }

        public void Advance(double dt)
        {
            // Как настоящая: разгоняется и останавливается не сразу.
            speed += ((Playing ? 1 : 0) - speed) * Math.Min(1, dt * 3);
            turn.Angle = (turn.Angle + dt * speed * 360 / SecondsPerTurn) % 360;
        }

        protected override void OnRender(DrawingContext dc)
        {
            var c = new Point(R, R);
            dc.DrawEllipse(Black, null, c, R, R);
            for (double r = Label + 3; r < R - 9; r += 2.6) dc.DrawEllipse(null, Groove, c, r, r);

            dc.PushTransform(turn);
            Brush label = Empty;
            if (cover != null) label = new ImageBrush(cover) { Stretch = Stretch.UniformToFill };
            dc.DrawEllipse(label, null, c, Label, Label);
            dc.Pop();

            // Два неподвижных блика: по ним и видно, что вращается именно пластинка.
            dc.DrawGeometry(Shine(-62), null, Wedge(-62)); dc.DrawGeometry(Shine(118), null, Wedge(118));
            dc.DrawEllipse(null, Rim, c, Label, Label);
            dc.DrawEllipse(Black, null, c, 7, 7);
            dc.DrawEllipse(Hole, null, c, 2.5, 2.5);

            if (!ShowVolume) return;
            dc.DrawEllipse(null, Track, c, R - 4, R - 4);
            if (part >= .999) dc.DrawEllipse(null, Volume, c, R - 4, R - 4);
            else if (part > 0) dc.DrawGeometry(null, Volume, Arc(c, R - 4, -90, 360 * part));
        }

        static Point At(Point c, double r, double deg) { double a = deg * Math.PI / 180; return new Point(c.X + Math.Cos(a) * r, c.Y + Math.Sin(a) * r); }

        static Geometry Arc(Point c, double r, double from, double sweep)
        {
            var g = new StreamGeometry();
            using (var s = g.Open())
            {
                s.BeginFigure(At(c, r, from), false, false);
                s.ArcTo(At(c, r, from + sweep), new Size(r, r), 0, sweep > 180, SweepDirection.Clockwise, true, false);
            }
            g.Freeze(); return g;
        }

        static Geometry Wedge(double middle)
        {
            var c = new Point(R, R); const double half = 24;
            var g = new StreamGeometry();
            using (var s = g.Open())
            {
                s.BeginFigure(c, true, true);
                s.LineTo(At(c, R - 7, middle - half), false, false);
                s.ArcTo(At(c, R - 7, middle + half), new Size(R - 7, R - 7), 0, false, SweepDirection.Clockwise, false, false);
            }
            g.Freeze(); return g;
        }

        static Brush Shine(double middle)
        {
            var c = new Point(R, R);
            var b = new LinearGradientBrush { MappingMode = BrushMappingMode.Absolute, StartPoint = At(At(c, 45, middle), 20, middle - 90), EndPoint = At(At(c, 45, middle), 20, middle + 90) };
            b.GradientStops.Add(new GradientStop(Color.FromArgb(0, 255, 255, 255), 0));
            b.GradientStops.Add(new GradientStop(Color.FromArgb(46, 255, 255, 255), .5));
            b.GradientStops.Add(new GradientStop(Color.FromArgb(0, 255, 255, 255), 1));
            return b;
        }
    }

    /// <summary>Сама карточка, обычная или с пластинкой. Одна и та же на экране и в предпросмотре.</summary>
    class CardFace : Grid
    {
        const double W = 420, H = 104, BarW = 262, VinylW = 430, PlateH = 92;
        readonly TextBlock title, artist, value, time, title2, artist2, value2, time2;
        readonly Border bar, fill, coverBox, edge;
        readonly StackPanel text;
        readonly Grid card, disc, volume;
        readonly System.Windows.Controls.Image cover = new System.Windows.Controls.Image { Stretch = Stretch.UniformToFill };
        readonly GradientStop stopA = new GradientStop(CoverArt.Empty.A, 0), stopB = new GradientStop(CoverArt.Empty.B, 1);
        readonly Waves waves;
        readonly Vinyl vinyl = new Vinyl { HorizontalAlignment = HorizontalAlignment.Left };
        public readonly TranslateTransform Slide = new TranslateTransform();
        CardStyle style = CardStyle.Cover;
        CardLook look = CardLook.Standard;
        string key = CardStyle.Cover + CardLook.Standard.ToString();
        CoverArt shown;

        static Brush WhiteA(byte a) { return new SolidColorBrush(Color.FromArgb(a, 255, 255, 255)); }
        static Visibility Vis(bool v) { return v ? Visibility.Visible : Visibility.Collapsed; }

        /// <summary>Размер без масштаба.</summary>
        public Size Natural { get { return style == CardStyle.Vinyl ? new Size(VinylW, Vinyl.Size) : new Size(W, H); } }

        public CardFace(Func<float> level)
        {
            VerticalAlignment = VerticalAlignment.Top;
            title = new TextBlock { FontSize = 18, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, TextTrimming = TextTrimming.CharacterEllipsis };
            artist = new TextBlock { FontSize = 14, Foreground = WhiteA(215), TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 2, 0, 0) };
            value = new TextBlock { FontSize = 14, Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right };
            fill = new Border { Background = Brushes.White, CornerRadius = new CornerRadius(2.5), HorizontalAlignment = HorizontalAlignment.Left };
            bar = new Border { Height = 5, Width = BarW - 46, CornerRadius = new CornerRadius(2.5), Background = WhiteA(75), Child = fill, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center };

            volume = new Grid { Margin = new Thickness(0, 9, 0, 0), Height = 18 };
            volume.Children.Add(bar); volume.Children.Add(value);
            text = new StackPanel { Width = BarW, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 20, 0) };
            time = new TextBlock { FontSize = 12.5, Foreground = WhiteA(190), VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(10, 0, 0, 1) };
            var second = new DockPanel();
            DockPanel.SetDock(time, Dock.Right);
            second.Children.Add(time); second.Children.Add(artist);
            text.Children.Add(title); text.Children.Add(second); text.Children.Add(volume);

            // Обложка прижата к левому краю и растворяется в градиенте.
            var fade = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 0) };
            fade.GradientStops.Add(new GradientStop(Colors.White, .62));
            fade.GradientStops.Add(new GradientStop(Colors.Transparent, 1));
            coverBox = new Border { Width = 126, Height = H, HorizontalAlignment = HorizontalAlignment.Left, ClipToBounds = true, OpacityMask = fade, Child = cover };
            RenderOptions.SetBitmapScalingMode(cover, BitmapScalingMode.HighQuality);

            waves = new Waves { Level = level };
            var back = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, .55) };
            back.GradientStops.Add(stopA); back.GradientStops.Add(stopB);
            card = new Grid { Width = W, Height = H, Background = back, Clip = new RectangleGeometry(new Rect(0, 0, W, H), 18, 18), RenderTransform = Slide };
            card.Children.Add(waves); card.Children.Add(coverBox); card.Children.Add(text);
            edge = new Border { CornerRadius = new CornerRadius(18), BorderThickness = new Thickness(1), BorderBrush = WhiteA(45) };
            card.Children.Add(edge);

            title2 = new TextBlock { FontSize = 17, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, TextTrimming = TextTrimming.CharacterEllipsis };
            artist2 = new TextBlock { FontSize = 14, Foreground = WhiteA(215), TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 3, 0, 0) };
            value2 = new TextBlock { FontSize = 25, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Right };
            time2 = new TextBlock { FontSize = 12.5, Foreground = WhiteA(190), HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 1, 0, 0) };
            var left = new StackPanel { VerticalAlignment = VerticalAlignment.Center }; left.Children.Add(title2); left.Children.Add(artist2);
            var right = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 0, 0) }; right.Children.Add(value2); right.Children.Add(time2);
            var row = new DockPanel { Margin = new Thickness(Vinyl.Size / 2 + 14, 0, 26, 0) };
            DockPanel.SetDock(right, Dock.Right);
            row.Children.Add(right); row.Children.Add(left);
            var plate = new Border
            {
                Background = back, CornerRadius = new CornerRadius(PlateH / 2), Height = PlateH, Margin = new Thickness(Vinyl.Size / 2, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center, BorderBrush = WhiteA(45), BorderThickness = new Thickness(1), Child = row
            };
            disc = new Grid { Width = VinylW, Height = Vinyl.Size, RenderTransform = Slide, Visibility = Visibility.Collapsed };
            disc.Children.Add(plate); disc.Children.Add(vinyl);
            Children.Add(card); Children.Add(disc);
        }

        /// <summary>Применяет вид. false, если ничего не изменилось.</summary>
        public bool Apply(CardStyle s, CardLook l)
        {
            var k = s + l.ToString();
            if (k == key) return false;
            key = k; style = s; look = l; shown = null;
            bool round = s == CardStyle.Vinyl;
            disc.Visibility = Vis(round); card.Visibility = Vis(!round);
            LayoutTransform = l.Scale == 100 ? Transform.Identity : new ScaleTransform(l.Scale / 100.0, l.Scale / 100.0);
            Opacity = l.Opacity / 100.0;

            card.Clip = new RectangleGeometry(new Rect(0, 0, W, H), l.Corner, l.Corner);
            edge.CornerRadius = new CornerRadius(l.Corner);
            coverBox.Visibility = Vis(l.Has(CardPart.Cover));
            text.Width = l.Has(CardPart.Cover) ? BarW : W - 44; // без обложки тексту достаётся вся ширина
            bar.Width = text.Width - 46;
            artist.Visibility = artist2.Visibility = Vis(l.Has(CardPart.Artist));
            time.Visibility = time2.Visibility = Vis(l.Has(CardPart.Time));
            volume.Visibility = Vis(l.Has(CardPart.Volume));
            waves.Visibility = Vis(l.Has(CardPart.Waves));
            vinyl.ShowVolume = l.Has(CardPart.Volume);
            vinyl.InvalidateVisual();
            return true;
        }

        public void Advance(double dt)
        {
            if (style == CardStyle.Vinyl) vinyl.Advance(dt);
            else if (waves.Visibility == Visibility.Visible) waves.Advance(dt);
        }

        public void Fill(SpotifyState s, bool smooth)
        {
            title.Text = !s.Running ? s.OffTitle : s.Track.Length > 0 ? s.Track : s.SourceName;
            artist.Text = !s.Running ? (s.Source == MusicSource.SoundCloud ? "Включите трек в Firefox" : "Откройте его, чтобы менять громкость") : !s.HasSound ? "Включите трек" : s.Artist;
            value.Text = s.Muted ? "Тихо" : s.Volume + "%";
            value.Visibility = bar.Visibility = s.HasSound ? Visibility.Visible : Visibility.Hidden;
            fill.Width = s.Muted ? 0 : bar.Width * s.Volume / 100.0;

            time.Text = time2.Text = s.Running && s.HasSound ? s.TimeText : "";
            title2.Text = title.Text; artist2.Text = artist.Text;
            value2.Text = value.Text; value2.Visibility = look.Has(CardPart.Volume) ? value.Visibility : Visibility.Collapsed;
            vinyl.Playing = s.Playing && look.Has(CardPart.Spin);
            vinyl.Set(s.Running && look.Has(CardPart.Cover) ? s.Cover.Image : null, s.HasSound && !s.Muted ? s.Volume / 100.0 : 0);

            var art = s.Running ? s.Cover : CoverArt.Empty;
            if (art == shown) return;
            shown = art;
            cover.Source = art.Image;
            Color a = art.A, b = art.B;
            if (look.Color == CardColor.Dark) { a = Color.FromRgb(0x23, 0x26, 0x2E); b = Color.FromRgb(0x0E, 0x0F, 0x13); }
            else if (look.Color == CardColor.Own) { a = CoverArt.Darken(KeyboardView.Hsv(look.Hue / 360.0, .72, .8), .13); b = CoverArt.Darken(KeyboardView.Hsv(look.Hue / 360.0, .8, .5), .025); }
            Recolor(stopA, a, smooth); Recolor(stopB, b, smooth);
            if (smooth) coverBox.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(320)));
        }

        static void Recolor(GradientStop stop, Color to, bool smooth)
        {
            stop.BeginAnimation(GradientStop.ColorProperty, new ColorAnimation(to, TimeSpan.FromMilliseconds(smooth ? 320 : 0)));
        }
    }

    /// <summary>Окно с карточкой поверх остальных. Не забирает фокус и пропускает мышь.</summary>
    public class Overlay
    {
        const double Edge = 30, Below = 16;          // отступ от края экрана; запас окна под выезд снизу
        readonly Window w;
        readonly CardFace face;
        readonly Settings settings;
        readonly DispatcherTimer hide = new DispatcherTimer();
        TimeSpan lastFrame;

        static bool Animated { get { return SystemParameters.ClientAreaAnimation; } }

        public Overlay(SpotifyService spotify, Settings settings)
        {
            this.settings = settings;
            face = new CardFace(() => spotify.Level);
            w = new Window
            {
                Title = "Громкость Spotify", WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent, ShowInTaskbar = false,
                ShowActivated = false, Topmost = true, Focusable = false, IsHitTestVisible = false, FontFamily = new FontFamily("Bahnschrift"),
                ResizeMode = ResizeMode.NoResize, UseLayoutRounding = true,
                Content = face
            };
            w.SourceInitialized += delegate
            {
                var h = new WindowInteropHelper(w).Handle;
                SetWindowLong(h, -20, GetWindowLong(h, -20) | 0x08000000 | 0x20 | 0x80); // NOACTIVATE | TRANSPARENT | TOOLWINDOW
            };
            w.IsVisibleChanged += delegate
            {
                spotify.CardVisible = w.IsVisible;
                CompositionTarget.Rendering -= OnFrame;
                if (w.IsVisible && Animated) CompositionTarget.Rendering += OnFrame;
            };
            hide.Tick += delegate
            {
                hide.Stop();
                var a = new DoubleAnimation(0, TimeSpan.FromMilliseconds(220));
                a.Completed += delegate { if (!hide.IsEnabled) w.Hide(); };
                w.BeginAnimation(UIElement.OpacityProperty, a);
            };
        }

        void OnFrame(object sender, EventArgs e)
        {
            var now = ((RenderingEventArgs)e).RenderingTime;
            double dt = (now - lastFrame).TotalSeconds;
            if (dt < .015) return; // не чаще 60 кадров в секунду даже на быстрых мониторах
            lastFrame = now;
            face.Advance(Math.Min(dt, .05));
        }

        public void Show(SpotifyState s)
        {
            var look = settings.ActiveLook;
            if (face.Apply(settings.Card, look)) w.Hide(); // у видов разный размер окна
            w.Width = Math.Ceiling(face.Natural.Width * look.Scale / 100.0);
            w.Height = Math.Ceiling(face.Natural.Height * look.Scale / 100.0) + Below;
            face.Fill(s, w.IsVisible && Animated);
            w.BeginAnimation(UIElement.OpacityProperty, null);
            w.Opacity = 1;
            if (!w.IsVisible)
            {
                Place(look);
                w.Show();
                if (Animated)
                    face.Slide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(16, 0, TimeSpan.FromMilliseconds(200)) { EasingFunction = new CubicEase() });
            }
            hide.Interval = TimeSpan.FromSeconds(look.Tenths / 10.0);
            hide.Stop(); hide.Start();
        }

        void Place(CardLook look)
        {
            var area = SystemParameters.WorkArea;
            if (look.AtCursor)
            {
                double k = SystemParameters.PrimaryScreenWidth / System.Windows.Forms.Screen.PrimaryScreen.Bounds.Width; // пиксели в единицы WPF
                var r = System.Windows.Forms.Screen.FromPoint(System.Windows.Forms.Cursor.Position).WorkingArea;
                area = new Rect(r.X * k, r.Y * k, r.Width * k, r.Height * k);
            }
            int col = look.Place % 3, row = look.Place / 3;
            w.Left = col == 0 ? area.Left + Edge : col == 1 ? area.Left + (area.Width - w.Width) / 2 : area.Right - w.Width - Edge;
            w.Top = row == 0 ? area.Top + Edge : row == 1 ? area.Top + (area.Height - w.Height + Below) / 2 : area.Bottom - w.Height + Below - Edge;
        }

        /// <summary>Обновляет видимую карточку, не продлевая её показ (например, обложка пришла позже названия).</summary>
        public void Refresh(SpotifyState s) { if (w.IsVisible) face.Fill(s, Animated); }
        [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int i);
        [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr h, int i, int v);
    }
}
