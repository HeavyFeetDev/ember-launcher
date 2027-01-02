using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using IOPath = System.IO.Path;

namespace Ember
{
    /// The premium touches: splash ignition, Play ignition, per-fork header colours and light sweep, play sessions
    /// with "Continue playing", staggered entrances, and the live performance pill.
    public partial class MainWindow
    {
        // ---------------- splash ----------------

        void RunSplash()
        {
            Splash.Visibility = Visibility.Visible;
            Splash.Opacity = 1;
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            TimeSpan T(double ms) => TimeSpan.FromMilliseconds(ms);
            SplashGlow.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, T(700)) { BeginTime = T(150), EasingFunction = ease });
            SplashCoreScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0, 1, T(520)) { BeginTime = T(100), EasingFunction = new BackEase { Amplitude = 0.5, EasingMode = EasingMode.EaseOut } });
            SplashCoreScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0, 1, T(520)) { BeginTime = T(100), EasingFunction = new BackEase { Amplitude = 0.5, EasingMode = EasingMode.EaseOut } });
            // Each outline is traced once around the flame (dash = outline length in stroke widths) and ends solid.
            SplashMid.BeginAnimation(Shape.StrokeDashOffsetProperty, new DoubleAnimation(280, 0, T(620)) { BeginTime = T(300), EasingFunction = ease });
            SplashOuter.BeginAnimation(Shape.StrokeDashOffsetProperty, new DoubleAnimation(125, 0, T(700)) { BeginTime = T(480), EasingFunction = ease });
            SplashWord.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, T(420)) { BeginTime = T(900) });
            SplashTag.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, T(420)) { BeginTime = T(1050) });
            var fade = new DoubleAnimation(1, 0, T(450)) { BeginTime = T(1750), EasingFunction = ease };
            fade.Completed += (s, e) => Splash.Visibility = Visibility.Collapsed;
            Splash.BeginAnimation(OpacityProperty, fade);
        }

        // ---------------- Play ignition ----------------

        void IgnitePlay()
        {
            PlaySound("whoosh");
            try
            {
                var center = PlayBtn.TranslatePoint(new Point(PlayBtn.ActualWidth / 2, PlayBtn.ActualHeight / 2), FireLayer);
                fire.Burst(center, 70);
            }
            catch { }
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            var dim = new DoubleAnimationUsingKeyFrames();
            dim.KeyFrames.Add(new EasingDoubleKeyFrame(0.32, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(250)), ease));
            dim.KeyFrames.Add(new EasingDoubleKeyFrame(0.32, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(1300))));
            dim.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(2100)), ease));
            HeroDim.BeginAnimation(OpacityProperty, dim);
            PlayText.Text = "IGNITING";
            var pulse = new DoubleAnimation(1.0, 1.08, TimeSpan.FromMilliseconds(180)) { AutoReverse = true, RepeatBehavior = new RepeatBehavior(2) };
            PlayScale.BeginAnimation(ScaleTransform.ScaleXProperty, pulse);
            PlayScale.BeginAnimation(ScaleTransform.ScaleYProperty, pulse);
            var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1100) };
            t.Tick += (s, e) => { t.Stop(); UpdatePlayState(); };
            t.Start();
        }

        // ---------------- per-fork header colours + light sweep ----------------

        static readonly (string a, string b, string bg0, string bg1)[] Palettes =
        {
            ("#FF2E63", "#FF8A2B", "#1A0E1C", "#120C16"),   // ember
            ("#6A5BFF", "#FF3D8B", "#120E22", "#0E0C18"),   // neon dusk
            ("#2EC5FF", "#5B6BFF", "#0C1420", "#0B0E16"),   // ice
            ("#3DDC97", "#2EC5FF", "#0C1A16", "#0A1012"),   // aurora
            ("#B84DFF", "#FF2E63", "#170E22", "#100C16"),   // amethyst
            ("#FFB347", "#FF5A36", "#1C140C", "#140E0A"),   // amber
        };

        (string a, string b, string bg0, string bg1) PaletteFor()
        {
            if (ArtPalette() is var art && art != null) return art.Value;
            if (page == "Discover") return Gpu.Nvidia ? ("#76B900", "#1FC9A8", "#0E1A0C", "#0A120E") : ("#FF5A36", "#FFC15C", "#1C100E", "#140C0E");
            if (page == "Servers") return Palettes[3];
            if (page == "Settings") return Palettes[4];
            if (cur == null) return Gpu.Nvidia ? ("#76B900", "#1FC9A8", "#0E1A0C", "#0A120E") : Palettes[0];
            if (cur.Kind == "custom") return Palettes[2];
            var repo = (cur.ForkId ?? "").ToLowerInvariant();
            if (repo == "iceboerg00/larp-amd") return Palettes[0];
            if (repo == "larpcity/larp") return Palettes[1];
            int h = 0; foreach (var c in repo) h = h * 31 + c;
            return Palettes[2 + Math.Abs(h) % (Palettes.Length - 2)];
        }

        string lastPalette;

        void ApplyPalette()
        {
            var p = PaletteFor();
            var key = p.a + p.b + p.bg0;
            if (key == lastPalette) return;
            lastPalette = key;
            Color C(string hex, byte alpha = 255) { var c = (Color)ColorConverter.ConvertFromString(hex); c.A = alpha; return c; }
            var dur = TimeSpan.FromMilliseconds(snapshot ? 0 : 650);
            void Fade(System.Windows.Shapes.Ellipse e, Color to)
            {
                var brush = e.Fill as SolidColorBrush;
                if (brush == null || brush.IsFrozen) { brush = new SolidColorBrush(brush?.Color ?? to); e.Fill = brush; }
                brush.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(to, dur));
            }
            Fade(GlowA, C(p.a));
            Fade(GlowB, C(p.b));
            var bg = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 1) };
            bg.GradientStops.Add(new GradientStop(C(p.bg0, 0xE0), 0));
            bg.GradientStops.Add(new GradientStop(C(p.bg1, 0xD8), 0.55));
            bg.GradientStops.Add(new GradientStop(C("#0D0D13", 0xD0), 1));
            Hero.Background = bg;
        }

        void StartSweep()
        {
            sweepSb?.Stop();
            var sb = sweepSb = new Storyboard { RepeatBehavior = RepeatBehavior.Forever, Duration = TimeSpan.FromSeconds(7.5) };
            Timeline.SetDesiredFrameRate(sb, 30);
            var move = new DoubleAnimation(-500, 2400, TimeSpan.FromSeconds(1.9)) { BeginTime = TimeSpan.FromSeconds(1.2), EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut } };
            Storyboard.SetTarget(move, Sweep);
            Storyboard.SetTargetProperty(move, new PropertyPath("RenderTransform.Children[1].X"));
            var show = new DoubleAnimationUsingKeyFrames { BeginTime = TimeSpan.FromSeconds(1.2) };
            show.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(0.3))));
            show.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(1.6))));
            show.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(1.9))));
            Storyboard.SetTarget(show, Sweep);
            Storyboard.SetTargetProperty(show, new PropertyPath(OpacityProperty));
            sb.Children.Add(move);
            sb.Children.Add(show);
            sb.Begin(this, true);
        }

        // ---------------- sessions ----------------

        DateTime sessionStart;
        string sessionPreset;
        SessionRec liveSession;

        void SessionStarted()
        {
            sessionStart = DateTime.Now;
            config.LastPlayedId = running?.Id ?? cur?.Id;
            SaveConfig();
            UpdateJumpList();
            sessionPreset = ActivePreset(running ?? cur);
            liveSession = new SessionRec
            {
                ProfileId = running.Id, ForkId = running.ForkId, Tag = running.Tag, Start = sessionStart,
                Build = running.Kind == "larp" ? BuildInfo.Label(running.Exe, running.RunnerDir) : IOPath.GetFileNameWithoutExtension(running.Exe),
            };
        }

        void SessionEnded(int exitCode)
        {
            if (liveSession == null) return;
            liveSession.Seconds = (DateTime.Now - liveSession.Start).TotalSeconds;
            liveSession.ExitCode = exitCode;
            var stat = ReadRun(LogPathOf(running ?? cur));
            if (stat != null) { liveSession.AvgFps = Math.Round(stat.Value.avg, 1); liveSession.LowFps = Math.Round(stat.Value.low, 1); }
            var cpu = ReadCpu(LogPathOf(running ?? cur));
            if (cpu != null) { liveSession.PrepMs = Math.Round(cpu.Value.prep, 2); liveSession.Draws = Math.Round(cpu.Value.draws); liveSession.OnePctFps = Math.Round(cpu.Value.onePct, 1); liveSession.Hitches = cpu.Value.hitches; }
            liveSession.Flags = string.Join(", ", new[] { sessionPreset != null ? "preset " + sessionPreset : null, stat?.flags }.Where(f => !string.IsNullOrEmpty(f)));
            if (liveSession.Seconds >= 20) config.Sessions.Add(liveSession);   // a start that failed at once is not a session
            if (config.Sessions.Count > 1000) config.Sessions.RemoveRange(0, config.Sessions.Count - 1000);
            liveSession = null;
            SaveConfig();
        }

        static string Dur(double seconds)
        {
            var t = TimeSpan.FromSeconds(seconds);
            return t.TotalHours >= 1 ? $"{(int)t.TotalHours}h {t.Minutes:00}m" : t.TotalMinutes >= 1 ? $"{t.Minutes}m" : $"{t.Seconds}s";
        }

        IEnumerable<SessionRec> SessionsOf(string forkId) => config.Sessions.Where(s => string.Equals(s.ForkId, forkId, StringComparison.OrdinalIgnoreCase));

        /// "Continue playing": the last session, its save, and a one-click Play.
        void ContinueCard()
        {
            var last = config.Sessions.LastOrDefault(s => config.Profiles.Any(p => p.Id == s.ProfileId));
            if (last == null) return;
            var prof = config.Profiles.First(p => p.Id == last.ProfileId);
            var body = new Grid();
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var left = new StackPanel();
            left.Children.Add(new TextBlock { Text = "CONTINUE PLAYING", FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = (Brush)FindResource("Accent") });
            left.Children.Add(new TextBlock { Text = prof.ForkId != null ? $"{ForkName(prof.ForkId)}  ·  {prof.Tag}" : prof.Name, FontSize = 31, FontFamily = (FontFamily)FindResource("TitleFont"), Margin = new Thickness(0, 4, 0, 0) });
            var bits = new List<string> { $"Last played {Ago(last.Start.AddSeconds(last.Seconds))}", $"{Dur(last.Seconds)} session" };
            if (prof.Kind != "custom")
            {
                var (files, _, newest) = Saves.Stats(Saves.Find(Saves.DataDir(prof)));
                if (files > 0) bits.Add($"latest save {newest:MMM d, HH:mm}");
            }
            var total = SessionsOf(prof.ForkId).Sum(s => s.Seconds);
            if (total > 0) bits.Add($"{Dur(total)} on {(prof.ForkId != null ? ForkName(prof.ForkId) : prof.Name)}");
            left.Children.Add(new TextBlock { Text = string.Join("   ·   ", bits), FontSize = 12.5, Foreground = (Brush)FindResource("Muted"), Margin = new Thickness(0, 6, 0, 0), TextWrapping = TextWrapping.Wrap });
            body.Children.Add(left);
            var go = Btn("▶  Continue", () => { LeaveDiscover(); Select(prof); Play_Click(null, null); }, accent: true, margin: new Thickness(0));
            go.Padding = new Thickness(22, 12, 22, 12);
            go.VerticalAlignment = VerticalAlignment.Center;
            go.IsEnabled = !Busy && !externalRunning;
            Grid.SetColumn(go, 1);
            body.Children.Add(go);
            var card = new Border
            {
                CornerRadius = new CornerRadius(18), Padding = new Thickness(24, 20, 24, 20), Margin = new Thickness(0, 0, 0, 14), Child = body,
                Background = new LinearGradientBrush(Color.FromArgb(0x55, 0x3A, 0x10, 0x1C), Color.FromArgb(0x30, 0x2A, 0x12, 0x0C), 0),
                BorderThickness = new Thickness(1),
            };
            HoverGlow(card);
            Page.Children.Add(card);
        }

        /// Play time for this version and its fork, the longest session, and the run of clean exits.
        void SessionsCard()
        {
            if (cur?.ForkId == null) return;
            var fork = SessionsOf(cur.ForkId).ToList();
            if (fork.Count == 0) return;
            var mine = fork.Where(s => s.ProfileId == cur.Id).ToList();
            int streak = 0;
            for (int i = fork.Count - 1; i >= 0 && fork[i].ExitCode == 0; i--) streak++;
            var tiles = new WrapPanel();
            void Tile(string value, string label)
            {
                var sp = new StackPanel { Margin = new Thickness(0, 0, 34, 6) };
                sp.Children.Add(new TextBlock { Text = value, FontSize = 34, FontFamily = (FontFamily)FindResource("TitleFont") });
                sp.Children.Add(new TextBlock { Text = label, FontSize = 11.5, Foreground = (Brush)FindResource("Muted") });
                tiles.Children.Add(sp);
            }
            Tile(Dur(mine.Sum(s => s.Seconds)), "this version");
            Tile(Dur(fork.Sum(s => s.Seconds)), $"all {ForkName(cur.ForkId)}");
            Tile(fork.Count.ToString(), "sessions");
            Tile(Dur(fork.Max(s => s.Seconds)), "longest session");
            Tile(streak.ToString(), "clean exits in a row");
            var recent = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
            foreach (var s in fork.AsEnumerable().Reverse().Take(5))
                recent.Children.Add(new TextBlock
                {
                    Text = $"{s.Start:ddd MMM d, HH:mm}   ·   {Dur(s.Seconds)}   ·   {s.Tag} {s.Build}" + (s.ExitCode != 0 ? $"   ·   exit {s.ExitCode}" : ""),
                    FontSize = 12, Foreground = s.ExitCode != 0 ? new SolidColorBrush(Color.FromRgb(0xFF, 0xA2, 0x4D)) : (Brush)FindResource("Muted"), Margin = new Thickness(0, 3, 0, 0),
                });
            var body = new StackPanel();
            body.Children.Add(tiles);
            body.Children.Add(recent);
            Page.Children.Add(Card("Your sessions", null, body));
        }

        // ---------------- staggered entrances ----------------

        void Stagger()
        {
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            int i = 0;
            foreach (UIElement child in Page.Children)
            {
                var delay = TimeSpan.FromMilliseconds(Math.Min(i, 10) * 45);
                var slide = new TranslateTransform(0, 16);
                child.RenderTransform = slide;
                child.Opacity = 0;
                slide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(16, 0, TimeSpan.FromMilliseconds(380)) { BeginTime = delay, EasingFunction = ease });
                child.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(320)) { BeginTime = delay, EasingFunction = ease });
                i++;
            }
        }

        // ---------------- live performance ----------------

        static readonly Regex FpsLine = new Regex(@"(\d+(?:\.\d+)?) fps, (\d+(?:\.\d+)?) ms/frame", RegexOptions.Compiled);
        static readonly Regex MemLine = new Regex(@"memory: process (\d+) MB private", RegexOptions.Compiled);

        void UpdatePerf()
        {
            if (!Busy || running == null || running.Kind == "custom") { PerfPill.Visibility = Visibility.Collapsed; return; }
            var log = LogPathOf(running);
            double fps = -1, ms = -1, ramMb = -1;
            try
            {
                using var fs = new FileStream(log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                fs.Seek(Math.Max(0, fs.Length - 96 * 1024), SeekOrigin.Begin);
                var tail = new StreamReader(fs, Encoding.UTF8).ReadToEnd();
                var f = FpsLine.Matches(tail);
                if (f.Count > 0) { fps = double.Parse(f[^1].Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture); ms = double.Parse(f[^1].Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture); }
                var m = MemLine.Matches(tail);
                if (m.Count > 0) ramMb = double.Parse(m[^1].Groups[1].Value);
            }
            catch { }
            long vram = -1;
            try { vram = GpuMemory.Dedicated(proc.Id); } catch { }
            if (fps < 0 && vram <= 0) { PerfPill.Visibility = Visibility.Collapsed; return; }
            PerfPill.Visibility = Visibility.Visible;
            PerfFps.Text = fps >= 0 ? fps.ToString("0") : "--";
            var hex = fps < 0 ? "#8E8EA3" : fps >= 55 ? "#3DDC97" : fps >= 28 ? "#FFC15C" : "#FF5A36";
            PerfDot.Fill = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            var parts = new List<string>();
            if (ms >= 0) parts.Add($"{ms:0.0} ms");
            if (vram > 0) parts.Add($"VRAM {vram / 1073741824.0:0.0} GB");
            if (ramMb > 0) parts.Add($"RAM {ramMb / 1024:0.0} GB");
            PerfDetail.Text = string.Join("  ·  ", parts);
        }
    }

    /// Dedicated video memory a process uses, from Windows' "GPU Process Memory" performance counters (the same
    /// numbers Task Manager shows), read through pdh.dll.
    static class GpuMemory
    {
        [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern uint PdhOpenQuery(string source, IntPtr user, out IntPtr query);
        [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern uint PdhAddEnglishCounter(IntPtr query, string path, IntPtr user, out IntPtr counter);
        [DllImport("pdh.dll")] static extern uint PdhCollectQueryData(IntPtr query);
        [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern uint PdhGetFormattedCounterArray(IntPtr counter, uint format, ref uint size, out uint count, IntPtr buffer);
        [DllImport("pdh.dll")] static extern uint PdhCloseQuery(IntPtr query);
        const uint FmtLarge = 0x400, MoreData = 0x800007D2;

        static int openPid = -1;
        static IntPtr query, counter;

        public static long Dedicated(int pid)
        {
            if (pid != openPid)
            {
                if (query != IntPtr.Zero) PdhCloseQuery(query);
                query = counter = IntPtr.Zero;
                if (PdhOpenQuery(null, IntPtr.Zero, out query) != 0) return -1;
                if (PdhAddEnglishCounter(query, $@"\GPU Process Memory(pid_{pid}_*)\Dedicated Usage", IntPtr.Zero, out counter) != 0) return -1;
                openPid = pid;
            }
            if (PdhCollectQueryData(query) != 0) return -1;
            uint size = 0, count;
            var r = PdhGetFormattedCounterArray(counter, FmtLarge, ref size, out count, IntPtr.Zero);
            if (r != MoreData || size == 0) return -1;
            var buf = Marshal.AllocHGlobal((int)size);
            try
            {
                if (PdhGetFormattedCounterArray(counter, FmtLarge, ref size, out count, buf) != 0) return -1;
                long total = 0;
                int stride = IntPtr.Size + 16;   // name pointer, then CStatus (4) + padding (4) + the 8-byte value
                for (int i = 0; i < count; i++) total += Marshal.ReadInt64(buf, i * stride + IntPtr.Size + 8);
                return total;
            }
            finally { Marshal.FreeHGlobal(buf); }
        }
    }
}
