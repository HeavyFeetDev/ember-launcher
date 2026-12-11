using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Shell;
using System.Windows.Threading;
using IOPath = System.IO.Path;

namespace Ember
{
    /// The premium pass: the welcome flow on first start, the launch screen, build cards with art in the sidebar,
    /// micro-interactions (lift, press, count-up, chips), Windows 11 Snap Layouts on the maximize button and taskbar
    /// progress for downloads.
    public partial class MainWindow
    {
        // ================= sidebar: build cards with art =================

        static readonly Dictionary<string, ImageSource> thumbs = new Dictionary<string, ImageSource>(StringComparer.OrdinalIgnoreCase);

        /// The build's badge: a small crop of its fork's picture tinted with its colour; a live ring while it plays.
        Border ArtBadge(Profile p, Color accent, bool live)
        {
            var badge = new Border { Width = 34, Height = 34, CornerRadius = new CornerRadius(10), Background = new SolidColorBrush(Color.FromRgb(0x1E, 0x1E, 0x29)), ClipToBounds = true };
            string art = p.Kind != "custom" && p.ForkId != null ? (ForkArt.File(p.ForkId) ?? (NoArt ? null : ForkArt.GameArt(config.GameDir))) : null;
            var g = new Grid();
            if (art != null)
            {
                try
                {
                    if (!thumbs.TryGetValue(art, out var src))
                    {
                        var b = new System.Windows.Media.Imaging.BitmapImage();
                        b.BeginInit(); b.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad; b.DecodePixelWidth = 120; b.UriSource = new Uri(art); b.EndInit(); b.Freeze();
                        thumbs[art] = src = b;
                    }
                    // Each fork gets its own crop of the picture, so builds sharing the game's art still look different.
                    double off = ForkArt.File(p.ForkId) != null ? 0.3 : p.ForkId.Sum(ch => (int)ch) % 7 / 7.0 * 0.62;
                    g.Children.Add(new Rectangle { Fill = new ImageBrush(src) { Stretch = Stretch.UniformToFill, Viewbox = new Rect(off, 0.1, 0.38, 0.8) }, RadiusX = 10, RadiusY = 10 });
                    // The fork's colour over it, so builds of different forks stay apart at a glance.
                    g.Children.Add(new Rectangle { RadiusX = 10, RadiusY = 10, Fill = new LinearGradientBrush(Color.FromArgb(0x30, accent.R, accent.G, accent.B), Color.FromArgb(0xB0, accent.R, accent.G, accent.B), 90) });
                }
                catch { art = null; }
            }
            if (art == null) g.Children.Add(new TextBlock { Text = p.Kind == "custom" ? "▶" : "◆", FontSize = 13, Foreground = new SolidColorBrush(accent), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
            badge.Child = g;
            if (live)
            {
                badge.BorderBrush = (Brush)FindResource("Good"); badge.BorderThickness = new Thickness(2);
                badge.Effect = new DropShadowEffect { Color = Color.FromRgb(0x3D, 0xDC, 0x97), BlurRadius = 14, ShadowDepth = 0, Opacity = 0.7 };
            }
            return badge;
        }

        // ================= micro-interactions =================

        static readonly DropShadowEffect CardShadowHover = MakeHoverShadow();
        static DropShadowEffect MakeHoverShadow()
        {
            var e = new DropShadowEffect { Color = Colors.Black, BlurRadius = 40, ShadowDepth = 12, Direction = 270, Opacity = 0.42, RenderingBias = RenderingBias.Performance };
            e.Freeze();
            return e;
        }

        /// Cards rise a little, with a deeper shadow, under the cursor.
        void HoverLift(Border card)
        {
            card.MouseEnter += (s, e) =>
            {
                if (ReducedMotion) return;
                if (card.Effect == CardShadow) card.Effect = CardShadowHover;
                var tt = card.RenderTransform as TranslateTransform;
                if (tt == null || tt.IsFrozen) card.RenderTransform = tt = new TranslateTransform();
                tt.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(-2, TimeSpan.FromMilliseconds(160)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
            };
            card.MouseLeave += (s, e) =>
            {
                if (card.Effect == CardShadowHover) card.Effect = CardShadow;
                if (card.RenderTransform is TranslateTransform tt && !tt.IsFrozen)
                    tt.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(220)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
            };
        }

        /// Every button gives a little when pressed (the Play button has its own ignition).
        static void InitButtonPress()
        {
            EventManager.RegisterClassHandler(typeof(Button), UIElement.PreviewMouseLeftButtonDownEvent, new MouseButtonEventHandler((s, e) => Press((Button)s, 0.965)), true);
            EventManager.RegisterClassHandler(typeof(Button), UIElement.PreviewMouseLeftButtonUpEvent, new MouseButtonEventHandler((s, e) => Press((Button)s, 1)), true);
            EventManager.RegisterClassHandler(typeof(Button), UIElement.MouseLeaveEvent, new MouseEventHandler((s, e) => Press((Button)s, 1)), true);
        }

        static void Press(Button b, double to)
        {
            if (b.Name == "PlayBtn") return;
            if (Application.Current.MainWindow is MainWindow w && w.ReducedMotion) return;
            if (b.RenderTransform is not ScaleTransform st || st.IsFrozen)
            {
                if (to == 1 || (b.RenderTransform != null && b.RenderTransform != Transform.Identity && b.RenderTransform is not ScaleTransform)) return;
                b.RenderTransformOrigin = new Point(0.5, 0.5);
                b.RenderTransform = st = new ScaleTransform(1, 1);
            }
            var a = new DoubleAnimation(to, TimeSpan.FromMilliseconds(to < 1 ? 70 : 160)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
            st.BeginAnimation(ScaleTransform.ScaleXProperty, a);
            st.BeginAnimation(ScaleTransform.ScaleYProperty, a);
        }

        /// Header chips fade in one after another.
        void CascadeChips()
        {
            if (snapshot || ReducedMotion) return;
            int i = 0;
            foreach (UIElement c in Chips.Children)
            {
                c.Opacity = 0;
                c.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(260)) { BeginTime = TimeSpan.FromMilliseconds(40 * i++) });
            }
        }

        /// A number that counts up to its value (the Stats tiles).
        TextBlock CountUp(string value, TextBlock t)
        {
            if (snapshot || ReducedMotion || !int.TryParse(value, out var target) || target <= 1) { t.Text = value; return t; }
            t.Text = "0";
            var sw = Stopwatch.StartNew();
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
            timer.Tick += (s, e) =>
            {
                double k = Math.Min(1, sw.ElapsedMilliseconds / 700.0);
                t.Text = ((int)Math.Round(target * (1 - Math.Pow(1 - k, 3)))).ToString();
                if (k >= 1) timer.Stop();
            };
            timer.Start();
            return t;
        }

        // ================= Windows: Snap Layouts, taskbar progress =================

        [DllImport("user32.dll")] static extern bool GetCursorPos(out POINT p);
        [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }

        void InitNativeChrome()
        {
            if (snapshot) return;
            try
            {
                var src = HwndSource.FromHwnd(new WindowInteropHelper(this).Handle);
                src?.AddHook(ChromeHook);
            }
            catch { }
            TaskbarItemInfo = new TaskbarItemInfo();
        }

        bool maxHot;

        /// Windows 11 shows its Snap Layouts flyout when the maximize button answers "I'm the maximize button" to its
        /// hit test; Windows then also handles the click. Ember draws the hover itself.
        IntPtr ChromeHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            const int WM_NCHITTEST = 0x0084, WM_NCMOUSELEAVE = 0x02A2, WM_NCLBUTTONDOWN = 0x00A1, WM_NCLBUTTONUP = 0x00A2, HTMAXBUTTON = 9;
            if (msg == WM_NCHITTEST && MaxBtn.IsVisible)
            {
                try
                {
                    int x = (short)(lParam.ToInt64() & 0xFFFF), y = (short)((lParam.ToInt64() >> 16) & 0xFFFF);
                    var p = MaxBtn.PointFromScreen(new Point(x, y));
                    bool over = p.X >= 0 && p.Y >= 0 && p.X <= MaxBtn.ActualWidth && p.Y <= MaxBtn.ActualHeight;
                    SetMaxHot(over);
                    if (over) { handled = true; return new IntPtr(HTMAXBUTTON); }
                }
                catch { }
            }
            else if (msg == WM_NCMOUSELEAVE) SetMaxHot(false);
            else if (msg == WM_NCLBUTTONDOWN && wParam.ToInt32() == HTMAXBUTTON) { handled = true; }
            else if (msg == WM_NCLBUTTONUP && wParam.ToInt32() == HTMAXBUTTON) { handled = true; Max_Click(null, null); }
            return IntPtr.Zero;
        }

        void SetMaxHot(bool on)
        {
            if (on == maxHot) return;
            maxHot = on;
            MaxBtn.Background = on ? new SolidColorBrush(Color.FromArgb(0x22, 255, 255, 255)) : Brushes.Transparent;
        }

        /// Ember's taskbar button fills while something downloads.
        void UpdateTaskbarProgress()
        {
            if (TaskbarItemInfo == null) return;
            var items = ActiveDownloads();
            if (items.Count == 0) { TaskbarItemInfo.ProgressState = TaskbarItemProgressState.None; return; }
            var known = items.Where(x => x.frac >= 0).ToList();
            if (known.Count == 0) { TaskbarItemInfo.ProgressState = TaskbarItemProgressState.Indeterminate; return; }
            TaskbarItemInfo.ProgressState = TaskbarItemProgressState.Normal;
            TaskbarItemInfo.ProgressValue = known.Average(x => x.frac);
        }

        // ================= launch screen =================

        Grid launchLayer;
        StackPanel launchSteps;
        DispatcherTimer launchWatch;
        bool launchHidePending;

        /// After Play: a short cinematic screen with live steps until the game's window is up, then Ember steps aside.
        void ShowLaunchScreen()
        {
            bool demo = Environment.GetCommandLineArgs().Contains("--launch-demo");
            if ((snapshot && !demo) || running == null) return;
            if (launchLayer == null)
            {
                launchLayer = new Grid { Background = new SolidColorBrush(Color.FromArgb(0xE6, 0x08, 0x06, 0x0C)) };
                Grid.SetColumnSpan(launchLayer, 2);
                RootGrid.Children.Add(launchLayer);
            }
            launchLayer.Children.Clear();
            launchLayer.Visibility = Visibility.Visible;
            var glow = new Ellipse { Width = 560, Height = 560, IsHitTestVisible = false, Fill = new RadialGradientBrush { GradientStops = { new GradientStop(Color.FromArgb(0x66, 0xFF, 0x2E, 0x88), 0), new GradientStop(Color.FromArgb(0x1E, 0x7B, 0x2E, 0xFF), 0.5), new GradientStop(Color.FromArgb(0, 0x7B, 0x2E, 0xFF), 1) } } };
            launchLayer.Children.Add(glow);
            var stack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            var flame = SetupWindow.Flame(78);
            flame.HorizontalAlignment = HorizontalAlignment.Center;
            stack.Children.Add(flame);
            stack.Children.Add(new TextBlock { Text = "IGNITING", FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = new SolidColorBrush(Color.FromRgb(0xFF, 0x6F, 0xA8)), HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 22, 0, 4) });
            stack.Children.Add(new TextBlock { Text = Label(running), FontSize = 39, FontFamily = (FontFamily)FindResource("TitleFont"), HorizontalAlignment = HorizontalAlignment.Center });
            launchSteps = new StackPanel { Margin = new Thickness(0, 22, 0, 0), HorizontalAlignment = HorizontalAlignment.Center };
            stack.Children.Add(launchSteps);
            var hide = new Button { Content = "Hide", Margin = new Thickness(0, 26, 0, 0), HorizontalAlignment = HorizontalAlignment.Center, Padding = new Thickness(22, 8, 22, 8) };
            hide.Click += (s, e) => EndLaunchScreen();
            stack.Children.Add(hide);
            launchLayer.Children.Add(stack);
            if (!ReducedMotion)
            {
                launchLayer.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(260)));
                var pulse = new DoubleAnimation(0.75, 1.0, TimeSpan.FromSeconds(1.2)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = new SineEase() };
                Timeline.SetDesiredFrameRate(pulse, 30);
                glow.BeginAnimation(OpacityProperty, pulse);
            }

