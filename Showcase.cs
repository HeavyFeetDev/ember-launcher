using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using IOPath = System.IO.Path;

namespace Ember
{
    /// The AAA pass: key art in the header (crossfaded, panned with the mouse, slowly zooming), header colours taken
    /// from it, a Stats tab with play time and frame rate per session, shimmer placeholders while things load, and a
    /// command palette on Ctrl+K.
    public partial class MainWindow
    {
        // ================= key art =================

        string shownArt;
        bool artOnA;
        Vector parallaxTarget, parallaxNow;
        bool parallaxRunning;

        void InitShowcase()
        {
            foreach (var img in new[] { HeroArtA, HeroArtB })
            {
                var g = new TransformGroup();
                g.Children.Add(new ScaleTransform(1.12, 1.12));
                g.Children.Add(new TranslateTransform());
                img.RenderTransform = g;
            }
            Hero.MouseMove += (s, e) =>
            {
                var p = e.GetPosition(Hero);
                double nx = Hero.ActualWidth > 0 ? p.X / Hero.ActualWidth - 0.5 : 0, ny = Hero.ActualHeight > 0 ? p.Y / Hero.ActualHeight - 0.5 : 0;
                parallaxTarget = new Vector(-nx * 28, -ny * 16);
                StartParallax();
            };
            Hero.MouseLeave += (s, e) => { parallaxTarget = new Vector(0, 0); StartParallax(); };
            PreviewKeyDown += Palette_PreviewKeyDown;
            MakeGrain();
            Hero.SizeChanged += (s, e) => HeroShadow.Height = e.NewSize.Height;
            NavPills.SizeChanged += (s, e) => MoveGlider(false);
            foreach (var rb in NavPills.Children.OfType<RadioButton>()) rb.Checked += (s, e) => Dispatcher.BeginInvoke(new Action(() => MoveGlider()), System.Windows.Threading.DispatcherPriority.Loaded);
            StateChanged += (s, e) => UpdateAmbient();
            Activated += (s, e) => UpdateAmbient();
            Deactivated += (s, e) => UpdateAmbient();
            IsVisibleChanged += (s, e) => UpdateAmbient();
        }

        // ================= glass: ambient art, grain, glass cards, tab glider =================

        static readonly Dictionary<string, ImageSource> blurred = new Dictionary<string, ImageSource>(StringComparer.OrdinalIgnoreCase);
        string ambientArt;
        bool ambOnA;

        /// The art, shrunk to 96 px and box-blurred three times: scaled up over the window it is a soft wash of colour.
        /// Made once per picture, so showing it costs nothing afterwards.
        static ImageSource Blurred(string path)
        {
            lock (blurred) if (blurred.TryGetValue(path, out var hit)) return hit;
            var b = new System.Windows.Media.Imaging.BitmapImage();
            b.BeginInit(); b.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad; b.DecodePixelWidth = 96; b.UriSource = new Uri(path); b.EndInit();
            var src = new System.Windows.Media.Imaging.FormatConvertedBitmap(b, PixelFormats.Bgra32, null, 0);
            int w = src.PixelWidth, h = src.PixelHeight;
            var px = new byte[w * h * 4]; src.CopyPixels(px, w * 4, 0);
            var tmp = new byte[px.Length];
            const int R = 3;
            for (int pass = 0; pass < 3; pass++)
            {
                for (int y = 0; y < h; y++)          // horizontal
                    for (int x = 0; x < w; x++)
                        for (int c = 0; c < 4; c++)
                        {
                            int sum = 0, n = 0;
                            for (int k = -R; k <= R; k++) { int xx = Math.Clamp(x + k, 0, w - 1); sum += px[(y * w + xx) * 4 + c]; n++; }
                            tmp[(y * w + x) * 4 + c] = (byte)(sum / n);
                        }
                for (int y = 0; y < h; y++)          // vertical
                    for (int x = 0; x < w; x++)
                        for (int c = 0; c < 4; c++)
                        {
                            int sum = 0, n = 0;
                            for (int k = -R; k <= R; k++) { int yy = Math.Clamp(y + k, 0, h - 1); sum += tmp[(yy * w + x) * 4 + c]; n++; }
                            px[(y * w + x) * 4 + c] = (byte)(sum / n);
                        }
            }
            var outp = System.Windows.Media.Imaging.BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, px, w * 4);
            outp.Freeze();
            lock (blurred) blurred[path] = outp;
            return outp;
        }

        void UpdateAmbientArt(string path)
        {
            if (path == ambientArt) return;
            ambientArt = path;
            var show = ambOnA ? AmbB : AmbA;
            var hide = ambOnA ? AmbA : AmbB;
            var dur = TimeSpan.FromMilliseconds(snapshot ? 0 : 700);
            if (path != null)
            {
                try { var ib = new ImageBrush(Blurred(path)) { Stretch = Stretch.UniformToFill }; ib.Freeze(); show.Fill = ib; }
                catch { path = null; }
            }
            if (path != null) { show.BeginAnimation(OpacityProperty, new DoubleAnimation(0.9, dur)); ambOnA = show == AmbA; }
            hide.BeginAnimation(OpacityProperty, new DoubleAnimation(0, dur));
        }

        /// A tile of soft monochrome noise, made once: over the dark gradients it stops banding and reads as film grain.
        void MakeGrain()
        {
            const int N = 160;
            var rng = new Random(7);
            var px = new byte[N * N * 4];
            for (int i = 0; i < N * N; i++)
            {
                byte v = (byte)(rng.Next(2) == 0 ? 0 : 255);
                byte a = (byte)rng.Next(0, 200);
                // premultiplied
                px[i * 4] = px[i * 4 + 1] = px[i * 4 + 2] = (byte)(v * a / 255); px[i * 4 + 3] = a;
            }
            var bmp = System.Windows.Media.Imaging.BitmapSource.Create(N, N, 96, 96, PixelFormats.Pbgra32, null, px, N * 4);
            bmp.Freeze();
            var brush = new ImageBrush(bmp) { TileMode = TileMode.Tile, Viewport = new Rect(0, 0, N, N), ViewportUnits = BrushMappingMode.Absolute, Stretch = Stretch.None };
            brush.Freeze();
            Grain.Fill = brush;
        }

        static readonly System.Windows.Media.Effects.DropShadowEffect CardShadow = MakeShadow();
        static System.Windows.Media.Effects.DropShadowEffect MakeShadow()
        {
            var e = new System.Windows.Media.Effects.DropShadowEffect { Color = Colors.Black, BlurRadius = 30, ShadowDepth = 7, Direction = 270, Opacity = 0.32, RenderingBias = System.Windows.Media.Effects.RenderingBias.Performance };
            e.Freeze();
            return e;
        }

