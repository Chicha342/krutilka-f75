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
        static Color Darken(Color c, double maxLuminance)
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

    /// <summary>Карточка трека с громкостью. Не забирает фокус и пропускает мышь.</summary>
    public class Overlay
    {
        const double W = 420, H = 104, BarW = 262;
        readonly SpotifyService spotify;
        readonly Window w;
        readonly TextBlock title, artist, value;
        readonly Border bar, fill;
        readonly System.Windows.Controls.Image cover = new System.Windows.Controls.Image { Stretch = Stretch.UniformToFill };
        readonly Border coverBox;
        readonly GradientStop stopA = new GradientStop(CoverArt.Empty.A, 0), stopB = new GradientStop(CoverArt.Empty.B, 1);
        readonly TranslateTransform slide = new TranslateTransform();
        readonly Waves waves;
        readonly DispatcherTimer hide = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.6) };
        CoverArt shown;
        TimeSpan lastFrame;

        static Brush WhiteA(byte a) { return new SolidColorBrush(Color.FromArgb(a, 255, 255, 255)); }
        static bool Animated { get { return SystemParameters.ClientAreaAnimation; } }

        public Overlay(SpotifyService spotify)
        {
            this.spotify = spotify;
            title = new TextBlock { FontSize = 18, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, TextTrimming = TextTrimming.CharacterEllipsis };
            artist = new TextBlock { FontSize = 14, Foreground = WhiteA(215), TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 2, 0, 0) };
            value = new TextBlock { FontSize = 14, Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right };
            fill = new Border { Background = Brushes.White, CornerRadius = new CornerRadius(2.5), HorizontalAlignment = HorizontalAlignment.Left };
            bar = new Border { Height = 5, Width = BarW - 46, CornerRadius = new CornerRadius(2.5), Background = WhiteA(75), Child = fill, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center };

            var volume = new Grid { Margin = new Thickness(0, 9, 0, 0), Height = 18 };
            volume.Children.Add(bar); volume.Children.Add(value);
            var text = new StackPanel { Width = BarW, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 20, 0) };
            text.Children.Add(title); text.Children.Add(artist); text.Children.Add(volume);

            // Обложка прижата к левому краю и растворяется в градиенте.
            var fade = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 0) };
            fade.GradientStops.Add(new GradientStop(Colors.White, .62));
            fade.GradientStops.Add(new GradientStop(Colors.Transparent, 1));
            coverBox = new Border { Width = 126, Height = H, HorizontalAlignment = HorizontalAlignment.Left, ClipToBounds = true, OpacityMask = fade, Child = cover };
            RenderOptions.SetBitmapScalingMode(cover, BitmapScalingMode.HighQuality);

            waves = new Waves { Level = () => spotify.Level };
            var back = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, .55) };
            back.GradientStops.Add(stopA); back.GradientStops.Add(stopB);
            var card = new Grid { Width = W, Height = H, Background = back, Clip = new RectangleGeometry(new Rect(0, 0, W, H), 18, 18), RenderTransform = slide };
            card.Children.Add(waves); card.Children.Add(coverBox); card.Children.Add(text);
            card.Children.Add(new Border { CornerRadius = new CornerRadius(18), BorderThickness = new Thickness(1), BorderBrush = WhiteA(45) });

            w = new Window
            {
                Title = "Громкость Spotify", WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent, ShowInTaskbar = false,
                ShowActivated = false, Topmost = true, Focusable = false, IsHitTestVisible = false, FontFamily = new FontFamily("Bahnschrift"),
                Width = W, Height = H + 16, ResizeMode = ResizeMode.NoResize, UseLayoutRounding = true,
                Content = new Grid { VerticalAlignment = VerticalAlignment.Top, Children = { card } }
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
            waves.Advance(Math.Min(dt, .05));
        }

        public void Show(SpotifyState s)
        {
            Fill(s);
            w.BeginAnimation(UIElement.OpacityProperty, null);
            w.Opacity = 1;
            if (!w.IsVisible)
            {
                var area = SystemParameters.WorkArea;
                w.Left = area.Left + (area.Width - w.Width) / 2;
                w.Top = area.Bottom - w.Height - 14;
                w.Show();
                if (Animated)
                    slide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(16, 0, TimeSpan.FromMilliseconds(200)) { EasingFunction = new CubicEase() });
            }
            hide.Stop(); hide.Start();
        }

        /// <summary>Обновляет видимую карточку, не продлевая её показ (например, обложка пришла позже названия).</summary>
        public void Refresh(SpotifyState s) { if (w.IsVisible) Fill(s); }

        void Fill(SpotifyState s)
        {
            title.Text = !s.Running ? "Spotify не запущен" : s.Track.Length > 0 ? s.Track : "Spotify";
            artist.Text = !s.Running ? "Откройте его, чтобы менять громкость" : !s.HasSound ? "Включите трек" : s.Artist;
            value.Text = s.Muted ? "Тихо" : s.Volume + "%";
            value.Visibility = bar.Visibility = s.HasSound ? Visibility.Visible : Visibility.Hidden;
            fill.Width = s.Muted ? 0 : bar.Width * s.Volume / 100.0;

            var art = s.Running ? s.Cover : CoverArt.Empty;
            if (art == shown) return;
            bool smooth = w.IsVisible && Animated;
            shown = art;
            cover.Source = art.Image;
            Recolor(stopA, art.A, smooth); Recolor(stopB, art.B, smooth);
            if (smooth) coverBox.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(320)));
        }

        static void Recolor(GradientStop stop, Color to, bool smooth)
        {
            stop.BeginAnimation(GradientStop.ColorProperty, new ColorAnimation(to, TimeSpan.FromMilliseconds(smooth ? 320 : 0)));
        }

        [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int i);
        [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr h, int i, int v);
    }
}