            var prof = running;
            bool cacheReady = prof.Kind == "larp" ? BuildCache.Ready(RunnerPaths.For(prof.RunnerDir), prof.Exe)
                            : ExeEngine.Of(prof) != null ? BuildCache.Ready(ExeEngine.Paths(prof), prof.Exe) : true;
            Step(cacheReady ? "Shaders and pipelines ready" : "First start: building shaders and pipelines (can take a few minutes)", cacheReady);
            Step($"Starting {IOPath.GetFileName(prof.Exe)}", true);
            var waiting = Step("Waiting for the game's window", false);
            var started = DateTime.Now;
            launchWatch?.Stop();
            if (demo) return;
            launchWatch = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
            launchWatch.Tick += (s, e) =>
            {
                if (!Busy) { EndLaunchScreen(); return; }
                if (GameWindowUp() || DateTime.Now - started > TimeSpan.FromSeconds(cacheReady ? 60 : 240))
                {
                    launchWatch.Stop();
                    Done(waiting, "Game window up");
                    var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
                    t.Tick += (o, a) => { t.Stop(); EndLaunchScreen(); };
                    t.Start();
                }
            };
            launchWatch.Start();
        }

        TextBlock Step(string text, bool done)
        {
            var t = new TextBlock { Text = (done ? "✓  " : "◌  ") + text, FontSize = 13.5, Foreground = (Brush)FindResource(done ? "Text" : "Muted"), Margin = new Thickness(0, 4, 0, 4), HorizontalAlignment = HorizontalAlignment.Center };
            if (!done && !ReducedMotion) { var a = new DoubleAnimation(0.45, 1, TimeSpan.FromSeconds(0.8)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever }; Timeline.SetDesiredFrameRate(a, 30); t.BeginAnimation(OpacityProperty, a); }
            launchSteps.Children.Add(t);
            return t;
        }

        void Done(TextBlock t, string text)
        {
            t.BeginAnimation(OpacityProperty, null); t.Opacity = 1;
            t.Text = "✓  " + text; t.Foreground = (Brush)FindResource("Good");
        }

        /// Whether a game window has appeared (the game itself, not a console).
        bool GameWindowUp()
        {
            try
            {
                foreach (var name in new[] { "larp", "victory-amd", "MiniXS", "game_scarlett_master" })
                    foreach (var p in Process.GetProcessesByName(name))
                        if (p.MainWindowHandle != IntPtr.Zero) return true;
                if (proc != null && !proc.HasExited) { proc.Refresh(); if (proc.MainWindowHandle != IntPtr.Zero && proc.ProcessName != "powershell") return true; }
            }
            catch { }
            return false;
        }

        void EndLaunchScreen()
        {
            launchWatch?.Stop();
            if (launchLayer == null || launchLayer.Visibility != Visibility.Visible) return;
            void Hide() { launchLayer.Visibility = Visibility.Collapsed; launchLayer.Children.Clear(); if (launchHidePending) { launchHidePending = false; GameStateChanged(); } }
            if (ReducedMotion) { Hide(); return; }
            var a = new DoubleAnimation(0, TimeSpan.FromMilliseconds(320));
            a.Completed += (s, e) => Hide();
            launchLayer.BeginAnimation(OpacityProperty, a);
        }

        bool LaunchScreenUp => launchLayer?.Visibility == Visibility.Visible;

        // ================= welcome flow =================

        Grid welcome;
        int welcomeStep;

        /// First start: welcome, find the game, pick a build, make it yours. Shown once (Settings has nothing to redo it;
        /// --welcome shows it again for testing).
        void ShowWelcome()
        {
            if (welcome == null)
            {
                welcome = new Grid { Background = new SolidColorBrush(Color.FromArgb(0xF2, 0x0A, 0x07, 0x10)) };
                Grid.SetColumnSpan(welcome, 2);
                RootGrid.Children.Add(welcome);
            }
            welcome.Visibility = Visibility.Visible;
            DrawWelcome();
        }

        void DrawWelcome()
        {
            welcome.Children.Clear();
            welcome.Children.Add(new Ellipse { Width = 760, Height = 760, IsHitTestVisible = false, Margin = new Thickness(0, -260, 0, 0), Fill = new RadialGradientBrush { GradientStops = { new GradientStop(Color.FromArgb(0x55, 0xFF, 0x2E, 0x88), 0), new GradientStop(Color.FromArgb(0x18, 0x7B, 0x2E, 0xFF), 0.55), new GradientStop(Color.FromArgb(0, 0x7B, 0x2E, 0xFF), 1) } } });
            var card = new StackPanel { Width = 560, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            // Step dots.
            var dots = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 26) };
            for (int i = 0; i < 4; i++) dots.Children.Add(new Border { Width = i == welcomeStep ? 22 : 8, Height = 8, CornerRadius = new CornerRadius(4), Margin = new Thickness(4, 0, 4, 0), Background = i == welcomeStep ? (Brush)FindResource("AccentGrad") : new SolidColorBrush(Color.FromArgb(0x40, 255, 255, 255)) });
            card.Children.Add(dots);
            TextBlock H(string t) => new TextBlock { Text = t, FontSize = 39, FontFamily = (FontFamily)FindResource("TitleFont"), HorizontalAlignment = HorizontalAlignment.Center, TextAlignment = TextAlignment.Center };
            TextBlock P(string t) => new TextBlock { Text = t, FontSize = 14, Foreground = (Brush)FindResource("Muted"), TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 10, 0, 0) };
            var nav = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 30, 0, 0) };
            Button Next(string text, Action a, bool accent = true) { var b = Btn(text, a, accent: accent); b.Padding = new Thickness(26, 11, 26, 11); return b; }
            void Go(int step) { welcomeStep = step; DrawWelcome(); }

            switch (welcomeStep)
            {
                case 0:
                    var flame = SetupWindow.Flame(96); flame.HorizontalAlignment = HorizontalAlignment.Center; flame.Margin = new Thickness(0, 0, 0, 22);
                    card.Children.Add(flame);
                    card.Children.Add(H("Welcome to Ember"));
                    card.Children.Add(P("The launcher for the community's GTA VI PC builds. Three quick steps and you're playing."));
                    var gpuCard = Gpu.DetectedCard();
                    card.Children.Add(P(gpuCard != null
                        ? $"Ember found your {gpuCard}, so it shows {Gpu.Label} builds. You can switch in Settings > Graphics card."
                        : $"Ember shows {Gpu.Label} builds. You can switch to the other vendor's in Settings > Graphics card."));
                    nav.Children.Add(Next("Get started", () => Go(1)));
                    nav.Children.Add(Next("Skip", FinishWelcome, accent: false));
                    break;
                case 1:
                    card.Children.Add(H("Where's your game?"));
                    card.Children.Add(P("The folder with game_scarlett_master.exe, from your own copy of the game. Ember never downloads or shares game files."));
                    var found = string.IsNullOrEmpty(config.GameDir) ? FindGameDir() : config.GameDir;
                    var box = new TextBox { Text = found ?? "", Width = 400, Margin = new Thickness(0, 22, 8, 0) };
                    var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
                    row.Children.Add(box);
                    row.Children.Add(Btn("Browse…", () => { var d = new Microsoft.Win32.OpenFolderDialog { Title = "The folder with game_scarlett_master.exe" }; if (d.ShowDialog(this) == true) box.Text = d.FolderName; }, margin: new Thickness(0, 22, 0, 0)));
                    card.Children.Add(row);
                    var check = new TextBlock { FontSize = 13, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 12, 0, 0) };
                    void Check()
                    {
                        bool ok = File.Exists(IOPath.Combine(box.Text.Trim(), "game_scarlett_master.exe"));
                        check.Text = ok ? "✓  Found game_scarlett_master.exe" : box.Text.Trim().Length == 0 ? "Choose the game's folder" : "✕  game_scarlett_master.exe isn't in that folder";
                        check.Foreground = ok ? (Brush)FindResource("Good") : new SolidColorBrush(Color.FromRgb(0xFF, 0x8A, 0x6B));
                    }
                    box.TextChanged += (s, e) => Check(); Check();
                    card.Children.Add(check);
                    nav.Children.Add(Next("Back", () => Go(0), accent: false));
                    nav.Children.Add(Next("Continue", () =>
                    {
                        if (!File.Exists(IOPath.Combine(box.Text.Trim(), "game_scarlett_master.exe"))) { Check(); return; }
                        SetGameDir(box.Text.Trim()); Go(2);
                    }));
                    break;
                case 2:
                    card.Children.Add(H("Pick a build"));
                    var top = GpuForks().Where(x => x.pw != null).OrderByDescending(x => x.pw.Score).FirstOrDefault();
                    if (config.Profiles.Any(p => p.Kind != "custom"))
                        card.Children.Add(P("You already have builds installed. You can add more any time on Discover."));
                    else if (top.repo != null)
                    {
                        card.Children.Add(P($"The best-rated {Gpu.Label} build on PortWatch right now is {top.name}: {top.pw.Score:0.#}% lab score, {(top.pw.GpuFps > 0 ? $"about {top.pw.GpuFps:0} fps on {Gpu.Label}, " : "")}works for {top.pw.Works * 100:0}% of testers."));
                        var repo = top.repo;
                        nav.Children.Add(Next($"Install {top.name}", async () =>
                        {
                            var rels = await GitHub.Releases(repo);
                            var rel = rels.FirstOrDefault(r => !r.Pre && r.Pick() != null);
                            if (rel == null) { ToastMsg($"No download for {Gpu.Label} right now; see Discover", false); Go(3); return; }
                            Go(3);
                            _ = InstallFork(repo, rel);
                        }));
                    }
                    else card.Children.Add(P($"PortWatch's list is still loading; Discover shows every {Gpu.Label} build."));
                    nav.Children.Insert(0, Next("Back", () => Go(1), accent: false));
                    nav.Children.Add(Next(config.Profiles.Any(p => p.Kind != "custom") ? "Continue" : "Skip for now", () => Go(3), accent: config.Profiles.Any(p => p.Kind != "custom")));
                    break;
                default:
                    card.Children.Add(H("Make it yours"));
                    card.Children.Add(P("Change any of these later in Settings."));
                    var opts = new StackPanel { Width = 440, Margin = new Thickness(0, 22, 0, 0) };
                    opts.Children.Add(Row("Window backdrop", null, Combo(new[] { "Acrylic", "Mica", "Off" }, char.ToUpperInvariant(config.Backdrop[0]) + config.Backdrop.Substring(1), false, v => { config.Backdrop = v.ToLowerInvariant(); SaveConfig(); ApplyAppearance(); }, 150)));
                    var mus = new CheckBox { Style = (Style)FindResource("Switch"), IsChecked = config.Music };
                    mus.Click += (s, e) => { config.Music = mus.IsChecked == true; SaveConfig(); UpdateMusic(); };
                    opts.Children.Add(Row("Launcher music", "Ember's theme, by HeavyFeet", mus));
                    var snd = new CheckBox { Style = (Style)FindResource("Switch"), IsChecked = config.Sounds };
                    snd.Click += (s, e) => { config.Sounds = snd.IsChecked == true; SaveConfig(); };
                    opts.Children.Add(Row("Sounds", null, snd));
                    card.Children.Add(opts);
                    nav.Children.Add(Next("Back", () => Go(2), accent: false));
                    nav.Children.Add(Next("Start using Ember", FinishWelcome));
                    break;
            }
            card.Children.Add(nav);
            welcome.Children.Add(card);
            if (!snapshot && !ReducedMotion)
            {
                var tt = new TranslateTransform(18, 0); card.RenderTransform = tt;
                tt.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(18, 0, TimeSpan.FromMilliseconds(280)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
                card.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(240)));
            }
        }

        void FinishWelcome()
        {
            config.Welcomed = true; SaveConfig();
            if (welcome == null) return;
            var a = new DoubleAnimation(0, TimeSpan.FromMilliseconds(ReducedMotion ? 0 : 300));
            a.Completed += (s, e) => { welcome.Visibility = Visibility.Collapsed; welcome.Children.Clear(); welcome.Opacity = 1; };
            welcome.BeginAnimation(OpacityProperty, a);
            RenderSide(); Render();
        }

        /// Common places a game folder lives: Xbox app installs on each drive, and folders named after the game.
        static string FindGameDir()
        {
            try
            {
                foreach (var d in DriveInfo.GetDrives().Where(d => d.IsReady && d.DriveType == DriveType.Fixed))
                {
                    var root = d.RootDirectory.FullName;
                    foreach (var dir in new[] { IOPath.Combine(root, "XboxGames"), IOPath.Combine(root, "My Games"), IOPath.Combine(root, "Games") })
                    {
                        if (!Directory.Exists(dir)) continue;
                        foreach (var sub in Directory.EnumerateDirectories(dir).Take(60))
                        {
                            foreach (var cand in new[] { sub, IOPath.Combine(sub, "Content") })
                                if (File.Exists(IOPath.Combine(cand, "game_scarlett_master.exe"))) return cand;
                        }
                    }
                }
            }
            catch { }
            return null;
        }
    }
}