        /// Frosted glass: translucent over the ambient art, a little lighter at the top (the sheen), a soft shadow.
        T Glass<T>(T card) where T : Border
        {
            var baseC = ((SolidColorBrush)FindResource("Card")).Color;
            var top = Color.FromArgb((byte)Math.Min(255, baseC.A + 10), (byte)Math.Min(255, baseC.R + 12), (byte)Math.Min(255, baseC.G + 12), (byte)Math.Min(255, baseC.B + 16));
            var fill = new LinearGradientBrush(top, baseC, new Point(0, 0), new Point(0, 1));
            fill.GradientStops[1].Offset = 0.55;
            fill.Freeze();
            card.Background = fill;
            card.Effect = CardShadow;
            return card;
        }

        /// The glass highlight under the checked tab glides to it.
        void MoveGlider(bool animate = true)
        {
            var on = NavPills.Children.OfType<RadioButton>().FirstOrDefault(r => r.IsChecked == true);
            bool show = on != null && NavPills.Visibility == Visibility.Visible && on.ActualWidth > 0;
            TabGlider.Opacity = show ? 1 : 0;
            if (!show) return;
            var p = on.TranslatePoint(new Point(0, 0), (UIElement)TabGlider.Parent);
            var dur = TimeSpan.FromMilliseconds(animate && !snapshot && !ReducedMotion ? 260 : 0);
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            TabGliderMove.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(p.X, dur) { EasingFunction = ease });
            TabGlider.BeginAnimation(WidthProperty, new DoubleAnimation(on.ActualWidth, dur) { EasingFunction = ease });
            TabGlider.Height = on.ActualHeight;
            TabGlider.VerticalAlignment = VerticalAlignment.Top;
            TabGlider.Margin = new Thickness(0, p.Y, 0, 0);
        }

        // ================= ambient motion: only while someone is looking =================

        bool ambientOn, forceAmbient;
        Storyboard sweepSb;

        /// The always-running touches (glow drift, light sweep, LIVE dot, art zoom) make WPF redraw every frame, so
        /// they run at 30 fps, and only while Ember is the focused, visible window and no game is running. Stopped,
        /// nothing animates and Ember draws nothing at all.
        void UpdateAmbient()
        {
            UpdateMusic();
            bool want = forceAmbient || !snapshot && !ReducedMotion && IsLoaded && IsVisible && WindowState != WindowState.Minimized && IsActive && !Busy && !externalRunning;
            if (want == ambientOn) return;
            ambientOn = want;
            if (want)
            {
                AnimateGlow();
                StartSweep();
                LiveDot.BeginAnimation(OpacityProperty, Slow(new DoubleAnimation(1, 0.25, TimeSpan.FromSeconds(1.1)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever }));
                if (shownArt != null) KenBurns(artOnA ? HeroArtA : HeroArtB);
                PlayRingMotion(true);
            }
            else
            {
                (GlowA.RenderTransform as TranslateTransform)?.BeginAnimation(TranslateTransform.XProperty, null);
                (GlowB.RenderTransform as TranslateTransform)?.BeginAnimation(TranslateTransform.YProperty, null);
                GlowA.BeginAnimation(OpacityProperty, null);
                sweepSb?.Stop(this);
                PlayRingMotion(false);
                Sweep.Opacity = 0;
                LiveDot.BeginAnimation(OpacityProperty, null);
                foreach (var r in new[] { HeroArtA, HeroArtB })
                    if (r.RenderTransform is TransformGroup g && g.Children[0] is ScaleTransform sc)
                    { var v = sc.ScaleX; sc.BeginAnimation(ScaleTransform.ScaleXProperty, null); sc.BeginAnimation(ScaleTransform.ScaleYProperty, null); sc.ScaleX = sc.ScaleY = v; }
            }
        }

        static T Slow<T>(T t) where T : Timeline { Timeline.SetDesiredFrameRate(t, 30); return t; }

        void StartParallax()
        {
            if (parallaxRunning || snapshot || ReducedMotion) return;
            parallaxRunning = true;
            CompositionTarget.Rendering += ParallaxFrame;
        }

        void ParallaxFrame(object s, EventArgs e)
        {
            parallaxNow += (parallaxTarget - parallaxNow) * 0.09;
            foreach (var img in new[] { HeroArtA, HeroArtB })
                if (img.RenderTransform is TransformGroup g && g.Children[1] is TranslateTransform t) { t.X = parallaxNow.X; t.Y = parallaxNow.Y; }
            if ((parallaxTarget - parallaxNow).Length < 0.05) { CompositionTarget.Rendering -= ParallaxFrame; parallaxRunning = false; }
        }

        /// The header picture for the selected build's fork, fetched from its README the first time.
        /// --no-art (screenshots for GitHub): the header keeps its plain glow, so the game's artwork never ends up in them.
        static readonly bool NoArt = Environment.GetCommandLineArgs().Contains("--no-art");

        void UpdateHeroArt()
        {
            if (NoArt) { UpdateAmbientArt(null); return; }
            string path = null;
            if (page != "Discover" && page != "Settings" && cur != null && cur.Kind != "custom" && cur.ForkId != null)
            {
                path = ForkArt.File(cur.ForkId);
                if (path == null && !snapshot)
                {
                    var want = cur;
                    ForkArt.Ensure(cur.ForkId).ContinueWith(t =>
                    {
                        if (t.Result != null && cur == want) { lastPalette = null; RenderHero(); }
                    }, TaskScheduler.FromCurrentSynchronizationContext());
                }
            }
            if (path == null && page != "Discover" && page != "Settings" && cur != null && cur.Kind != "custom") path = ForkArt.GameArt(config.GameDir);
            UpdateAmbientArt(path);
            if (path == shownArt) return;
            var show = artOnA ? HeroArtB : HeroArtA;
            var hide = artOnA ? HeroArtA : HeroArtB;
            if (path != null)
            {
                try { var ib = new ImageBrush(ForkArt.Load(path)) { Stretch = Stretch.UniformToFill, AlignmentX = AlignmentX.Center, AlignmentY = AlignmentY.Center }; ib.Freeze(); show.Fill = ib; }
                catch { path = null; }
            }
            shownArt = path;
            var dur = TimeSpan.FromMilliseconds(snapshot || ReducedMotion ? 0 : 560);
            var ease = new CubicEase { EasingMode = EasingMode.EaseInOut };
            void Fade(UIElement el, double to) => el.BeginAnimation(OpacityProperty, new DoubleAnimation(to, dur) { EasingFunction = ease });
            bool has = path != null;
            if (has) { Fade(show, 0.78); artOnA = show == HeroArtA; KenBurns(show); }
            Fade(hide, 0);
            Fade(ArtScrim, has ? 1 : 0);
            Fade(ArtFloor, has ? 1 : 0);
            Fade(Glow, has ? 0.55 : 1);
        }

        void KenBurns(Rectangle img)
        {
            if (!ambientOn) return;
            if (snapshot || !(img.RenderTransform is TransformGroup g) || !(g.Children[0] is ScaleTransform sc)) return;
            var a = Slow(new DoubleAnimation(1.12, 1.19, TimeSpan.FromSeconds(30)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut } });
            sc.BeginAnimation(ScaleTransform.ScaleXProperty, a);
            sc.BeginAnimation(ScaleTransform.ScaleYProperty, a);
        }

        /// Header colours from the selected fork's picture, or null to keep its own palette.
        (string a, string b, string bg0, string bg1)? ArtPalette()
        {
            if (page == "Discover" || page == "Settings" || cur == null || cur.Kind == "custom" || cur.ForkId == null) return null;
            return ForkArt.Palette(ForkArt.File(cur.ForkId));
        }

        /// The Profile tab's row for the header picture.
        FrameworkElement ArtRow()
        {
            var repo = cur.ForkId;
            var bar = new StackPanel { Orientation = Orientation.Horizontal };
            bar.Children.Add(Btn("Choose picture…", () =>
            {
                var dlg = new Microsoft.Win32.OpenFileDialog { Title = "A wide picture for this fork's header", Filter = "Pictures (*.png;*.jpg;*.jpeg;*.webp)|*.png;*.jpg;*.jpeg;*.webp" };
                if (dlg.ShowDialog(this) != true) return;
                try { ForkArt.SetCustom(repo, dlg.FileName); shownArt = "\0"; lastPalette = null; RenderHero(); RenderPage(); ToastMsg("Header picture set"); }
                catch (Exception ex) { ToastMsg(ex.Message, false); }
            }));
            if (ForkArt.HasCustom(repo))
                bar.Children.Add(Btn("Use the fork's own", () => { ForkArt.ResetCustom(repo); shownArt = "\0"; lastPalette = null; RenderHero(); RenderPage(); }));
            var src = ForkArt.HasCustom(repo) ? "Your own picture; the header's colours follow it."
                : ForkArt.File(repo) != null ? "The first large picture in the fork's README on GitHub; the header's colours follow it."
                : ForkArt.GameArt(config.GameDir) != null ? "The game's own splash screen, from your game folder. Choose a picture to give this fork its own look."
                : "None: the header keeps its glow. Choose a picture to give this fork its own look.";
            return Row("Header picture", src, bar);
        }

        // ================= shimmer placeholders =================

        /// A grey bar with a light passing over it, where content is still loading.
        Border Shimmer(double height, double width = double.NaN, double radius = 8, Thickness? margin = null)
        {
            var brush = new LinearGradientBrush { StartPoint = new Point(0, 0.5), EndPoint = new Point(1, 0.5), MappingMode = BrushMappingMode.RelativeToBoundingBox };
            brush.GradientStops.Add(new GradientStop(Color.FromArgb(0x12, 0xFF, 0xFF, 0xFF), 0.0));
            brush.GradientStops.Add(new GradientStop(Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF), 0.5));
            brush.GradientStops.Add(new GradientStop(Color.FromArgb(0x12, 0xFF, 0xFF, 0xFF), 1.0));
            var move = new TranslateTransform(-1, 0);
            brush.RelativeTransform = move;
            if (!snapshot) move.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(-1, 1, TimeSpan.FromMilliseconds(1400)) { RepeatBehavior = RepeatBehavior.Forever, EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut } });
            return new Border { Height = height, Width = width, CornerRadius = new CornerRadius(radius), Background = brush, Margin = margin ?? new Thickness(0, 0, 0, 8), HorizontalAlignment = double.IsNaN(width) ? HorizontalAlignment.Stretch : HorizontalAlignment.Left };
        }

        /// A placeholder shaped like a card with a title and a few lines.
        Border ShimmerCard(int lines = 2)
        {
            var sp = new StackPanel();
            sp.Children.Add(Shimmer(18, 220, 6, new Thickness(0, 0, 0, 12)));
            for (int i = 0; i < lines; i++) sp.Children.Add(Shimmer(12, i == lines - 1 ? 340 : double.NaN, 5));
            var sc = Glass(new Border { CornerRadius = new CornerRadius(16), BorderThickness = new Thickness(1), Padding = new Thickness(22, 18, 22, 14), Margin = new Thickness(0, 0, 0, 14), Child = sp });
            HoverGlow(sc);
            return sc;
        }

        // ================= Stats =================

        static readonly Regex StatLine = new Regex(@"(\d+(?:\.\d+)?) fps, .*?(\d+) draws/frame", RegexOptions.Compiled);
        static readonly Regex PrepPart = new Regex(@"\(([\d.]+) ms preparing", RegexOptions.Compiled);
        static readonly Regex PacingLine = new Regex(@"times between presents over \d+ frames: .*?99th ([\d.]+), longest ([\d.]+)", RegexOptions.Compiled);

        /// The CPU side of a run, from the same log: median frame preparation, draws, 1% low and hitches, in the world.
        public static (double prep, double draws, double onePct, int hitches)? ReadCpu(string log)
        {
            try
            {
                if (log == null || !File.Exists(log)) return null;
                using var fs = new FileStream(log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var sr = new StreamReader(fs);
                var prep = new List<double>(); var draws = new List<double>(); var p99 = new List<double>();
                int hitches = 0; (double p99, double longest)? pacing = null;
                string line;
                while ((line = sr.ReadLine()) != null)
                {
                    var pm = PacingLine.Match(line);
                    if (pm.Success) { pacing = (double.Parse(pm.Groups[1].Value, CultureInfo.InvariantCulture), double.Parse(pm.Groups[2].Value, CultureInfo.InvariantCulture)); continue; }
                    var m = StatLine.Match(line);
                    if (!m.Success) continue;
                    var d = int.Parse(m.Groups[2].Value);
                    if (d < 1500) { pacing = null; continue; }   // menus and loading screens
                    draws.Add(d);
                    var pp = PrepPart.Match(line);
                    if (pp.Success) prep.Add(double.Parse(pp.Groups[1].Value, CultureInfo.InvariantCulture));
                    if (pacing != null) { p99.Add(pacing.Value.p99); if (pacing.Value.longest > 100) hitches++; }
                    pacing = null;
                }
                if (draws.Count < 6) return null;
                static double Median(List<double> l) { if (l.Count == 0) return 0; var s = l.OrderBy(x => x).ToList(); return s[s.Count / 2]; }
                var mp99 = Median(p99);
                return (Median(prep), Median(draws), mp99 > 0 ? 1000 / mp99 : 0, hitches);
            }
            catch { return null; }
        }
        static readonly string[] SeriesHex = { "#338CED", "#E76624", "#00A888" };   // dark categorical slots 1-3 (validated order)
        const string OtherHex = "#8E8EA3";

        /// Frame rate while in the world (5-second readings with a scene drawn; menus and loading left out): the
        /// average and the low (5th percentile), plus what the run was set to. Null with fewer than 6 readings.
        public static (double avg, double low, int n, string flags)? ReadRun(string log)
        {
            try
            {
                if (log == null || !File.Exists(log)) return null;
                using var fs = new FileStream(log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var sr = new StreamReader(fs);
                var fps = new List<double>();
                var flags = new List<string>();
                string line;
                while ((line = sr.ReadLine()) != null)
                {
                    var m = StatLine.Match(line);
                    if (m.Success) { if (int.Parse(m.Groups[2].Value) >= 1500) fps.Add(double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)); continue; }
                    if (line.StartsWith("scarlet: LARP_OPT_LIST_REUSE=1") && !flags.Contains("fast paths")) flags.Add("fast paths");
                    else if (line.StartsWith("scarlet: LARP_HDR=1") && !flags.Contains("HDR")) flags.Add("HDR");
                    else if (Regex.IsMatch(line, @"^console\s+Xbox Series S") && !flags.Contains("Series S")) flags.Add("Series S");
                    else if (line.Contains("options set:") && !flags.Any(f => f.StartsWith("FSR") || f == "no upscaler"))
                    {
                        var up = Regex.Match(line, @"\bupscaler=([a-z]+)"); var mode = Regex.Match(line, @"\bupscaler_mode=([a-z ]+?)(,|$)");
                        if (up.Success && up.Groups[1].Value == "off") flags.Add("no upscaler");
                        else if (mode.Success) flags.Add("FSR " + mode.Groups[1].Value.Trim());
                    }
                }
                if (fps.Count < 6) return null;
                var sorted = fps.OrderBy(x => x).ToList();
                return (fps.Average(), sorted[(int)Math.Floor(0.05 * (sorted.Count - 1))], fps.Count, string.Join(", ", flags));
            }
            catch { return null; }
        }

        List<SessionRec> StatsSessions(Profile p) => config.Sessions
            .Where(s => p.ForkId != null ? string.Equals(s.ForkId, p.ForkId, StringComparison.OrdinalIgnoreCase) : s.ProfileId == p.Id)
            .OrderBy(s => s.Start).ToList();

        /// The newest session of this fork from before frame rates were recorded: its log is still the build's latest.
        void BackfillStats(Profile p, List<SessionRec> list)
        {
            var last = list.LastOrDefault();
            if (last == null || last.AvgFps > 0) return;
            var prof = config.Profiles.FirstOrDefault(x => x.Id == last.ProfileId);
            var log = LogPathOf(prof);
            if (log == null || !File.Exists(log)) return;
            var end = last.Start.AddSeconds(last.Seconds);
            if (Math.Abs((File.GetLastWriteTime(log) - end).TotalMinutes) > 5) return;
            var r = ReadRun(log);
            if (r == null) return;
            last.AvgFps = Math.Round(r.Value.avg, 1); last.LowFps = Math.Round(r.Value.low, 1); last.Flags = r.Value.flags;
            SaveConfig();
        }

        void RenderStats()
        {
            var all = StatsSessions(cur);
            BackfillStats(cur, all);
            var label = cur.ForkId != null ? ForkName(cur.ForkId) : cur.Name;
            if (all.Count == 0) { Page.Children.Add(EmptyArt("No play sessions yet", $"Play {label} from Ember: each session's length and frame rate is recorded here.", "Play now", () => { if (!Busy) StartPlay(false); })); return; }

            // ---- headline tiles ----
            var tiles = new UniformGrid { Columns = 4, Margin = new Thickness(0, 0, 0, 14) };
            var withFps = all.Where(s => s.AvgFps > 0).ToList();
            var recent = withFps.Skip(Math.Max(0, withFps.Count - 5)).ToList();
            tiles.Children.Add(Tile("Time played", Dur(all.Sum(s => s.Seconds)), $"on {label}"));
            tiles.Children.Add(Tile("Sessions", all.Count.ToString(), $"last {Ago(all[^1].Start.AddSeconds(all[^1].Seconds))}"));
            tiles.Children.Add(Tile("Longest session", Dur(all.Max(s => s.Seconds)), all.OrderByDescending(s => s.Seconds).First().Start.ToString("MMM d")));
            tiles.Children.Add(recent.Count > 0
                ? Tile("Frame rate", $"{recent.Average(s => s.AvgFps):0}", $"fps in the world · low {recent.Average(s => s.LowFps):0} (last {recent.Count})")
                : Tile("Frame rate", "—", "recorded from the next session"));
            Page.Children.Add(tiles);

            // ---- play time per day ----
            var today = DateTime.Today;
            var days = Enumerable.Range(0, 14).Select(i => today.AddDays(i - 13)).ToList();
            var hours = days.Select(d => all.Where(s => s.Start.Date == d).Sum(s => s.Seconds) / 3600.0).ToList();
            Page.Children.Add(Card("Play time, last 14 days", $"Hours played each day, every version of {label}.", BarChart(days, hours)));

            // ---- frame rate per session ----
            var builds = all.Select(s => s.Build ?? "?").Distinct().ToList();   // first appearance order: a build keeps its colour
            string ColorOf(string b) { int i = builds.IndexOf(b ?? "?"); return i >= 0 && i < SeriesHex.Length ? SeriesHex[i] : OtherHex; }
            var shown = withFps.Skip(Math.Max(0, withFps.Count - 24)).ToList();
            if (shown.Count == 0)
                Page.Children.Add(Card("Frame rate in the world, by session", "Recorded from your next session on: the average of larp's 5-second readings while you're in the world, and the low (5th percentile).", null));
            else
            {
                var body = new StackPanel();
                body.Children.Add(FpsChart(shown, ColorOf));
                var legend = new WrapPanel { Margin = new Thickness(34, 10, 0, 0) };
                var inChart = shown.Select(s => s.Build ?? "?").Distinct().ToList();
                foreach (var b in builds.Where(inChart.Contains).Take(SeriesHex.Length))
                    legend.Children.Add(LegendItem(ColorOf(b), b));
                if (inChart.Any(b => builds.IndexOf(b) >= SeriesHex.Length)) legend.Children.Add(LegendItem(OtherHex, "other builds"));
                if (inChart.Count > 1 || true) body.Children.Add(legend);
                Page.Children.Add(Card("Frame rate in the world, by session", "Dot: average of the 5-second readings while in the world (menus and loading left out). Line: down to the low (5th percentile). Sessions before Ember 1.6 aren't included.", body));
            }

            CompareBuildsCard(all);

            // ---- the same data as a table ----
            var table = new StackPanel();
            table.Children.Add(SessionRow("When", "Build", "Length", "FPS", "Low", "Set to", header: true));
            foreach (var s in all.AsEnumerable().Reverse().Take(15))
                table.Children.Add(SessionRow(s.Start.ToString("MMM d, HH:mm"), s.Build ?? "?", Dur(s.Seconds),
                    s.AvgFps > 0 ? $"{s.AvgFps:0}" : "—", s.LowFps > 0 ? $"{s.LowFps:0}" : "—",
                    string.IsNullOrEmpty(s.Flags) ? (s.ExitCode != 0 ? $"exit {s.ExitCode}" : "") : s.Flags + (s.ExitCode != 0 ? $" · exit {s.ExitCode}" : "")));
            Page.Children.Add(Card("Recent sessions", null, table));
        }

        /// Builds of this fork side by side, from their recorded sessions (the newest 10 of each): frame rate, lows,
        /// CPU time per frame and per 1,000 draws (fair across lighter and heavier scenes), hitches. The best value
        /// in each column is coloured.
        void CompareBuildsCard(List<SessionRec> all)
        {
            var groups = all.Where(s => s.AvgFps > 0).GroupBy(s => s.Build ?? "?")
                .Select(g => g.OrderBy(s => s.Start).Skip(Math.Max(0, g.Count() - 10)).ToList())
                .Where(l => l.Count > 0).ToList();
            if (groups.Count < 2)
            {
                Page.Children.Add(Card("Compare builds", groups.Count == 1
                    ? $"Play another build of this fork (a custom build, or another version) and its numbers appear here beside {groups[0][0].Build}. For a fair test, play the same route in both."
                    : "Play two builds of this fork and their frame rate, lows and CPU time appear here side by side.", null));
                return;
            }
            static double Avg(IEnumerable<double> v) { var l = v.Where(x => x > 0).ToList(); return l.Count == 0 ? 0 : l.Average(); }
            var rows = groups.Select(l => new
            {
                Build = l[0].Build ?? "?", N = l.Count,
                Fps = Avg(l.Select(s => s.AvgFps)), Low = Avg(l.Select(s => s.LowFps)), One = Avg(l.Select(s => s.OnePctFps)),
                Prep = Avg(l.Select(s => s.PrepMs)), PerK = Avg(l.Where(s => s.PrepMs > 0 && s.Draws > 0).Select(s => s.PrepMs / s.Draws * 1000)),
                // Only sessions that recorded the CPU side count (older ones have no hitch count, not zero hitches).
                HitchesPerHour = l.Where(s => s.PrepMs > 0).Sum(s => s.Seconds) > 0 ? l.Where(s => s.PrepMs > 0).Sum(s => s.Hitches) / (l.Where(s => s.PrepMs > 0).Sum(s => s.Seconds) / 3600.0) : 0,
                HasCpu = l.Any(s => s.PrepMs > 0),
            }).OrderByDescending(r => r.Fps).ToList();
            double Best(Func<dynamic, double> f, bool high) { var v = rows.Select(r => f(r)).Where(x => x > 0).ToList(); return v.Count == 0 ? -1 : high ? v.Max() : v.Min(); }
            double bFps = Best(r => r.Fps, true), bLow = Best(r => r.Low, true), bOne = Best(r => r.One, true), bPrep = Best(r => r.Prep, false), bPerK = Best(r => r.PerK, false);
            double bHitch = rows.Any(r => r.HasCpu) ? rows.Where(r => r.HasCpu).Min(r => r.HitchesPerHour) : -1;

            var grid = new Grid();
            var widths = new[] { 2.2, 0.8, 1, 1, 1, 1.1, 1.3, 1.1 };
            foreach (var w in widths) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(w, GridUnitType.Star) });
            int row = 0;
            void Cell(int c, string text, bool header = false, bool best = false, bool left = false)
            {
                var t = new TextBlock
                {
                    Text = text, FontSize = header ? 11 : 13, TextTrimming = TextTrimming.CharacterEllipsis,
                    FontWeight = header ? FontWeights.SemiBold : best ? FontWeights.Bold : FontWeights.Normal,
                    Foreground = header ? (Brush)FindResource("Faint") : best ? (Brush)FindResource("Accent") : (Brush)FindResource("Text"),
                    TextAlignment = left ? TextAlignment.Left : TextAlignment.Right, Margin = new Thickness(0, 5, left ? 0 : 12, 5),
                };
                Grid.SetRow(t, row); Grid.SetColumn(t, c); grid.Children.Add(t);
            }
            grid.RowDefinitions.Add(new RowDefinition());
            string[] heads = { "BUILD", "SESSIONS", "FPS", "LOW", "1% LOW", "CPU MS", "CPU / 1K DRAWS", "HITCHES / H" };
            for (int c = 0; c < heads.Length; c++) Cell(c, heads[c], header: true, left: c == 0);
            static bool Same(double a, double b) => a > 0 && Math.Abs(a - b) < 1e-9;
            foreach (var r in rows)
            {
                row++; grid.RowDefinitions.Add(new RowDefinition());
                Cell(0, r.Build, left: true);
                Cell(1, r.N.ToString());
                Cell(2, $"{r.Fps:0.0}", best: Same(r.Fps, bFps));
                Cell(3, r.Low > 0 ? $"{r.Low:0.0}" : "—", best: Same(r.Low, bLow));
                Cell(4, r.One > 0 ? $"{r.One:0.0}" : "—", best: Same(r.One, bOne));
                Cell(5, r.Prep > 0 ? $"{r.Prep:0.0}" : "—", best: Same(r.Prep, bPrep));
                Cell(6, r.PerK > 0 ? $"{r.PerK:0.00}" : "—", best: Same(r.PerK, bPerK));
                Cell(7, r.HasCpu ? $"{r.HitchesPerHour:0}" : "—", best: r.HasCpu && Math.Abs(r.HitchesPerHour - bHitch) < 1e-9);
            }
            Page.Children.Add(Card("Compare builds", "The newest 10 sessions of each build, in the world only. CPU / 1K DRAWS is the fairest CPU number when scenes differ; for fps, play the same route in each. Hitches: frames over 100 ms. Best in each column is coloured.", grid));
        }

        Border Tile(string title, string value, string sub)
        {
            var sp = new StackPanel();
            sp.Children.Add(new TextBlock { Text = title.ToUpperInvariant(), FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = (Brush)FindResource("Muted") });
            sp.Children.Add(CountUp(value, new TextBlock { FontSize = 42, FontFamily = (FontFamily)FindResource("TitleFont"), Margin = new Thickness(0, 4, 0, 0) }));
            sp.Children.Add(new TextBlock { Text = sub, FontSize = 12, Foreground = (Brush)FindResource("Faint"), TextTrimming = TextTrimming.CharacterEllipsis });
            var b = Glass(new Border { CornerRadius = new CornerRadius(16), BorderThickness = new Thickness(1), Padding = new Thickness(20, 16, 20, 16), Margin = new Thickness(0, 0, 10, 0), Child = sp });
            HoverGlow(b);
            return b;
        }

        FrameworkElement LegendItem(string hex, string text)
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 18, 4) };
            sp.Children.Add(new Ellipse { Width = 9, Height = 9, Fill = Brush(hex), VerticalAlignment = VerticalAlignment.Center });
            sp.Children.Add(new TextBlock { Text = text, FontSize = 12, Foreground = (Brush)FindResource("Muted"), Margin = new Thickness(7, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
            return sp;
        }

        FrameworkElement SessionRow(string a, string b, string c, string d, string e, string f, bool header = false)
        {
            var g = new Grid { Margin = new Thickness(0, header ? 0 : 2, 0, header ? 6 : 2) };
            foreach (var w in new[] { 120.0, 170, 80, 50, 50 }) g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(w) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var vals = new[] { a, b, c, d, e, f };
            for (int i = 0; i < vals.Length; i++)
            {
                var t = new TextBlock { Text = vals[i], FontSize = header ? 11 : 12.5, TextTrimming = TextTrimming.CharacterEllipsis, Foreground = (Brush)FindResource(header ? "Faint" : i == 0 || i == 5 ? "Muted" : "Text"), FontWeight = header ? FontWeights.SemiBold : FontWeights.Normal };
                if (i == 3 || i == 4) t.TextAlignment = TextAlignment.Right;
                if (i == 3 || i == 4) t.Margin = new Thickness(0, 0, 14, 0);
                Grid.SetColumn(t, i); g.Children.Add(t);
            }
            return g;
        }

        /// A frozen brush; the hex's own alpha (#AARRGGBB) is kept unless one is given.
        static SolidColorBrush Brush(string hex, byte? alpha = null) { var c = (Color)ColorConverter.ConvertFromString(hex); if (alpha.HasValue) c.A = alpha.Value; var b = new SolidColorBrush(c); b.Freeze(); return b; }

        /// A chart redrawn to its width.
        FrameworkElement ChartBox(double height, Action<Canvas, double, double> draw)
        {
            var canvas = new Canvas { Height = height, ClipToBounds = false, Background = Brushes.Transparent };
            canvas.SizeChanged += (s, e) => { if (e.NewSize.Width > 0) { canvas.Children.Clear(); draw(canvas, e.NewSize.Width, height); } };
            return canvas;
        }

        static double NiceMax(double v, double[] steps) => steps.FirstOrDefault(s => s >= v) is double s && s > 0 ? s : Math.Ceiling(v);

        void Gridlines(Canvas c, double left, double top, double w, double h, double max, int lines, Func<double, string> fmt)
        {
            for (int i = 0; i <= lines; i++)
            {
                double v = max * i / lines, y = top + h - h * i / lines;
                c.Children.Add(new Line { X1 = left, X2 = left + w, Y1 = y, Y2 = y, Stroke = Brush(i == 0 ? "#2A2A36" : "#1C1C26"), StrokeThickness = 1 });
                var t = new TextBlock { Text = fmt(v), FontSize = 10.5, Foreground = (Brush)FindResource("Faint"), Width = left - 8, TextAlignment = TextAlignment.Right };
                Canvas.SetLeft(t, 0); Canvas.SetTop(t, y - 8); c.Children.Add(t);
            }
        }

        FrameworkElement BarChart(List<DateTime> days, List<double> hours)
        {
            return ChartBox(180, (c, W, H) =>
            {
                double left = 40, top = 6, bottom = 24, w = W - left - 4, h = H - top - bottom;
                double max = NiceMax(Math.Max(hours.Max(), 0.5), new[] { 0.5, 1, 2, 3, 4, 6, 8, 12, 16, 24 });
                Gridlines(c, left, top, w, h, max, 2, v => v == 0 ? "0" : v < 1 ? $"{v * 60:0}m" : $"{v:0.#}h");
                double slot = w / days.Count, bw = Math.Max(4, Math.Min(26, slot * 0.58));
                for (int i = 0; i < days.Count; i++)
                {
                    double x = left + slot * i + (slot - bw) / 2, bh = hours[i] <= 0 ? 0 : Math.Max(3, h * hours[i] / max);
                    var tip = $"{days[i]:ddd, MMM d}: {(hours[i] <= 0 ? "not played" : Dur(hours[i] * 3600))}";
                    if (bh > 0)
                    {
                        var bar = new Border { Width = bw, Height = bh, Background = Brush(SeriesHex[0]), CornerRadius = new CornerRadius(4, 4, 0, 0) };
                        Canvas.SetLeft(bar, x); Canvas.SetTop(bar, top + h - bh); c.Children.Add(bar);
                    }
                    var hit = new Border { Width = slot, Height = h + bottom, Background = Brushes.Transparent, ToolTip = tip };
                    Canvas.SetLeft(hit, left + slot * i); Canvas.SetTop(hit, top); c.Children.Add(hit);
                    if (i % 2 == 1 || days.Count <= 7 || i == days.Count - 1)
                    {
                        var lbl = new TextBlock { Text = i == days.Count - 1 ? "Today" : days[i].ToString("MMM d"), FontSize = 10.5, Foreground = (Brush)FindResource("Faint"), Width = slot * 2, TextAlignment = TextAlignment.Center, IsHitTestVisible = false };
                        Canvas.SetLeft(lbl, left + slot * i + slot / 2 - slot); Canvas.SetTop(lbl, top + h + 6); c.Children.Add(lbl);
                    }
                }
            });
        }

        FrameworkElement FpsChart(List<SessionRec> shown, Func<string, string> colorOf)
        {
            return ChartBox(200, (c, W, H) =>
            {
                double left = 40, top = 8, bottom = 22, w = W - left - 8, h = H - top - bottom;
                double max = NiceMax(Math.Max(60, shown.Max(s => s.AvgFps)), new double[] { 60, 90, 120, 144, 165, 240 });
                Gridlines(c, left, top, w, h, max, max == 60 ? 2 : 3, v => $"{v:0}");
                double slot = w / Math.Max(shown.Count, 6);
                for (int i = 0; i < shown.Count; i++)
                {
                    var s = shown[i];
                    double cx = left + slot * i + slot / 2, ya = top + h - h * Math.Min(s.AvgFps, max) / max, yl = top + h - h * Math.Min(Math.Max(s.LowFps, 0), max) / max;
                    var col = colorOf(s.Build);
                    c.Children.Add(new Line { X1 = cx, X2 = cx, Y1 = ya, Y2 = yl, Stroke = Brush(col, 0x90), StrokeThickness = 2, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round });
                    var dot = new Ellipse { Width = 11, Height = 11, Fill = Brush(col), Stroke = (Brush)FindResource("Card"), StrokeThickness = 2 };
                    Canvas.SetLeft(dot, cx - 5.5); Canvas.SetTop(dot, ya - 5.5); c.Children.Add(dot);
                    var tip = $"{s.Start:ddd MMM d, HH:mm} · {s.Build}\n{s.AvgFps:0} fps average · low {s.LowFps:0}\n{Dur(s.Seconds)} session" + (string.IsNullOrEmpty(s.Flags) ? "" : $"\n{s.Flags}");
                    var hit = new Border { Width = slot, Height = h + bottom, Background = Brushes.Transparent, ToolTip = tip };
                    Canvas.SetLeft(hit, left + slot * i); Canvas.SetTop(hit, top); c.Children.Add(hit);
                    if (i == 0 || i == shown.Count - 1 || shown[i].Start.Date != shown[i - 1].Start.Date)
                    {
                        var lbl = new TextBlock { Text = s.Start.ToString("MMM d"), FontSize = 10.5, Foreground = (Brush)FindResource("Faint"), IsHitTestVisible = false };
                        Canvas.SetLeft(lbl, cx - 14); Canvas.SetTop(lbl, top + h + 5); c.Children.Add(lbl);
                    }
                }
            });
        }

        // ================= command palette =================

        Grid paletteLayer;
        TextBox paletteBox;
        StackPanel paletteList;
        List<(string title, string sub, Action run)> paletteItems = new List<(string, string, Action)>();
        List<(string title, string sub, Action run)> paletteShown = new List<(string, string, Action)>();
        int paletteSel;

        void Palette_PreviewKeyDown(object s, KeyEventArgs e)
        {
            if (viewer?.Visibility == Visibility.Visible)
            {
                if (e.Key == Key.Escape) { CloseViewer(); e.Handled = true; }
                else if (e.Key == Key.Left) { viewerStep?.Invoke(-1); e.Handled = true; }
                else if (e.Key == Key.Right) { viewerStep?.Invoke(1); e.Handled = true; }
                return;
            }
            if (e.Key == Key.K && (Keyboard.Modifiers & ModifierKeys.Control) != 0) { e.Handled = true; if (paletteLayer?.Visibility == Visibility.Visible) ClosePalette(); else OpenPalette(); return; }
            if (paletteLayer?.Visibility != Visibility.Visible) return;
            if (e.Key == Key.Escape) { ClosePalette(); e.Handled = true; }
            else if (e.Key == Key.Down) { paletteSel = Math.Min(paletteSel + 1, paletteShown.Count - 1); DrawPaletteList(); e.Handled = true; }
            else if (e.Key == Key.Up) { paletteSel = Math.Max(paletteSel - 1, 0); DrawPaletteList(); e.Handled = true; }
            else if (e.Key == Key.Enter) { e.Handled = true; RunPalette(paletteSel); }
        }

        void OpenPalette(string query = "")
        {
            if (paletteLayer == null) BuildPalette();
            paletteItems = PaletteCommands();
            paletteLayer.Visibility = Visibility.Visible;
            paletteBox.Text = query;
            paletteBox.CaretIndex = query.Length;
            FilterPalette();
            var card = (FrameworkElement)paletteLayer.Children[0];
            if (!snapshot)
            {
                paletteLayer.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(140)));
                var tt = new TranslateTransform(0, -10); card.RenderTransform = tt;
                tt.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(-10, 0, TimeSpan.FromMilliseconds(220)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
            }
            Dispatcher.BeginInvoke(new Action(() => paletteBox.Focus()), System.Windows.Threading.DispatcherPriority.Input);
        }

        void ClosePalette() { if (paletteLayer != null) paletteLayer.Visibility = Visibility.Collapsed; }

        void BuildPalette()
        {
            paletteLayer = new Grid { Background = Brush("#99050508"), Visibility = Visibility.Collapsed };
            Grid.SetColumnSpan(paletteLayer, 2);
            paletteLayer.MouseLeftButtonDown += (s, e) => { if (e.OriginalSource == paletteLayer) ClosePalette(); };
            var stack = new StackPanel();
            var search = new Grid();
            paletteBox = new TextBox { FontSize = 17, Height = 52, Padding = new Thickness(22, 0, 7, 0), VerticalContentAlignment = VerticalAlignment.Center, BorderThickness = new Thickness(0), Background = Brushes.Transparent, Foreground = (Brush)FindResource("Text"), CaretBrush = (Brush)FindResource("Accent") };
            paletteBox.Template = (ControlTemplate)System.Windows.Markup.XamlReader.Parse(
                "<ControlTemplate TargetType=\"TextBox\" xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\">" +
                "<Border Background=\"Transparent\"><ScrollViewer x:Name=\"PART_ContentHost\" Margin=\"{TemplateBinding Padding}\" VerticalAlignment=\"Center\" Focusable=\"False\"/></Border></ControlTemplate>");
            paletteBox.TextChanged += (s, e) => FilterPalette();
            var hint = new TextBlock { Text = "Play a build, open a tab, find a setting…", FontSize = 17, Foreground = (Brush)FindResource("Faint"), Margin = new Thickness(46, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
            paletteBox.TextChanged += (s, e) => hint.Visibility = paletteBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            var icon = new TextBlock { Text = "⌕", FontSize = 22, Foreground = (Brush)FindResource("Muted"), Margin = new Thickness(16, 0, 0, 2), VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
            var keys = new Border { CornerRadius = new CornerRadius(6), Background = Brush("#1FFFFFFF"), Padding = new Thickness(7, 2, 7, 3), Margin = new Thickness(0, 0, 14, 0), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false, Child = new TextBlock { Text = "Esc", FontSize = 11, Foreground = (Brush)FindResource("Muted") } };
            search.Children.Add(paletteBox); search.Children.Add(hint); search.Children.Add(icon); search.Children.Add(keys);
            stack.Children.Add(search);
            stack.Children.Add(new Border { Height = 1, Background = (Brush)FindResource("Stroke") });
            paletteList = new StackPanel { Margin = new Thickness(8) };
            stack.Children.Add(new ScrollViewer { Content = paletteList, MaxHeight = 430, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
            var foot = new TextBlock { Text = "↑ ↓ to move   ·   Enter to run   ·   Ctrl+K to open anywhere", FontSize = 11, Foreground = (Brush)FindResource("Faint"), Margin = new Thickness(18, 2, 0, 12) };
            stack.Children.Add(foot);
            var card = new Border
            {
                Width = 640, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 96, 0, 0), CornerRadius = new CornerRadius(18),
                Background = new LinearGradientBrush(Color.FromArgb(0xE6, 0x22, 0x22, 0x2D), Color.FromArgb(0xE0, 0x12, 0x12, 0x19), 90),
                BorderBrush = new LinearGradientBrush(Color.FromArgb(0x50, 255, 255, 255), Color.FromArgb(0x14, 255, 255, 255), 90), BorderThickness = new Thickness(1), Child = stack,
                Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 60, ShadowDepth = 18, Opacity = 0.6, Color = Colors.Black },
            };
            paletteLayer.Children.Add(card);
            RootGrid.Children.Add(paletteLayer);
        }

        List<(string title, string sub, Action run)> PaletteCommands()
        {
            var list = new List<(string, string, Action)>();
            string Name(Profile p) => p.ForkId != null ? $"{ForkName(p.ForkId)} {p.Tag}" : p.Name;
            if (Busy) list.Add(($"Stop {Label(running)}", "Game", () => Play_Click(null, null)));
            if (cur != null && !Busy) list.Add(($"Play {Name(cur)}", "Game", () => Play_Click(null, null)));
            if (cur != null && cur.Kind == "larp" && !Busy) list.Add(($"Play {Name(cur)} without mods", "Game", () => StartPlay(clean: true)));
            foreach (var p in config.Profiles.Where(p => p != cur))
            {
                var pp = p;
                if (!Busy) list.Add(($"Play {Name(pp)}", "Game", () => { LeaveDiscover(); Select(pp); Play_Click(null, null); }));
                list.Add(($"Open {Name(pp)}", "Library", () => { LeaveDiscover(); Select(pp); }));
            }
            list.Add(($"Discover {Gpu.Label} builds", "Go to", () => ShowDiscover()));
            list.Add(("Settings", "Go to", () => Settings_Click(null, null)));
            if (cur != null)
            {
                foreach (var rb in new[] { NavBuilds, NavGraphics, NavRunner, NavSaves, NavMods, NavProfile, NavStats, NavLog })
                {
                    var r = rb;
                    list.Add(($"{PageName(r)}", $"Tab · {Name(cur)}", () => { LeaveDiscover(); r.IsChecked = true; }));
                }
                list.Add(("Back up saves now", "Saves", () => { LeaveDiscover(); NavSaves.IsChecked = true; BackupSaves(null, true, quiet: false); }));
                list.Add(("Open the logs folder", "Files", () => OpenLogs_Click(null, null)));
                // Settings of the selected build, found by name: opens their tab with the search filled in.
                try
                {
                    var engine = ExeEngine.Of(cur);
                    var ini = cur.Kind == "larp" ? Paths?.SettingsIni : engine != null ? ExeEngine.Paths(cur).SettingsIni : null;
                    if (ini != null)
                        foreach (var en in IniDoc.Load(ini).Entries)
                        {
                            var title = en.Title;
                            list.Add(($"{title}: {en.Value}", "Graphics setting", () => { LeaveDiscover(); NavGraphics.IsChecked = true; SearchBox.Text = title; }));
                        }
                    if (cur.Kind == "larp" && Paths != null)
                        foreach (var k in Paths.OptionDefaults().Keys)
                        {
                            var title = IniDoc.Pretty(k);
                            list.Add(($"{title}", "Runner option", () => { LeaveDiscover(); NavRunner.IsChecked = true; SearchBox.Text = title; }));
                        }
                    if (engine != null)
                        foreach (var o in ExeEngine.Options(cur))
                        {
                            var title = o.Title;
                            list.Add(($"{title}: {ExeEngine.Opt(cur, o.Key)}", "Launch option", () => { LeaveDiscover(); NavRunner.IsChecked = true; SearchBox.Text = title; }));
                        }
                }
                catch { }
            }
            list.Add(("Check for Ember updates", "Ember", () => _ = CheckSelf(false)));
            return list;
        }

        /// Letters in order, with points for word starts and runs; 0 for no match.
        static int Score(string text, string q)
        {
            if (q.Length == 0) return 1;
            text = text.ToLowerInvariant(); q = q.ToLowerInvariant();
            if (text.Contains(q)) return 1000 - text.IndexOf(q) + (text.StartsWith(q) ? 200 : 0);
            int score = 0, ti = 0, run = 0;
            foreach (var ch in q)
            {
                if (ch == ' ') continue;
                int found = text.IndexOf(ch, ti);
                if (found < 0) return 0;
                run = found == ti ? run + 1 : 0;
                score += 10 + run * 5 + (found == 0 || " -·:".Contains(text[found - 1]) ? 15 : 0);
                ti = found + 1;
            }
            return score;
        }

        void FilterPalette()
        {
            var q = paletteBox.Text.Trim();
            paletteShown = paletteItems.Select((it, i) => (it, s: Math.Max(Score(it.title, q), Score(it.sub, q) / 2), i))
                .Where(x => x.s > 0).OrderByDescending(x => x.s).ThenBy(x => x.i).Select(x => x.it).Take(40).ToList();
            paletteSel = 0;
            DrawPaletteList();
        }

        void DrawPaletteList()
        {
            paletteList.Children.Clear();
            if (paletteShown.Count == 0) { paletteList.Children.Add(new TextBlock { Text = "Nothing matches.", Foreground = (Brush)FindResource("Muted"), Margin = new Thickness(12, 10, 0, 10) }); return; }
            for (int i = 0; i < paletteShown.Count; i++)
            {
                var (title, sub, _) = paletteShown[i];
                bool sel = i == paletteSel;
                var g = new Grid();
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                g.Children.Add(new TextBlock { Text = title, FontSize = 14, Foreground = (Brush)FindResource("Text"), TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });
                var st = new TextBlock { Text = sub, FontSize = 11.5, Foreground = (Brush)FindResource(sel ? "Muted" : "Faint"), Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
                Grid.SetColumn(st, 1); g.Children.Add(st);
                var row = new Border { CornerRadius = new CornerRadius(10), Padding = new Thickness(12, 9, 12, 9), Child = g, Cursor = Cursors.Hand, Background = sel ? Brush("#24FF5A36") : Brushes.Transparent, BorderBrush = sel ? Brush("#55FF5A36") : Brushes.Transparent, BorderThickness = new Thickness(1) };
                int idx = i;
                row.MouseLeftButtonUp += (s, e) => RunPalette(idx);
                row.MouseEnter += (s, e) => { if (paletteSel != idx) { paletteSel = idx; DrawPaletteList(); } };
                paletteList.Children.Add(row);
                if (sel) row.Loaded += (s, e) => row.BringIntoView();
            }
        }

        void RunPalette(int i)
        {
            if (i < 0 || i >= paletteShown.Count) return;
            var run = paletteShown[i].run;
            ClosePalette();
            try { run(); } catch (Exception ex) { ToastMsg(ex.Message, false); }
        }
    }
}
