using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using IOPath = System.IO.Path;

namespace Ember
{
    public partial class MainWindow : Window
    {
        AppConfig config;
        Profile cur;
        Process proc;
        /// The build that was started: it stays the one shown as running while you look at other builds.
        Profile running;
        DateTime started;
        StreamWriter logWriter;
        readonly DispatcherTimer timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        string page = "Builds";
        bool externalRunning, snapshot;
        int tick;
        readonly DiscordPresence discord = new DiscordPresence();
        FireEffect fire;
        const string DiscordAppId = "1580128046780784683";   // the Ember application on Discord

        static readonly string[] Accents = { "#FF2E63", "#FF8A2B", "#B84DFF", "#2EC5FF", "#3DDC97", "#FFD23F" };

        /// Forks shown even before PortWatch answers: the two larp packages for AMD, LarpCity for NVIDIA.
        static (string repo, string name)[] Pinned => Gpu.Nvidia
            ? new[] { ("larpcity/larp", "LarpCity") }
            : new[] { ("iceboerg00/larp-amd", "larp-amd"), ("larpcity/larp", "LarpCity") };

        /// Options only the other vendor's cards have, left off the Graphics and Runner pages.
        static bool VendorHidden(string key) => Gpu.Nvidia && (key == "antilag2" || key == "amd_leave_out");

        static readonly string[] FeaturedSettings =
        {
            "picture_mode", "resolution", "display_mode", "frame_rate", "upscaler", "fsr_version", "upscaler_mode", "upscaler_sharpening", "frame_generation",
            "frame_generator", "antilag2", "exposure", "borderless", "texture_detail", "taa", "motion_blur",
        };

        static readonly string[] FeaturedOptions =
        {
            "hdr", "hdr_paper_white", "hdr_max_nits", "wave_lanes", "pipeline_wait", "pipeline_hold", "game_taa",
            "antilag2", "fsr_fg_version", "fg_hudless", "frame_rate", "compile_threads",
        };

        static readonly Dictionary<string, string[]> OptionValues = new Dictionary<string, string[]>
        {
            ["frame_rate"] = new[] { "default", "30", "40", "60" },
            ["stream_budget"] = new[] { "default", "2000", "3000", "4000", "6000" },
            ["wave_lanes"] = new[] { "default", "32", "64" },
            ["darner_mouse"] = new[] { "default", "off", "on" },
            ["fsr_fg_version"] = new[] { "default", "3.1", "4.0" },
            ["gpu_debug"] = new[] { "on", "off" },
            ["mesh_counts"] = new[] { "default", "exact" },
            ["heap_first_lane"] = new[] { "default", "on", "off" },
            ["audio_gain"] = new[] { "default", "0.5", "0.75", "1", "1.5", "2" },
            ["audio_reverb"] = new[] { "on", "off" },
            ["byte_views"] = new[] { "default", "off" },
            ["shader_replace"] = new[] { "on", "off" },
            ["pipeline_wait"] = new[] { "full", "4", "8", "12", "16" },
            ["cpu_cores"] = new[] { "fast", "all" },
            ["compile_threads"] = new[] { "default", "max" },
            ["leave_out"] = new[] { "none" },
            ["fg_hudless"] = new[] { "on", "off" },
            ["heap_nonuniform"] = new[] { "default" },
            ["no_live_quads"] = new[] { "default", "off" },
            ["amd_leave_out"] = new[] { "default" },
            ["defer_discards"] = new[] { "off", "on" },
            ["pipeline_hold"] = new[] { "all", "drawn" },
            ["fg_proxy"] = new[] { "off", "on" },
            ["antilag2"] = new[] { "menu", "on", "off" },
            ["xess_fg"] = new[] { "off" },
            ["game_taa"] = new[] { "auto", "keep" },
            ["prompts"] = new[] { "auto", "xbox", "ps" },
            ["bindings_only"] = new[] { "off", "on" },
            ["hdr"] = new[] { "off", "on" },
            ["hdr_paper_white"] = new[] { "default", "100", "150", "200", "250", "300" },
            ["hdr_max_nits"] = new[] { "default", "600", "800", "1000", "1400" },
        };

        static readonly HashSet<string> EditableOptions = new HashSet<string>
        {
            "stream_budget", "audio_gain", "pipeline_wait", "cpu_cores", "compile_threads", "leave_out", "heap_nonuniform",
            "no_live_quads", "amd_leave_out", "xess_fg", "prompts", "hdr_paper_white", "hdr_max_nits",
        };

        static readonly Dictionary<string, string> OptionHelp = new Dictionary<string, string>
        {
            ["hdr"] = "HDR10 output. Windows HDR must be on for the display, else it stays SDR.",
            ["hdr_paper_white"] = "Menu and HUD brightness on an HDR display, in nits (80 to 500, default 150).",
            ["hdr_max_nits"] = "Your display's peak brightness, if Windows reports it wrong.",
            ["wave_lanes"] = "Shader wave width. A change retranslates every shader at the next start (20 to 30 minutes).",
            ["pipeline_wait"] = "full: a draw waits for its pipeline. A number: wait at most that many ms, then skip the draw this frame.",
            ["pipeline_hold"] = "all: the game is held until every queued pipeline is built. drawn: only those being drawn.",
            ["game_taa"] = "auto: larp's upscaler replaces the game's TAA. keep: the game's own TAA stays on.",
            ["antilag2"] = "AMD Anti-Lag 2. menu follows the in-game F10 setting.",
            ["fsr_fg_version"] = "Which FSR frame generation version is loaded.",
            ["fg_hudless"] = "Frame generation gets the picture without the HUD, so the HUD does not smear.",
            ["frame_rate"] = "Frame-rate cap. default follows the game settings / F10.",
            ["compile_threads"] = "Threads that build pipelines while loading.",
        };

        public MainWindow()
        {
            // The graphics card mode first: the accent colours are read as the window's XAML loads.
            Gpu.Set(AppConfig.Load().GpuMode);
            var gpuEarly = Array.IndexOf(Environment.GetCommandLineArgs(), "--gpu");
            if (gpuEarly >= 0 && gpuEarly + 1 < Environment.GetCommandLineArgs().Length) Gpu.Set(Environment.GetCommandLineArgs()[gpuEarly + 1]);
            Gpu.ApplyTheme();
            GitHub.TestNoGitHub = Environment.GetCommandLineArgs().Contains("--no-github");
            InitializeComponent();
            var args = Environment.GetCommandLineArgs();
            snapshot = args.Contains("--snapshot") || args.Contains("--install") || args.Contains("--achievements-update") || args.Contains("--achievements-test") || args.Contains("--uninstall") || args.Contains("--launch-plan") || args.Contains("--fire-bench");
            if (snapshot)
            {
                WindowStartupLocation = WindowStartupLocation.Manual;
                Left = -6000; Top = 0;
                ShowActivated = false;
                ShowInTaskbar = false;
            }
            config = AppConfig.Load();
            Gpu.Set(config.GpuMode);
            // Test switch: --gpu amd|nvidia shows that vendor's builds for this run only (nothing is saved).
            var gpuArg = Array.IndexOf(args, "--gpu");
            if (gpuArg >= 0 && gpuArg + 1 < args.Length) Gpu.Set(args[gpuArg + 1]);
            if (string.IsNullOrWhiteSpace(config.GameDir))
            {
                // First start: no game folder yet; Settings (or a version's Profile tab) sets it.
            }
            config.SyncInstalls();
            SaveConfig();

            timer.Tick += (s, e) => OnTick();
            timer.Start();
            SourceInitialized += (s, e) => StyleWindow();
            StateChanged += (s, e) => RootGrid.Margin = WindowState == WindowState.Maximized ? new Thickness(7) : new Thickness(0);
            Loaded += async (s, e) => await OnLoaded();
            Closing += OnWindowClosing;
            discord.StatusChanged += () => Dispatcher.BeginInvoke(new Action(() => { if (page == "Settings") RenderPage(); }));
            Hero.SizeChanged += (s, e) => PlaceGlow();
            fire = new FireEffect(FireLayer) { Enabled = config.FireEffect && !snapshot };
            // Press on the header to light a flame, hold and drag to carry it, let go and it burns out. Buttons in the
            // header handle their own clicks, so pressing Play or a chip never lights it.
            Hero.MouseLeftButtonDown += (s, e) => { fire.Ignite(e.GetPosition(FireLayer)); Hero.CaptureMouse(); };
            Hero.MouseMove += (s, e) => { if (e.LeftButton == MouseButtonState.Pressed && Hero.IsMouseCaptured) fire.Move(e.GetPosition(FireLayer)); };
            Hero.MouseLeftButtonUp += (s, e) => { if (Hero.IsMouseCaptured) Hero.ReleaseMouseCapture(); };
            Hero.LostMouseCapture += (s, e) => fire.Leave();
            PlayBtn.MouseEnter += (s, e) => ScalePlay(1.035);
            PlayBtn.MouseLeave += (s, e) => ScalePlay(1.0);
        }

        async Task OnLoaded()
        {
            InitShowcase();
            if (!snapshot) RunSplash();
            RenderSelfUpdate();
            UpdateAmbient();
            Select(config.Profiles.FirstOrDefault(p => p.Id == config.SelectedId) ?? config.Profiles.FirstOrDefault());
            var a = Environment.GetCommandLineArgs();
            InitLaunchpad();
            InitGamepad();
            InitModDrop();
            InitButtonPress();
            BrandWord.Content = Wordmark.Make(24);
            ApplyGpuBranding();
            SplashWord.Content = Wordmark.Make(56);
            InitToasts();
            if (snapshot) Dispatcher.BeginInvoke(new Action(() => PolishDemos(a)), DispatcherPriority.Loaded);
            if (a.Contains("--launch-demo")) { running = cur; ShowLaunchScreen(); }
            SourceInitialized += (s, e) => InitNativeChrome();
            if (!snapshot || a.Contains("--welcome"))
            {
                { var wi = Array.IndexOf(a, "--welcome-step"); if (wi > 0 && wi + 1 < a.Length) int.TryParse(a[wi + 1], out welcomeStep); }
                if (a.Contains("--welcome") || (!config.Welcomed && config.Profiles.Count == 0 && string.IsNullOrEmpty(config.GameDir))) ShowWelcome();
                else if (!config.Welcomed) { config.Welcomed = true; SaveConfig(); }
            }
            if (!snapshot && a.Contains("--play")) _ = Dispatcher.BeginInvoke(new Action(() => HandleArgs(a, false)), DispatcherPriority.ApplicationIdle);

            // Ember.exe --achievements-update: bring the built-in achievements up to date headlessly, log, quit.
            if (a.Contains("--achievements-update"))
            {
                var logFile = IOPath.Combine(AppContext.BaseDirectory, "install.log");
                try
                {
                    var r = await Achievements.EnsureLatest(new Progress<string>(t => File.AppendAllText(logFile, t + "\r\n")));
                    File.AppendAllText(logFile, $"ACH OK {r ?? "nothing to do"} · installed {Achievements.Installed()?.tag} · pak {(Achievements.Pak != null ? "yes" : "no")}\r\n");
                }
                catch (Exception ex) { File.AppendAllText(logFile, "ACH FAIL " + ex.Message + "\r\n"); }
                File.AppendAllText(logFile, $"ICONS fetched {await Achievements.EnsureIcons(AchievementBook.Load().Select(x => x.Id))} · in folder {(Directory.Exists(Achievements.IconsDir) ? Directory.GetFiles(Achievements.IconsDir, "*.png").Length : 0)}\r\n");
                Close();
                return;
            }

            // Ember.exe --achievements-test owner/repo: what Play does for that fork's newest version (link, clean run, off), logged.
            var at = Array.IndexOf(a, "--achievements-test");
            if (at >= 0 && at + 1 < a.Length)
            {
                var logFile = IOPath.Combine(AppContext.BaseDirectory, "install.log");
                void L(string t) => File.AppendAllText(logFile, t + "\r\n");
                // A folder instead of owner/repo: a stand-in larp build there (keeps tests out of real builds).
                var prof = Directory.Exists(a[at + 1]) ? new Profile { Kind = "larp", RunnerDir = a[at + 1], Exe = IOPath.Combine(a[at + 1], "bin", "larp.exe") }
                    : config.Profiles.Where(x => string.Equals(x.ForkId, a[at + 1], StringComparison.OrdinalIgnoreCase)).OrderByDescending(x => x.Tag).FirstOrDefault();
                if (prof == null) { L("ACHT no such profile"); Close(); return; }
                var dir = Mods.DirFor(prof);
                void Show(string when)
                {
                    L($"-- {when}: {dir}");
                    if (!Directory.Exists(dir)) { L("   (no folder)"); return; }
                    foreach (var e in new DirectoryInfo(dir).GetFileSystemInfos())
                        L($"   {e.Name}{(e is DirectoryInfo d && d.Attributes.HasFlag(FileAttributes.ReparsePoint) ? "  [junction]" : "")}{(e is FileInfo f ? $"  {f.Length / 1048576.0:0.0} MB" : "")}");
                    L($"   listed as user mods: {string.Join(", ", Mods.List(dir).Select(m => m.Name))}");
                }
                L($"ACHT supports={Achievements.Supports(prof)} kind={prof.Kind}");
                Show("before");
                L("prepare(on): " + (Achievements.Prepare(prof, true) ?? "ok"));
                L($"valid keys: Home={Achievements.ValidKey("Home")} ctrl+j={Achievements.ValidKey("ctrl+j")} 0x07={Achievements.ValidKey("0x07")} foo={Achievements.ValidKey("foo")}; pads: LB+RB+Down={Achievements.ValidPad("LB+RB+Down")} View+Menu={Achievements.ValidPad("View+Menu")} LB={Achievements.ValidPad("LB")} Q+W={Achievements.ValidPad("Q+W")}");
                L($"key before: {Achievements.OpenKey()}  fix(first): {Achievements.FixKey(true) ?? "unchanged"}  after: {Achievements.OpenKey()}  again: {Achievements.FixKey(false) ?? "unchanged"}");
                Show("after Play");
                var paused = Achievements.PauseMods(prof);
                L($"clean run paused: {string.Join(", ", paused.Select(IOPath.GetFileName))}");
                Show("during Play without mods");
                Achievements.ResumeMods(new[] { dir, Mods.GlobalLarpDir });
                Show("after the game");
                L("prepare(off): " + (Achievements.Prepare(prof, false) ?? "ok"));
                Show("achievements off");
                L("prepare(on) again: " + (Achievements.Prepare(prof, true) ?? "ok"));
                Close();
                return;
            }

            // Ember.exe --install owner/repo [tag]: install headlessly (newest release without a tag) and quit.
            var ii = Array.IndexOf(a, "--install");
            if (ii >= 0 && ii + 1 < a.Length)
            {
                var repo = a[ii + 1];
                var tag = ii + 2 < a.Length && !a[ii + 2].StartsWith("--") ? a[ii + 2] : null;
                var logFile = IOPath.Combine(AppContext.BaseDirectory, "install.log");
                try
                {
                    var rels = await GitHub.Releases(repo, true);
                    var rel = tag == null ? rels.FirstOrDefault(r => !r.Pre && r.Pick() != null) : rels.FirstOrDefault(r => r.Tag == tag);
                    if (rel == null) throw new InvalidOperationException("no such release");
                    var progress = new Progress<(string text, double frac)>(v => File.AppendAllText(logFile, $"{v.frac:P0} {v.text}\r\n"));
                    var rec = await Task.Run(() => Installer.InstallRelease(repo, rel, config.GameDir, progress, System.Threading.CancellationToken.None));
                    config.SyncInstalls(); SaveConfig();
                    File.AppendAllText(logFile, $"OK {rec.Dir} {rec.Kind} {rec.Exe}\r\n");
                }
                catch (Exception ex) { File.AppendAllText(logFile, "FAIL " + ex.Message + "\r\n"); }
                Close();
                return;
            }

            var ui = Array.IndexOf(a, "--uninstall");
            if (ui >= 0 && ui + 2 < a.Length)
            {
                var logFile = IOPath.Combine(AppContext.BaseDirectory, "install.log");
                var rec = Store.Installed(a[ui + 1]).FirstOrDefault(r => r.Tag == a[ui + 2]);
                if (rec == null) File.AppendAllText(logFile, "UNINSTALL FAIL not installed" + Environment.NewLine);
                else { await UninstallVersion(rec, headless: true); File.AppendAllText(logFile, $"UNINSTALL {(Directory.Exists(rec.Dir) ? "FAIL" : "OK")} fork-dir-left={Directory.Exists(Store.ForkDir(rec.Repo))}" + Environment.NewLine); }
                Close();
                return;
            }
            // Test switches: --select owner/repo opens that fork's newest version; --launch-plan <file> writes what
            // Play would start (program, arguments, LARP_/VICTORY_ variables) without starting it, then quits.
            var sel = Array.IndexOf(a, "--select");
            if (sel >= 0 && sel + 1 < a.Length)
            {
                var pick = config.Profiles.Where(x => string.Equals(x.ForkId, a[sel + 1], StringComparison.OrdinalIgnoreCase)).OrderByDescending(x => x.Tag).FirstOrDefault();
                if (pick != null) Select(pick);
            }
            var lp = Array.IndexOf(a, "--launch-plan");
            if (lp >= 0 && lp + 1 < a.Length)
            {
                var sbp = new StringBuilder();
                try
                {
                    var notes = new List<string>();
                    var psi = cur.Kind == "larp" ? Launch.ForLarp(cur, Paths, notes) : cur.Kind == "exe" ? Launch.ForExe(cur, config.GameDir, notes) : Launch.ForCustom(cur);
                    sbp.AppendLine($"profile {cur.ForkId} {cur.Tag} engine={ExeEngine.Of(cur) ?? cur.Kind}");
                    sbp.AppendLine($"file {psi.FileName}");
                    sbp.AppendLine($"args {psi.Arguments}");
                    foreach (var kv in psi.Environment.Where(k => k.Key.StartsWith("LARP_") || k.Key.StartsWith("VICTORY_") || k.Key.StartsWith("BOGDY_")).OrderBy(k => k.Key)) sbp.AppendLine($"env {kv.Key}={kv.Value}");
                    foreach (var n in notes) sbp.AppendLine("note " + n);
                    sbp.AppendLine($"saves {Saves.DataDir(cur)}");
                    if (ExeEngine.Of(cur) != null) sbp.AppendLine($"settings {ExeEngine.Paths(cur).SettingsIni}");
                }
                catch (Exception ex) { sbp.AppendLine("error " + ex.Message); }
                File.WriteAllText(a[lp + 1], sbp.ToString());
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);   // closing inside Loaded breaks the window chrome
                Close();
                return;
            }
            var i = Array.IndexOf(a, "--tab");
            if (i >= 0 && i + 1 < a.Length)
                foreach (var rb in new[] { NavBuilds, NavGraphics, NavRunner, NavSaves, NavMods, NavProfile, NavStats, NavAchievements, NavGallery, NavLog })
                    if (string.Equals(PageName(rb), a[i + 1], StringComparison.OrdinalIgnoreCase)) rb.IsChecked = true;
            if (i >= 0 && i + 1 < a.Length && a[i + 1].Equals("Discover", StringComparison.OrdinalIgnoreCase)) ShowDiscover();
            if (i >= 0 && i + 1 < a.Length && a[i + 1].Equals("Servers", StringComparison.OrdinalIgnoreCase)) ShowServers();
            if (i >= 0 && i + 1 < a.Length && a[i + 1].Equals("Settings", StringComparison.OrdinalIgnoreCase)) Settings_Click(null, null);
            var st = Array.IndexOf(a, "--settings-tab");
            if (st >= 0 && st + 1 < a.Length) { settingsTab = a[st + 1]; RenderPage(); }
            var sq = Array.IndexOf(a, "--search");
            if (sq >= 0 && sq + 1 < a.Length) SearchBox.Text = a[sq + 1];
            var j = Array.IndexOf(a, "--snapshot");
            if (j >= 0 && j + 1 < a.Length)
            {
                await LoadPortWatch();
                for (int k = 0; k < 200 && serversLoading; k++) await Task.Delay(100);
                if (cur?.ForkId != null && cur.Kind != "custom" && !NoArt) { await ForkArt.Ensure(cur.ForkId); lastPalette = null; RenderHero(); }
                var sc = Array.IndexOf(a, "--scroll");
                if (sc >= 0 && sc + 1 < a.Length) { PageScroll.UpdateLayout(); PageScroll.ScrollToVerticalOffset(double.Parse(a[sc + 1])); PageScroll.UpdateLayout(); }
                if (a.Contains("--music-test")) File.WriteAllText(a[j + 1] + ".txt", await LauncherMusic.SilentTest(21));
                if (a.Contains("--pad-test"))
                {
                    string Name(object o) => o is FrameworkElement fe ? $"{fe.GetType().Name}({(fe as ContentControl)?.Content as string ?? (fe as TextBox)?.Text ?? fe.Name}){(SidebarBorder.IsAncestorOf(fe) ? "[side]" : Page.IsAncestorOf(fe) ? "[page]" : "[other]")}@y{(int)fe.TranslatePoint(new Point(0, 0), PageScroll).Y}" : "none";
                    var trail = new System.Collections.Generic.List<string>();
                    for (int k = 0; k < 3; k++) { PadMove("down"); await Task.Delay(60); trail.Add(Name(Keyboard.FocusedElement ?? FocusManager.GetFocusedElement(this))); }
                    StepTab(1); await Task.Delay(300); trail.Add("tab=" + page);
                    for (int k = 0; k < 4; k++) { PadMove("down"); await Task.Delay(60); trail.Add(Name(Keyboard.FocusedElement ?? FocusManager.GetFocusedElement(this))); }
                    string xi; try { xi = XInputGetState(0, out _) == 0 ? "controller 0 connected" : "xinput ok, no controller in slot 0"; } catch (Exception ex) { xi = "xinput failed: " + ex.GetType().Name; }
                    File.WriteAllText(a[j + 1] + ".txt", string.Join(" -> ", trail) + Environment.NewLine + xi);
                }
                if (a.Contains("--photos-question"))
                {
                    try { await Achievements.EnsureLatest(null, default, false); File.WriteAllText(a[j + 1] + ".txt", $"offered={Achievements.PhotosOffered}"); }
                    catch (Exception ex) { File.WriteAllText(a[j + 1] + ".txt", ex.ToString()); }
                    RenderPage(); await Task.Delay(300);
                }
                if (a.Contains("--crash-window") && cur != null && config.LastCrash != null)
                {
                    ShowCrashWindow(config.LastCrash, cur);
                    await Task.Delay(400);
                    crashWindow.UpdateLayout();
                    var cw = (FrameworkElement)crashWindow.Content;
                    var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap((int)cw.ActualWidth, (int)cw.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                    rtb.Render(cw);
                    var enc = new System.Windows.Media.Imaging.PngBitmapEncoder(); enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(rtb));
                    using (var fs = File.Create(a[j + 1] + ".window.png")) enc.Save(fs);
                    crashWindow.Close();
                }
                if (a.Contains("--viewer") && cur != null) { var sh = Shots(cur); if (sh.Count > 0) OpenViewer(sh, 0); }
                var pq = Array.IndexOf(a, "--palette");
                if (pq >= 0 && pq + 1 < a.Length) OpenPalette(a[pq + 1]);
                for (int k = 0; k + 1 < a.Length; k++) if (a[k] == "--expand") { expanded.Add(a[k + 1]); try { await GitHub.Releases(a[k + 1]); } catch { } }
                if (page == "Discover") RenderPage();
                var su = Array.IndexOf(a, "--show-uninstall");
                if (su >= 0 && su + 2 < a.Length) _ = UninstallVersion(Store.Installed(a[su + 1]).FirstOrDefault(r => r.Tag == a[su + 2]));
                if (a.Contains("--splash-demo"))
                {
                    RunSplash();
                    await Task.Delay(1350);
                    SaveSnapshot(a[j + 1]);
                    Close();
                    return;
                }
                var fb = Array.IndexOf(a, "--fire-bench");
                if (fb >= 0 && fb + 1 < a.Length)
                {
                    // CPU use (all of Ember's threads, WPF's render thread included) while the cursor moves over the
                    // header for 10 s, then while idle for 10 s; written to the given file.
                    fire.Enabled = true;
                    forceAmbient = true; UpdateAmbient();
                    await Task.Delay(1500);
                    var me = System.Diagnostics.Process.GetCurrentProcess();
                    double Cpu() { me.Refresh(); return me.TotalProcessorTime.TotalMilliseconds; }
                    var sw = System.Diagnostics.Stopwatch.StartNew(); var c0 = Cpu();
                    int k = 0;
                    while (sw.Elapsed.TotalSeconds < 10)
                    {
                        fire.Move(new Point(160 + 300 + 280 * Math.Sin(k / 40.0), 150 - 50 * Math.Sin(k / 13.0)));
                        k++; await Task.Delay(16);
                    }
                    var hover = (Cpu() - c0) / sw.Elapsed.TotalMilliseconds * 100 / Environment.ProcessorCount;
                    fire.Leave();
                    await Task.Delay(3000);
                    sw.Restart(); c0 = Cpu();
                    await Task.Delay(10000);
                    var idle = (Cpu() - c0) / sw.Elapsed.TotalMilliseconds * 100 / Environment.ProcessorCount;
                    forceAmbient = false; UpdateAmbient();
                    await Task.Delay(20000);   // past .NET's warm-up recompiling
                    if (a.Contains("--no-timer")) timer.Stop();
                    sw.Restart(); c0 = Cpu();
                    await Task.Delay(15000);
                    var paused = (Cpu() - c0) / sw.Elapsed.TotalMilliseconds * 100 / Environment.ProcessorCount;
                    File.WriteAllText(a[fb + 1], $"hover {hover:0.00}%, idle focused {idle:0.00}%, idle unfocused/gaming {paused:0.00}% of the CPU (all {Environment.ProcessorCount} logical cores)");
                    Close();
                    return;
                }
                if (a.Contains("--fire-click"))
                {
                    // A quick click (released after 0.1 s), pictured 0.3 s later: the short minimum burn keeps it lit.
                    fire.Enabled = true;
                    await Task.Delay(800);
                    fire.Ignite(new Point(560, 170));
                    await Task.Delay(100);
                    fire.Leave();
                    await Task.Delay(300);
                    SaveSnapshot(a[j + 1]);
                    Close();
                    return;
                }
                if (a.Contains("--fire-demo"))
                {
                    // Drag a fake cursor across the header, then capture mid-flight.
                    fire.Enabled = true;
                    await Task.Delay(800);
                    for (int k = 0; k <= 60; k++)
                    {
                        fire.Move(new Point(120 + k * 9, 170 - 40 * Math.Sin(k / 9.0)));
                        await Task.Delay(16);
                    }
                    var hold = a.Contains("--fire-hold") ? 1200 : 120;
                    for (int k = 0; k < hold / 16; k++) { fire.Move(new Point(120 + 60 * 9, 170 - 40 * Math.Sin(60 / 9.0))); await Task.Delay(16); }
                    SaveSnapshot(a[j + 1]);
                    Close();
                    return;
                }
                await Task.Delay(2500);
                SaveSnapshot(a[j + 1]);
                Close();
                return;
            }
            StartDiscord();
            SetupTray();
            if (!LarpRunning()) { foreach (var r in Store.Installed().Where(r => r.Kind == "larp")) Catalog.ResumeLoaders(r.Dir); ResumeAllMods(); }
            _ = UpdateAchievements(false);
            _ = CrashRules.Refresh();
            RenderSelfUpdate();
            _ = CheckSelf(true);
            await LoadPortWatch();
            await AutoUpdate();
        }

        void SaveSnapshot(string file)
        {
            var root = (FrameworkElement)Content;
            var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap((int)root.ActualWidth, (int)root.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            var bg = new DrawingVisual();
            using (var dc = bg.RenderOpen()) dc.DrawRectangle((Brush)FindResource("Bg"), null, new Rect(0, 0, root.ActualWidth, root.ActualHeight));
            rtb.Render(bg);
            rtb.Render(root);
            var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
            enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(rtb));
            using var fs = File.Create(file);
            enc.Save(fs);
        }

        // ---------------- window chrome ----------------

        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

        void StyleWindow()
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            int dark = 1, round = 2, border = 0x0013130E;
            DwmSetWindowAttribute(hwnd, 20, ref dark, 4);
            DwmSetWindowAttribute(hwnd, 33, ref round, 4);
            DwmSetWindowAttribute(hwnd, 34, ref border, 4);
            ApplyAppearance();
        }

        [DllImport("dwmapi.dll")] static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref Margins m);
        struct Margins { public int Left, Right, Top, Bottom; }

        /// Windows 11's frosted backdrop behind the whole window (Acrylic or Mica), with the panels as tinted
        /// glass over it; "off" gives the solid look.
        /// The picture backdrop: the player's own picture, else Ember's smoke; darkened a little so text stays readable.
        Brush BackdropBrush()
        {
            try
            {
                var bmp = new System.Windows.Media.Imaging.BitmapImage();
                bmp.BeginInit();
                bmp.UriSource = !string.IsNullOrEmpty(config.BackdropImage) && File.Exists(config.BackdropImage)
                    ? new Uri(config.BackdropImage) : new Uri("pack://application:,,,/Assets/backdrop-smoke.png");
                bmp.DecodePixelWidth = 2560; bmp.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                bmp.EndInit(); bmp.Freeze();
                var g = new DrawingGroup();
                var rect = new Rect(0, 0, bmp.PixelWidth, bmp.PixelHeight);
                g.Children.Add(new ImageDrawing(bmp, rect));
                var brush = new DrawingBrush(g) { Stretch = Stretch.UniformToFill, AlignmentX = AlignmentX.Center, AlignmentY = AlignmentY.Center };
                brush.Freeze();
                return brush;
            }
            catch { return null; }
        }

        void ApplyAppearance()
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            bool picture = config.Backdrop == "image";
            bool glass = config.Backdrop != "off" && !picture && !snapshot && hwnd != IntPtr.Zero;
            try
            {
                var src = HwndSource.FromHwnd(hwnd);
                if (src?.CompositionTarget != null) src.CompositionTarget.BackgroundColor = glass ? Colors.Transparent : Color.FromRgb(8, 8, 12);
                var m = glass ? new Margins { Left = -1, Right = -1, Top = -1, Bottom = -1 } : new Margins();
                DwmExtendFrameIntoClientArea(hwnd, ref m);
                int type = !glass ? 1 : config.Backdrop == "mica" ? 2 : 3;   // DWMSBT_NONE / MAINWINDOW (Mica) / TRANSIENTWINDOW (Acrylic)
                if (DwmSetWindowAttribute(hwnd, 38, ref type, 4) != 0 && glass) glass = false; // older Windows: stay solid
            }
            catch { glass = false; }
            Brush B(string hex) { var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)); b.Freeze(); return b; }
            bool mica = config.Backdrop == "mica";
            if (picture && BackdropBrush() is { } pic)
            {   // A picture behind everything; the panels let it through like glass does.
                RootGrid.Background = pic;
                SidebarBorder.Background = B("#700A0A10");
                Application.Current.Resources["Card"] = B("#A0121219");
                Application.Current.Resources["StrokeSoft"] = B("#2A2A36");
                return;
            }
            RootGrid.Background = glass ? B(mica ? "#B807070A" : "#9407070A") : (Brush)FindResource("Bg");
            SidebarBorder.Background = glass ? B(mica ? "#900C0C12" : "#8C0C0C12") : B("#C40C0C12");
            Application.Current.Resources["Card"] = glass ? B("#A8131319") : B("#D8121219");
            Application.Current.Resources["StrokeSoft"] = glass ? B("#2A2A36") : B("#1A1A23");
        }

        void Downloads_Click(object s, RoutedEventArgs e) => ToggleDownloads();

        void Min_Click(object s, RoutedEventArgs e) => WindowState = WindowState.Minimized;
        void Max_Click(object s, RoutedEventArgs e) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        void Close_Click(object s, RoutedEventArgs e) => Close();

        void PlaceGlow()
        {
            var w = Hero.ActualWidth;
            Canvas.SetLeft(GlowA, w - 760);
            Canvas.SetLeft(GlowB, w - 480);
        }

        void AnimateGlow()
        {
            var ta = new TranslateTransform();
            var tb = new TranslateTransform();
            GlowA.RenderTransform = ta;
            GlowB.RenderTransform = tb;
            var ease = new SineEase { EasingMode = EasingMode.EaseInOut };
            ta.BeginAnimation(TranslateTransform.XProperty, Slow(new DoubleAnimation(-60, 50, TimeSpan.FromSeconds(11)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = ease }));
            tb.BeginAnimation(TranslateTransform.YProperty, Slow(new DoubleAnimation(-30, 40, TimeSpan.FromSeconds(8)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = ease }));
            GlowA.BeginAnimation(OpacityProperty, Slow(new DoubleAnimation(0.34, 0.5, TimeSpan.FromSeconds(6)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = ease }));
        }

        void ScalePlay(double to)
        {
            var a = new DoubleAnimation(to, TimeSpan.FromMilliseconds(160)) { EasingFunction = new QuadraticEase() };
            PlayScale.BeginAnimation(ScaleTransform.ScaleXProperty, a);
            PlayScale.BeginAnimation(ScaleTransform.ScaleYProperty, a);
        }

        void ToastMsg(string text, bool ok = true)
        {
            if (toastStack != null) { ShowToast(text, ok); return; }
            ToastText.Text = text;
            ToastDot.Fill = ok ? (Brush)FindResource("Good") : (Brush)FindResource("Accent");
            var a = new DoubleAnimationUsingKeyFrames();
            a.KeyFrames.Add(new EasingDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(180))));
            a.KeyFrames.Add(new EasingDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(ok ? 3000 : 6500))));
            a.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(ok ? 3400 : 6900))));
            Toast.BeginAnimation(OpacityProperty, a);
        }

        // ---------------- library sidebar ----------------

        void SaveConfig()
        {
            try { config.SelectedId = cur?.Id; config.Save(); } catch { }
        }

        string ForkName(string repo)
        {
            var pinned = Pinned.FirstOrDefault(p => string.Equals(p.repo, repo, StringComparison.OrdinalIgnoreCase));
            if (pinned.name != null) return pinned.name;
            var b = pw?.Builds.FirstOrDefault(x => string.Equals(x.Repo, repo, StringComparison.OrdinalIgnoreCase));
            return b?.Name ?? repo?.Split('/').Last() ?? "?";
        }

        double ForkScore(string repo) => pw?.Builds.FirstOrDefault(x => string.Equals(x.Repo, repo, StringComparison.OrdinalIgnoreCase))?.Score ?? -1;

        void RenderSide()
        {
            Side.Children.Clear();
            bool disc = page == "Discover";
            DiscoverItem.Background = disc ? new SolidColorBrush(Color.FromRgb(0x17, 0x17, 0x1F)) : Brushes.Transparent;
            DiscoverItem.BorderBrush = disc ? (Brush)FindResource("Stroke") : Brushes.Transparent;
            DiscoverBar.Visibility = disc ? Visibility.Visible : Visibility.Collapsed;
            bool srv = page == "Servers";
            ServersItem.Background = srv ? new SolidColorBrush(Color.FromRgb(0x17, 0x17, 0x1F)) : Brushes.Transparent;
            ServersItem.BorderBrush = srv ? (Brush)FindResource("Stroke") : Brushes.Transparent;
            ServersBar.Visibility = srv ? Visibility.Visible : Visibility.Collapsed;
            if (servers != null) ServersSub.Text = $"AmericasM · {Count(servers.Sum(s => s.Players), "player")}";
            if (pw != null) { int nb = NewBuildCount(); DiscoverSub.Text = $"{pw.Builds.Count(b => b.ForGpu)} {Gpu.Label} builds · " + (nb > 0 ? $"{nb} new" : $"updated {Ago(pw.Updated)}"); }
            UpdateJumpList();
            ProfileCount.Text = config.Profiles.Count.ToString();
            var forks = config.Profiles.Where(p => p.ForkId != null).GroupBy(p => p.ForkId.ToLowerInvariant())
                .OrderByDescending(g => ForkScore(g.First().ForkId)).ToList();
            foreach (var g in forks)
            {
                var repo = g.First().ForkId;
                Side.Children.Add(SideHeader(ForkName(repo), ForkScore(repo), () => ShowDiscover(repo)));
                foreach (var p in g.OrderByDescending(p => p.Tag)) Side.Children.Add(SideItem(p));
            }
            var programs = config.Profiles.Where(p => p.Kind == "custom").ToList();
            if (programs.Count > 0)
            {
                Side.Children.Add(SideHeader("Programs", -1, null));
                foreach (var p in programs) Side.Children.Add(SideItem(p));
            }
            if (config.Profiles.Count == 0)
                Side.Children.Add(new TextBlock { Text = "Nothing installed yet.\nOpen Discover to install a build.", FontSize = 12.5, Foreground = (Brush)FindResource("Muted"), Margin = new Thickness(6, 6, 0, 0), TextWrapping = TextWrapping.Wrap });
        }

        FrameworkElement SideHeader(string name, double score, Action open)
        {
            var g = new Grid { Margin = new Thickness(6, 14, 4, 6) };
            var t = new TextBlock { Text = name.ToUpperInvariant(), Style = (Style)FindResource("Caption"), FontSize = 11, VerticalAlignment = VerticalAlignment.Center };
            g.Children.Add(t);
            if (score >= 0) g.Children.Add(new TextBlock { Text = $"{score:0.0}%", Style = (Style)FindResource("Caption"), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center });
            if (open != null)
            {
                g.Cursor = Cursors.Hand;
                g.Background = Brushes.Transparent;
                g.ToolTip = "Versions of this fork";
                g.MouseLeftButtonUp += (s, e) => open();
                g.MouseEnter += (s, e) => t.Foreground = (Brush)FindResource("Text");
                g.MouseLeave += (s, e) => t.Foreground = (Brush)FindResource("Faint");
            }
            return g;
        }

        FrameworkElement SideItem(Profile p)
        {
            bool sel = p == cur && !NoBuildPage;
            var accent = (Color)ColorConverter.ConvertFromString(p.Accent ?? "#FF2E63");
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.Children.Add(ArtBadge(p, accent, p == running && Busy));
            var text = new StackPanel { Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(new TextBlock { Text = p.Name, FontSize = 13.5, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
            var sub = p.Kind == "larp" ? $"{IOPath.GetFileName(p.Exe)} · Series {p.Console.ToUpperInvariant()}" : p.Kind == "exe" ? IOPath.GetFileName(p.Exe) : "Program";
            bool live = p == running && Busy;
            text.Children.Add(new TextBlock { Text = live ? "● Playing" : sub, FontSize = 11.5, Foreground = live ? (Brush)FindResource("Good") : (Brush)FindResource("Muted"), FontWeight = live ? FontWeights.SemiBold : FontWeights.Normal, Margin = new Thickness(0, 2, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis });
            Grid.SetColumn(text, 1);
            g.Children.Add(text);
            var bd = new Border
            {
                CornerRadius = new CornerRadius(12), Padding = new Thickness(12, 9, 12, 9), Margin = new Thickness(0, 0, 0, 5), Cursor = Cursors.Hand,
                Background = sel ? new SolidColorBrush(Color.FromRgb(0x17, 0x17, 0x1F)) : Brushes.Transparent,
                BorderBrush = sel ? (Brush)FindResource("Stroke") : Brushes.Transparent, BorderThickness = new Thickness(1), Child = g,
            };
            var wrap = new Grid();
            wrap.Children.Add(bd);
            if (sel) wrap.Children.Add(new Border { Width = 3, CornerRadius = new CornerRadius(2), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 11, 0, 16), Background = (Brush)FindResource("AccentGrad") });
            bd.MouseEnter += (s, e) => { if (p != cur) bd.Background = new SolidColorBrush(Color.FromRgb(0x14, 0x14, 0x1C)); };
            bd.MouseLeave += (s, e) => { if (p != cur) bd.Background = Brushes.Transparent; };
            bd.MouseLeftButtonUp += (s, e) =>
            {
                LeaveDiscover();
                Select(p);
            };
            if (!snapshot) AttachBuildMenu(bd, p);
            return wrap;
        }

        void Select(Profile p)
        {
            cur = p;
            config.SelectedId = p?.Id;
            RenderSide();
            Render();
        }


        void NewCustom_Click(object s, RoutedEventArgs e)
        {
            var dlg = new Microsoft.Win32.OpenFileDialog { Title = "Pick a program to launch", Filter = "Programs (*.exe;*.bat;*.cmd)|*.exe;*.bat;*.cmd|All files|*.*" };
            if (dlg.ShowDialog(this) != true) return;
            var p = new Profile { Kind = "custom", Name = IOPath.GetFileNameWithoutExtension(dlg.FileName), Exe = dlg.FileName, Accent = Accents[config.Profiles.Count % Accents.Length] };
            config.Profiles.Add(p);
            SaveConfig();
            Select(p);
            NavProfile.IsChecked = true;
            ToastMsg("Program profile added");
        }

        // ---------------- rendering ----------------

        RunnerPaths Paths => cur != null && cur.Kind == "larp" ? RunnerPaths.For(cur.RunnerDir) : null;
        InstallRecord Rec => cur != null && (cur.Kind == "larp" || cur.Kind == "exe") ? InstallRecord.Load(cur.RunnerDir) : null;

        void Render()
        {
            RenderHero();
            RenderPage();
            UpdatePlayState();   // also refreshes Discord
        }

        static string PageName(RadioButton rb) => rb.Tag as string ?? rb.Content as string ?? "";

        void Nav_Checked(object s, RoutedEventArgs e)
        {
            if (!IsLoaded) return;
            page = PageName((RadioButton)s);
            SearchBox.Text = "";
            PlaySound("tick");
            RenderPage();
        }

        void Search_Changed(object s, TextChangedEventArgs e)
        {
            SearchHint.Visibility = SearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            if (page == "Graphics" || page == "Runner" || page == "Discover" || page == "Servers" || page == "Settings") RenderPage();
        }

        void RenderHero()
        {
            Chips.Children.Clear();
            Dispatcher.BeginInvoke(new Action(CascadeChips), DispatcherPriority.Loaded);
            ApplyPalette();
            UpdateHeroArt();
            PlayArea.Visibility = NoBuildPage ? Visibility.Collapsed : Visibility.Visible;
            if (page == "Discover") { RenderDiscoverHero(); return; }
            if (page == "Servers") { RenderServersHero(); return; }
            if (page == "Settings")
            {
                HeroTitle.Text = "Settings";
                HeroSub.Text = "Ember, achievements, a check of this PC, updates and credits. Search finds a setting on any tab.";
                StatusText.Text = "EMBER";
                StatusDot.Fill = (Brush)FindResource("Accent");
                AddChip("Discord", DiscordState().text, discord.Connected && discord.Status == "Connected");
                AddChip("Game folder", string.IsNullOrEmpty(config.GameDir) ? "not set" : config.GameDir);
                return;
            }
            if (cur == null)
            {
                HeroTitle.Text = "Ember";
                HeroSub.Text = $"Open Discover to install an {Gpu.Label} build, or add any program.";
                UpdatePlayState();
                return;
            }
            if (cur.ForkId != null) StyleHeroTitle(ForkName(cur.ForkId), cur.Name); else HeroTitle.Text = cur.Name;
            if (cur.Kind == "larp")
            {
                var p = Paths;
                HeroSub.Text = $"{IOPath.GetFileName(cur.Exe)}  ·  Xbox Series {cur.Console.ToUpperInvariant()}  ·  {(string.IsNullOrEmpty(config.GameDir) ? "no game folder set" : config.GameDir)}";
                var o = p.ReadOptions();
                var st = IniDoc.Load(p.SettingsIni);
                string O(string k) => o.TryGetValue(k, out var v) ? v : "default";
                AddChip("Build", "…");
                var chip = (Border)Chips.Children[0];
                var exe = cur.Exe; var rdir = cur.RunnerDir;
                Task.Run(() => BuildInfo.Label(exe, rdir)).ContinueWith(t => SetChip(chip, "Build", t.Result), TaskScheduler.FromCurrentSynchronizationContext());
                AddChip("HDR", O("hdr") == "on" ? "On" : "Off", O("hdr") == "on");
                var fg = st.Get("frame_generation", "default");
                AddChip("Frame gen", fg == "off" || fg == "default" ? "Off" : fg, fg != "off" && fg != "default");
                AddChip("Upscaler", $"{st.Get("upscaler", "default")} {st.Get("upscaler_mode", "")}".Trim());
                AddChip("Lanes", O("wave_lanes"));
                AddChip("Pipeline wait", O("pipeline_wait"));
                var played = config.Sessions.Where(x => x.ProfileId == cur.Id).Sum(x => x.Seconds);
                if (played > 0) AddChip("Played", Dur(played));
                var lastRun = config.Sessions.Where(x => cur.ForkId != null ? string.Equals(x.ForkId, cur.ForkId, StringComparison.OrdinalIgnoreCase) : x.ProfileId == cur.Id).OrderByDescending(x => x.Start).FirstOrDefault();
                if (lastRun != null) AddChip("Last played", Ago(lastRun.Start.AddSeconds(lastRun.Seconds)));
            }
            else
            {
                HeroSub.Text = cur.Exe;
                AddChip("Type", cur.Kind == "exe" ? "Fork program" : "Program");
                var startScript = cur.Kind == "exe" && cur.ExtraArgs == "run \"{game}\" --execute" ? Launch.StartScript(cur.Exe) : null;
                if (startScript != null) AddChip("Starts with", IOPath.GetFileName(startScript));
                else if (ExeEngine.Of(cur) == "larp") AddChip("Engine", "larp");
                else if (!string.IsNullOrWhiteSpace(cur.ExtraArgs)) AddChip("Args", cur.ExtraArgs.Length > 44 ? cur.ExtraArgs.Substring(0, 44) + "…" : cur.ExtraArgs);
            }
            if (!string.IsNullOrWhiteSpace(cur.ExtraEnv)) AddChip("Env", $"{cur.ExtraEnv.Split('\n').Count(l => l.Contains('='))} extra");
            UpdatePlayState();
        }

        void AddChip(string label, string value, bool hot = false)
        {
            var b = new Border
            {
                CornerRadius = new CornerRadius(9),
                Background = new SolidColorBrush(hot ? Color.FromArgb(0x30, 0xFF, 0x2E, 0x63) : Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF)),
                BorderBrush = new SolidColorBrush(hot ? Color.FromArgb(0x66, 0xFF, 0x6B, 0x8E) : Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF)),
                BorderThickness = new Thickness(1), Padding = new Thickness(9, 5, 9, 5), Margin = new Thickness(0, 0, 6, 7),
            };
            SetChip(b, label, value);
            Chips.Children.Add(b);
        }

        void SetChip(Border b, string label, string value)
        {
            var tb = new TextBlock { FontSize = 11.5 };
            tb.Inlines.Add(new System.Windows.Documents.Run(label + "  ") { Foreground = new SolidColorBrush(Color.FromRgb(0x9A, 0x9A, 0xB0)) });
            tb.Inlines.Add(new System.Windows.Documents.Run(value) { Foreground = Brushes.White, FontWeight = FontWeights.SemiBold });
            b.Child = tb;
        }

        string lastPageKey;

        string lastRenderedPage;

        void RenderPage()
        {
            if (lastRenderedPage == "Discover" && page != "Discover") MarkBuildsSeen();
            lastRenderedPage = page;
            var key = page + "|" + cur?.Id;
            if (key != lastPageKey && !snapshot && !ReducedMotion)
            {
                lastPageKey = key;
                Dispatcher.BeginInvoke(new Action(Stagger), DispatcherPriority.Loaded);
            }
            Page.Children.Clear();
            bool log = page == "Log";
            LogPage.Visibility = log ? Visibility.Visible : Visibility.Collapsed;
            PageScroll.Visibility = log ? Visibility.Collapsed : Visibility.Visible;
            SearchWrap.Visibility = page == "Graphics" || page == "Runner" || page == "Discover" || page == "Servers" || page == "Mods" || page == "Settings" ? Visibility.Visible : Visibility.Hidden;
            DiscoverBarTop.Visibility = Visibility.Collapsed;
            SearchHint.Text = page == "Discover" ? "Search builds  ·  Ctrl+K" : page == "Servers" ? "Search servers  ·  Ctrl+K" : page == "Mods" ? "Search mods  ·  Ctrl+K" : "Search settings  ·  Ctrl+K";
            NavPills.Visibility = NoBuildPage ? Visibility.Collapsed : Visibility.Visible;
            Dispatcher.BeginInvoke(new Action(() => MoveGlider(false)), DispatcherPriority.Loaded);
            if (page == "Discover") { RenderDiscover(); return; }
            if (page == "Servers") { RenderServers(); return; }
            if (page == "Settings") { RenderSettings(); return; }
            if (cur == null) { Page.Children.Add(EmptyArt("Nothing here yet", $"Pick a build in the library, or find one on Discover: every {Gpu.Label} build PortWatch tracks, ready to install.", "Open Discover", () => Discover_Click(null, null))); return; }
            switch (page)
            {
                case "Builds": RenderBuilds(); WhatsNewCards(); break;
                case "Gallery": RenderGallery(); break;
                case "Achievements": RenderAchievements(); break;
                case "Graphics": RenderGraphics(); break;
                case "Runner": RenderRunner(); break;
                case "Profile": RenderProfile(); break;
                case "Saves": RenderSaves(); break;
                case "Mods": RenderMods(); break;
                case "Stats": RenderStats(); break;
                case "Log": LoadLog(true); break;
            }
        }

        // ---------------- builders ----------------

        Border Card(string title, string sub, UIElement body, UIElement action = null)
        {
            var head = new Grid { Margin = new Thickness(0, 0, 0, body == null ? 0 : 14) };
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var left = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            // Title: an ember bar, then the title in Bebas, like a game menu's section header.
            var tr = new StackPanel { Orientation = Orientation.Horizontal };
            tr.Children.Add(new Border { Width = 4, Height = 20, CornerRadius = new CornerRadius(2), Background = (Brush)FindResource("AccentGrad"), Margin = new Thickness(0, 0, 10, 2), VerticalAlignment = VerticalAlignment.Center });
            tr.Children.Add(new TextBlock { Text = title, FontSize = 26, FontFamily = (FontFamily)FindResource("TitleFont"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 2, 0, -2) });
            left.Children.Add(tr);
            if (!string.IsNullOrEmpty(sub)) left.Children.Add(new TextBlock { Text = sub, FontSize = 12.5, Foreground = (Brush)FindResource("Muted"), Margin = new Thickness(14, 4, 12, 0), TextWrapping = TextWrapping.Wrap });
            head.Children.Add(left);
            if (action is FrameworkElement fe) { fe.VerticalAlignment = VerticalAlignment.Center; Grid.SetColumn(fe, 1); head.Children.Add(fe); }
            var stack = new StackPanel();
            stack.Children.Add(head);
            if (body != null)
            {
                // A hairline under the header that fades out to the right.
                var line = new LinearGradientBrush(Color.FromArgb(0x70, 0xFF, 0x5A, 0x6E), Color.FromArgb(0, 0xFF, 0xFF, 0xFF), 0);
                line.GradientStops.Insert(1, new GradientStop(Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF), 0.35));
                stack.Children.Add(new Border { Height = 1, Background = line, Margin = new Thickness(0, -2, 0, 16) });
                stack.Children.Add(body);
            }
            var card = new Border
            {
                CornerRadius = new CornerRadius(16),
                BorderThickness = new Thickness(1), Padding = new Thickness(22, 18, 22, 18), Margin = new Thickness(0, 0, 0, 14), Child = stack,
            };
            Glass(card);
            HoverGlow(card);
            return card;
        }

        /// Cards warm up under the cursor: the border eases from ash to ember.
        void HoverGlow(Border card)
        {
            HoverLift(card);
            // A glass edge: catches light along the top, fades towards the bottom; warms to ember on hover.
            var restTop = Color.FromArgb(0x3A, 0xFF, 0xFF, 0xFF);
            var restBottom = ((SolidColorBrush)FindResource("StrokeSoft")).Color;
            var hotTop = Color.FromArgb(0xA0, 0xFF, 0x8A, 0x4A);
            var hotBottom = Color.FromArgb(0x50, 0xFF, 0x5A, 0x36);
            var brush = new LinearGradientBrush(restTop, restBottom, new Point(0, 0), new Point(0, 1));
            brush.GradientStops[1].Offset = 0.45;
            card.BorderBrush = brush;
            card.MouseEnter += (s, e) => { brush.GradientStops[0].BeginAnimation(GradientStop.ColorProperty, new ColorAnimation(hotTop, TimeSpan.FromMilliseconds(180))); brush.GradientStops[1].BeginAnimation(GradientStop.ColorProperty, new ColorAnimation(hotBottom, TimeSpan.FromMilliseconds(180))); };
            card.MouseLeave += (s, e) => { brush.GradientStops[0].BeginAnimation(GradientStop.ColorProperty, new ColorAnimation(restTop, TimeSpan.FromMilliseconds(320))); brush.GradientStops[1].BeginAnimation(GradientStop.ColorProperty, new ColorAnimation(restBottom, TimeSpan.FromMilliseconds(320))); };
        }

        UIElement Empty(string title, string text) => EmptyArt(title, text);

        Border Banner(string text, string hex = "#FF8A2B", UIElement action = null)
        {
            var c = (Color)ColorConverter.ConvertFromString(hex);
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.Children.Add(new TextBlock { Text = text, FontSize = 12.5, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Foreground = new SolidColorBrush(Color.FromRgb((byte)Math.Min(255, c.R + 40), (byte)Math.Min(255, c.G + 60), (byte)Math.Min(255, c.B + 80))) });
            if (action is FrameworkElement fe) { Grid.SetColumn(fe, 1); fe.Margin = new Thickness(12, 0, 0, 0); g.Children.Add(fe); }
            return new Border
            {
                CornerRadius = new CornerRadius(12), Padding = new Thickness(16, 11, 16, 11), Margin = new Thickness(0, 0, 0, 14),
                Background = new SolidColorBrush(Color.FromArgb(0x22, c.R, c.G, c.B)), BorderBrush = new SolidColorBrush(Color.FromArgb(0x55, c.R, c.G, c.B)), BorderThickness = new Thickness(1),
                Child = g,
            };
        }

        FrameworkElement Row(string title, string desc, FrameworkElement control, string key = null)
        {
            var g = new Grid { MinHeight = 56 };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var left = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 8, 24, 8) };
            var t = new TextBlock { FontSize = 13.5, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
            t.Inlines.Add(new System.Windows.Documents.Run(title));
            if (key != null) t.Inlines.Add(new System.Windows.Documents.Run("   " + key) { FontSize = 11, FontWeight = FontWeights.Normal, Foreground = (Brush)FindResource("Faint"), FontFamily = (FontFamily)FindResource("MonoFont") });
            left.Children.Add(t);
            if (!string.IsNullOrWhiteSpace(desc))
            {
                var shortDesc = desc.Length > 200 ? desc.Substring(0, 200).TrimEnd() + "…" : desc;
                left.Children.Add(new TextBlock { Text = shortDesc, FontSize = 12, Foreground = (Brush)FindResource("Muted"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0), ToolTip = desc.Length > 200 ? desc : null });
            }
            g.Children.Add(left);
            control.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(control, 1);
            g.Children.Add(control);
            return new Border { BorderBrush = (Brush)FindResource("StrokeSoft"), BorderThickness = new Thickness(0, 0, 0, 1), Child = g };
        }

        ComboBox Combo(IEnumerable<string> values, string current, bool editable, Action<string> commit, double width = 230)
        {
            var list = values.ToList();
            if (!string.IsNullOrEmpty(current) && !list.Contains(current, StringComparer.OrdinalIgnoreCase)) list.Insert(0, current);
            var cb = new ComboBox { Width = width, IsEditable = editable, ItemsSource = list };
            var match = list.FirstOrDefault(v => string.Equals(v, current, StringComparison.OrdinalIgnoreCase));
            if (editable) cb.Text = current ?? ""; else cb.SelectedItem = match;
            string last = current;
            void Fire(string v)
            {
                v = (v ?? "").Trim();
                if (v.Length == 0 || string.Equals(v, last, StringComparison.Ordinal)) return;
                last = v;
                commit(v);
            }
            cb.SelectionChanged += (s, e) => { if (cb.SelectedItem is string v) Fire(v); };
            if (editable)
            {
                cb.LostKeyboardFocus += (s, e) => { if (!cb.IsKeyboardFocusWithin) Fire(cb.Text); };
                cb.KeyDown += (s, e) => { if (e.Key == Key.Enter) Fire(cb.Text); };
            }
            return cb;
        }

        Border Pill(string text, string hex, string tip = null)
        {
            var c = (Color)ColorConverter.ConvertFromString(hex);
            return new Border
            {
                CornerRadius = new CornerRadius(6), Padding = new Thickness(7, 2, 7, 2), Margin = new Thickness(0, 0, 6, 0),
                Background = new SolidColorBrush(Color.FromArgb(0x24, c.R, c.G, c.B)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(0x55, c.R, c.G, c.B)), BorderThickness = new Thickness(1),
                ToolTip = tip, VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock { Text = text, FontSize = 10.5, FontWeight = FontWeights.Bold, Foreground = new SolidColorBrush(c) },
            };
        }

        (Grid bar, ScaleTransform scale) Bar(double frac, Brush fill, double height = 6)
        {
            var g = new Grid { Height = height };
            g.Children.Add(new Border { CornerRadius = new CornerRadius(height / 2), Background = new SolidColorBrush(Color.FromRgb(0x1E, 0x1E, 0x29)) });
            var scale = new ScaleTransform(Math.Clamp(frac, 0, 1), 1);
            g.Children.Add(new Border { CornerRadius = new CornerRadius(height / 2), Background = fill, RenderTransform = scale });
            return (g, scale);
        }

        Button Btn(string text, Action click, bool accent = false, Thickness? margin = null)
        {
            var b = new Button { Content = text, Margin = margin ?? new Thickness(8, 0, 0, 0) };
            if (accent) b.Style = (Style)FindResource("AccentButton");
            b.Click += (s, e) => click();
            return b;
        }

        void OpenUrl(string url)
        {
            try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
            catch (Exception ex) { ToastMsg(ex.Message, false); }
        }

        static bool IsRepo(string repo) => !string.IsNullOrEmpty(repo) && System.Text.RegularExpressions.Regex.IsMatch(repo, @"^[\w\.\-]+/[\w\.\-]+$");

        static string Ago(DateTime t)
        {
            var d = DateTime.Now - t;
            if (d.TotalSeconds < 60) return "just now";
            if (d.TotalMinutes < 60) return $"{(int)d.TotalMinutes} min ago";
            if (d.TotalHours < 24) return $"{(int)d.TotalHours} h ago";
            if (d.TotalDays < 30) return $"{(int)d.TotalDays} d ago";
            return t.ToString("MMM d, yyyy");
        }

        bool Matches(params string[] parts)
        {
            var q = SearchBox.Text.Trim();
            if (q.Length == 0) return true;
            return parts.Any(p => p != null && p.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0);
        }

        bool Busy => proc != null && !proc.HasExited;

        bool LarpRunning()
        {
            if (Busy) return true;
            try { return Process.GetProcessesByName("larp").Length > 0; } catch { return false; }
        }

        // ---------------- Builds ----------------

        void RenderBuilds()
        {
            CrashCard();
            NvidiaOnlyBanner();
            if (cur.Kind == "custom")
            {
                var path = new TextBox { Text = cur.Exe, Width = 520 };
                path.LostKeyboardFocus += (s, e) => { cur.Exe = path.Text.Trim(); SaveConfig(); RenderHero(); };
                var sp = new StackPanel { Orientation = Orientation.Horizontal };
                sp.Children.Add(path);
                sp.Children.Add(Btn("Browse…", () =>
                {
                    var dlg = new Microsoft.Win32.OpenFileDialog { Filter = "Programs|*.exe;*.bat;*.cmd|All files|*.*" };
                    if (dlg.ShowDialog(this) == true) { cur.Exe = dlg.FileName; SaveConfig(); Render(); }
                }));
                Page.Children.Add(Card("Program", "What Play starts. Arguments, working folder and environment are on the Profile tab.", sp));
                return;
            }

            var rec = Rec;
            NewerBanner();
            if (cur.Kind == "exe")
            {
                var body = new StackPanel();
                body.Children.Add(Row(IOPath.GetFileName(cur.Exe), $"{rec?.Source} · {rec?.Asset ?? "built from source"} · installed {rec?.InstalledAt:MMM d, HH:mm}", Pill("OFFICIAL", "#2EC5FF")));
                var exeActions = new StackPanel { Orientation = Orientation.Horizontal };
                exeActions.Children.Add(Btn("Open folder", () => OpenFolder(IOPath.GetDirectoryName(cur.Exe)), margin: new Thickness(0)));
                exeActions.Children.Add(UninstallButton());
                Page.Children.Add(Card("Program", $"{cur.ForkId} {cur.Tag}. Its launch arguments are on the Profile tab.", body, exeActions));
                return;
            }

            var p = Paths;
            var bin = p.Bin;
            var official = rec?.ExePath;
            var exes = Directory.Exists(bin)
                ? Directory.GetFiles(bin, "larp*.exe").OrderByDescending(f => string.Equals(f, official, StringComparison.OrdinalIgnoreCase)).ThenByDescending(File.GetLastWriteTime).ToList()
                : new List<string>();
            var list = new StackPanel();
            var actions = new StackPanel { Orientation = Orientation.Horizontal };
            actions.Children.Add(Btn("Add custom build…", () => ImportBuild(bin), margin: new Thickness(0)));
            actions.Children.Add(Btn("Open bin folder", () => OpenFolder(bin)));
            actions.Children.Add(UninstallButton());

            foreach (var exe in exes)
            {
                bool active = string.Equals(exe, cur.Exe, StringComparison.OrdinalIgnoreCase);
                bool isOfficial = string.Equals(exe, official, StringComparison.OrdinalIgnoreCase);
                var row = new Grid { MinHeight = 64 };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var icon = new Border { Width = 40, Height = 40, CornerRadius = new CornerRadius(11), Background = active ? (Brush)FindResource("AccentGrad") : new SolidColorBrush(Color.FromRgb(0x1C, 0x1C, 0x26)), VerticalAlignment = VerticalAlignment.Center };
                icon.Child = new TextBlock { Text = "◆", FontSize = 15, Foreground = active ? Brushes.White : (Brush)FindResource("Muted"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                row.Children.Add(icon);
                var mid = new StackPanel { Margin = new Thickness(14, 10, 14, 10), VerticalAlignment = VerticalAlignment.Center };
                var title = new TextBlock { FontSize = 14, FontWeight = FontWeights.SemiBold, Text = "…", VerticalAlignment = VerticalAlignment.Center };
                var titleRow = new StackPanel { Orientation = Orientation.Horizontal };
                titleRow.Children.Add(title);
                var badge = isOfficial
                    ? Pill("OFFICIAL", "#2EC5FF", $"Downloaded from {cur.ForkId} {cur.Tag}. Updating means installing a newer version beside this one.")
                    : Pill("CUSTOM", "#B84DFF", "Your own build: Ember never updates or replaces it.");
                badge.Margin = new Thickness(10, 0, 0, 0);
                titleRow.Children.Add(badge);
                var ready = BuildCache.Ready(p, exe);
                var cacheBadge = ready ? Pill("SHADERS READY", "#3DDC97", "This build has its own shader and pipeline cache: it starts without a long build.")
                                       : Pill("FIRST START BUILDS SHADERS", "#8E8EA3", "This build has no shader cache yet: its first start builds one (the screen can stay dark for a while). After that it starts quickly.");
                cacheBadge.Margin = new Thickness(6, 0, 0, 0);
                titleRow.Children.Add(cacheBadge);
                var fi = new FileInfo(exe);
                var meta = new TextBlock { FontSize = 12, Foreground = (Brush)FindResource("Muted"), Margin = new Thickness(0, 3, 0, 0), Text = $"{fi.Name}  ·  {fi.Length / 1048576.0:0.0} MB  ·  {fi.LastWriteTime:MMM d, HH:mm}" };
                mid.Children.Add(titleRow); mid.Children.Add(meta);
                Grid.SetColumn(mid, 1);
                row.Children.Add(mid);
                var rdir2 = cur.RunnerDir;
                Task.Run(() => (label: BuildInfo.Label(exe, rdir2), info: BuildInfo.Read(exe))).ContinueWith(t => { title.Text = t.Result.label; meta.Text += $"  ·  {t.Result.info.Hash}"; }, TaskScheduler.FromCurrentSynchronizationContext());

                FrameworkElement right;
                if (active)
                    right = new Border
                    {
                        CornerRadius = new CornerRadius(8), Padding = new Thickness(12, 5, 12, 5), Background = new SolidColorBrush(Color.FromArgb(0x26, 0x3D, 0xDC, 0x97)),
                        Child = new TextBlock { Text = "ACTIVE", FontSize = 11, FontWeight = FontWeights.Bold, Foreground = (Brush)FindResource("Good") },
                    };
                else
                {
                    var target = exe;
                    right = Btn("Use this build", () =>
                    {
                        if (Busy) { ToastMsg("Stop the game first", false); return; }
                        cur.Exe = target; SaveConfig(); RenderSide(); Render(); ToastMsg($"Play now starts {IOPath.GetFileName(target)}");
                    }, margin: new Thickness(0));
                }
                right.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetColumn(right, 2);
                row.Children.Add(right);
                list.Children.Add(new Border { BorderBrush = (Brush)FindResource("StrokeSoft"), BorderThickness = new Thickness(0, 0, 0, 1), Child = row });
            }
            if (exes.Count == 0) list.Children.Add(new TextBlock { Text = "No larp*.exe in " + bin, Foreground = (Brush)FindResource("Muted") });
            Page.Children.Add(Card("Builds", "The official build of this version and any custom builds you add. Play runs the active one directly.", list, actions));
            SessionsCard();
        }

        /// In AMD mode, on a build made for NVIDIA cards only: what to expect, and its AMD fork.
        void NvidiaOnlyBanner()
        {
            if (Gpu.Nvidia || cur?.ForkId == null || !Gpu.NvidiaOnly(cur.ForkId)) return;
            var alt = Gpu.AmdForkOf(cur.ForkId);
            var altProfile = alt == null ? null : config.Profiles.Where(x => string.Equals(x.ForkId, alt, StringComparison.OrdinalIgnoreCase)).OrderByDescending(x => x.Tag).FirstOrDefault();
            Page.Children.Add(Banner($"{ForkName(cur.ForkId)} is made for NVIDIA cards. On your AMD card it may crash once the world starts drawing: the graphics card stops responding."
                + (alt != null ? $" {ForkName(alt)} is its fork for AMD cards." : ""), "#FFB040",
                alt == null ? null : altProfile != null ? Btn($"Open {ForkName(alt)}", () => Select(altProfile), accent: true) : Btn($"Get {ForkName(alt)}", () => ShowDiscover(alt), accent: true)));
        }

        /// A newer release of the selected fork than any installed one.
        void NewerBanner()
        {
            if (cur?.ForkId == null) return;
            var rels = GitHub.Cached(cur.ForkId);
            var newest = rels?.FirstOrDefault(r => !r.Pre && r.Pick() != null);
            if (newest == null || Store.IsInstalled(cur.ForkId, newest.Tag)) return;
            var installedNewest = Store.Installed(cur.ForkId).Select(r => rels.FirstOrDefault(x => x.Tag == r.Tag)?.Published ?? DateTime.MinValue).DefaultIfEmpty().Max();
            if (newest.Published <= installedNewest) return;
            var repo = cur.ForkId;
            Page.Children.Add(Banner($"{newest.Tag} of {ForkName(repo)} is out. It installs beside this version; your custom builds, saves and settings stay.", "#2EC5FF",
                Btn($"Install {newest.Tag}", async () => await InstallFork(repo, newest), accent: true)));
        }

        void ImportBuild(string bin)
        {
            var dlg = new Microsoft.Win32.OpenFileDialog { Title = "Pick a larp.exe build of your own to add to this version", Filter = "larp build (*.exe)|*.exe" };
            if (dlg.ShowDialog(this) != true) return;
            var info = BuildInfo.Read(dlg.FileName);
            var label = info.Version != "unknown build" ? info.Version.Replace("amd-", "") : (info.Hash ?? "custom").ToLowerInvariant();
            var dest = IOPath.Combine(bin, $"larp.{label}.exe");
            if (string.Equals(dest, Rec?.ExePath, StringComparison.OrdinalIgnoreCase) || (File.Exists(dest) && BuildInfo.Read(dest).Hash != info.Hash))
                dest = IOPath.Combine(bin, $"larp.{label}-{(info.Hash ?? "x").ToLowerInvariant()}.exe");
            File.Copy(dlg.FileName, dest, true);
            RenderPage();
            ToastMsg($"Added as {IOPath.GetFileName(dest)}");
        }

        // ---------------- Graphics (settings.ini) ----------------

        void RenderGraphics()
        {
            var engine = ExeEngine.Of(cur);
            if (cur.Kind != "larp" && engine == null) { Page.Children.Add(Empty("Graphics", "This fork keeps its own settings (in the game or its own files); Ember edits the settings.ini of builds it knows.")); return; }
            var p = cur.Kind == "larp" ? Paths : ExeEngine.Paths(cur);
            var menuKey = engine == "script" ? "F1" : "F10";
            var doc = IniDoc.Load(p.SettingsIni);
            if (doc.Entries.Count == 0) { Page.Children.Add(Empty("No settings.ini yet", $"Start the game once from Ember; it writes {p.SettingsIni}. All versions of this fork share it.")); return; }
            if (Busy && running == cur) Page.Children.Add(Banner($"The game is running. Its {menuKey} menu writes this file too, so a change here may be overwritten — change it in {menuKey} or after closing."));
            else Page.Children.Add(Banner($"The same settings as the in-game {menuKey} menu, shared by every version of this fork."));
            if (string.IsNullOrEmpty(SearchBox.Text)) Page.Children.Add(PresetsCard(doc));

            FrameworkElement EntryRow(IniEntry e) => Row(e.Title, e.Description,
                Combo(e.Values, e.Value, e.FreeForm, v => { doc.Set(e.Key, v); ToastMsg($"{e.Title}: {v}"); RenderHero(); }), e.Key);

            var featured = new StackPanel();
            foreach (var k in FeaturedSettings.Where(k => !VendorHidden(k)))
            {
                var e = doc.Entries.FirstOrDefault(x => x.Key == k);
                if (e != null && Matches(e.Key, e.Title, e.Description)) featured.Children.Add(EntryRow(e));
            }
            if (featured.Children.Count > 0) Page.Children.Add(Card("Essentials", "Shared by every version of this fork. Saved to settings.ini as you change them.", featured));

            foreach (var group in doc.Entries.Where(e => !FeaturedSettings.Contains(e.Key) && !VendorHidden(e.Key)).GroupBy(e => e.Section))
            {
                var sp = new StackPanel();
                foreach (var e in group.Where(e => Matches(e.Key, e.Title, e.Description))) sp.Children.Add(EntryRow(e));
                if (sp.Children.Count == 0) continue;
                var name = string.IsNullOrEmpty(group.Key) ? "General" : IniDoc.Pretty(group.Key);
                Page.Children.Add(Card(name, group.Key == "untested" ? "Settings larp passes to the game whose effect has not been confirmed." : null, sp));
            }
        }

        // ---------------- Runner (options.ini) ----------------

        void RenderRunner()
        {
            if (cur.Kind == "exe" && ExeEngine.Of(cur) != null) { RenderExeRunner(); return; }
            if (cur.Kind != "larp") { Page.Children.Add(Empty("Runner", "Only larp packages have options.ini. For this fork, use launch arguments and environment on the Profile tab.")); return; }
            var p = Paths;
            var defaults = p.OptionDefaults();
            var doc = IniDoc.Load(p.OptionsIni);
            var opts = p.ReadOptions();
            if (defaults.Count == 0) { Page.Children.Add(Empty("Runner options", "This version's bin\\launch.ps1 could not be read, so its options are unknown.")); return; }
            Page.Children.Add(Banner("Changes apply at the next launch. A newly installed version starts with these options carried over."));
            if (opts.TryGetValue("hdr", out var hdrOn) && hdrOn == "on" && !BuildInfo.HdrOutput(cur.Exe))
                Page.Children.Add(Banner($"HDR is on, but the selected build ({IOPath.GetFileName(cur.Exe)}) lacks the HDR fix for frame generation (its picture goes black), so Ember starts it in SDR. Pick larp.aniso-hdr.exe on the Builds tab to play in HDR."));

            FrameworkElement OptRow(string k)
            {
                var entry = doc.Entries.FirstOrDefault(e => e.Key.Equals(k, StringComparison.OrdinalIgnoreCase));
                var desc = OptionHelp.TryGetValue(k, out var h) ? h : entry?.Description;
                var values = OptionValues.TryGetValue(k, out var vs) ? vs : new[] { defaults[k] };
                bool editable = !OptionValues.ContainsKey(k) || EditableOptions.Contains(k);
                var current = opts.TryGetValue(k, out var c) ? c : defaults[k];
                return Row(IniDoc.Pretty(k), desc, Combo(values, current, editable, v => { doc.Set(k, v); ToastMsg($"{IniDoc.Pretty(k)}: {v}"); RenderHero(); }), k);
            }

            var featured = new StackPanel();
            foreach (var k in FeaturedOptions.Where(k => defaults.ContainsKey(k) && !VendorHidden(k)))
                if (Matches(k, IniDoc.Pretty(k), OptionHelp.TryGetValue(k, out var h) ? h : "")) featured.Children.Add(OptRow(k));
            if (featured.Children.Count > 0) Page.Children.Add(Card("Essentials", "options.ini of this version, read at every launch.", featured));
            var rest = new StackPanel();
            foreach (var k in defaults.Keys.Where(k => !FeaturedOptions.Contains(k) && !VendorHidden(k)).OrderBy(k => k))
                if (Matches(k, IniDoc.Pretty(k))) rest.Children.Add(OptRow(k));
            if (rest.Children.Count > 0) Page.Children.Add(Card("All runner options", null, rest));

            // Options Ember adds itself (kept in Ember's profile, not options.ini, which the runner's own launcher checks).
            if (ExeEngine.HasFastPaths(cur.Exe))
            {
                var o = ExeEngine.FastPathsOption;
                var prof = cur;
                if (Matches(o.Key, o.Title, o.Help))
                {
                    var cur0 = prof.ExeOptions != null && prof.ExeOptions.TryGetValue(o.Key, out var v0) ? v0 : o.Default;
                    var row = Row(o.Title, o.Help, Combo(o.Values, cur0, false, v =>
                    {
                        if (v == o.Default) prof.ExeOptions.Remove(o.Key); else prof.ExeOptions[o.Key] = v;
                        SaveConfig(); ToastMsg($"{o.Title}: {v}");
                    }), o.Key);
                    var sp = new StackPanel(); sp.Children.Add(row);
                    Page.Children.Add(Card("Ember options", "Set by Ember at launch, for every build of this version that supports them.", sp));
                }
            }
        }

        bool fetching;

        /// Launch options of a one-program build Ember knows (MiniXS, victory-bogdy), kept in the profile.
        void RenderExeRunner()
        {
            var prof = cur;
            Page.Children.Add(Banner("Changes apply at the next launch. Picture settings (resolution, upscaler, frame generation) are on the Graphics tab."));
            var sp = new StackPanel();
            foreach (var o in ExeEngine.Options(prof))
            {
                if (!Matches(o.Key, o.Title, o.Help)) continue;
                var key = o.Key;
                sp.Children.Add(Row(o.Title, o.Help, Combo(o.Values, ExeEngine.Opt(prof, key), o.Editable, v =>
                {
                    v = (v ?? "").Trim().ToLowerInvariant();
                    if (o.Editable && v != o.Default && !o.Values.Contains(v) && !System.Text.RegularExpressions.Regex.IsMatch(v, @"^\d{3,6}$")) { ToastMsg($"{o.Title}: a number of MB, or one of the listed values", false); RenderPage(); return; }
                    if (v == o.Default) prof.ExeOptions.Remove(key); else prof.ExeOptions[key] = v;
                    SaveConfig(); ToastMsg($"{o.Title}: {v}");
                }), key));
            }
            if (sp.Children.Count > 0) Page.Children.Add(Card("Launch options", ExeEngine.Of(prof) == "script" ? "Passed to the build's own start script." : "Passed to the build at every launch.", sp));

            if (ExeEngine.Of(prof) == "larp")
            {
                var comp = new StackPanel();
                bool fsr = ExeEngine.FsrDir(prof.Exe) != null, d3d = ExeEngine.HasD3D12(prof.Exe);
                bool script = ExeEngine.RuntimeScript(prof.Exe) != null;
                TextBlock State(bool ok) => new TextBlock { Text = ok ? "Installed" : "Missing", Foreground = (Brush)FindResource(ok ? "Good" : "Accent"), VerticalAlignment = VerticalAlignment.Center };
                if (Gpu.Nvidia)
                {
                    bool dlss = ExeEngine.DlssDir(prof.Exe) != null, sl = ExeEngine.StreamlineDir(prof.Exe) != null;
                    comp.Children.Add(Row("NVIDIA DLSS", dlss ? "Installed: DLSS upscaling is available." : "Missing: no DLSS upscaling (FSR still works if installed).", State(dlss)));
                    comp.Children.Add(Row("NVIDIA Streamline", sl ? "Installed: DLSS frame generation and Reflex are available." : "Missing: no DLSS frame generation or Reflex.", State(sl)));
                }
                comp.Children.Add(Row("AMD FSR", fsr ? "Installed: upscaling and FSR frame generation are available." : "Missing: the game runs without FSR upscaling or frame generation.", State(fsr)));
                comp.Children.Add(Row("DirectX 12 runtime", d3d ? "Microsoft's Agility SDK beside the build." : "Missing: Windows' own (older) DirectX 12 runtime is used.", State(d3d)));
                FrameworkElement action = null;
                bool missing = script ? ExeEngine.MissingRuntimes(prof.Exe).Count > 0 : (!fsr || !d3d);
                if (missing && ExeEngine.CanFetch(prof.Exe))
                    action = Btn(fetching ? "Downloading…" : "Download missing", async () =>
                    {
                        if (fetching) return;
                        if (Busy && running == prof) { ToastMsg("Close the game first", false); return; }
                        fetching = true; RenderPage();
                        try { foreach (var line in await ExeEngine.FetchComponents(prof.Exe)) ToastMsg(line, !line.Contains("failed")); }
                        catch (Exception ex) { ToastMsg(ex.Message, false); }
                        finally { fetching = false; if (page == "Runner") RenderPage(); }
                    }, accent: true);
                Page.Children.Add(Card("Components", script
                    ? "Downloaded by the build's own script (every file checked against its SHA-256) from Microsoft, AMD" + (Gpu.Nvidia ? " and NVIDIA" : "") + ", into its own folder."
                    : "Downloaded by the build itself from AMD and Microsoft, into its own folder.", comp, action));
            }
        }

        // ---------------- Profile ----------------

        void RenderProfile()
        {
            var sp = new StackPanel();
            if (cur.Kind == "custom")
            {
                var name = new TextBox { Text = cur.Name, Width = 360 };
                name.LostKeyboardFocus += (s, e) => { if (name.Text.Trim().Length > 0 && name.Text != cur.Name) { cur.Name = name.Text.Trim(); SaveConfig(); RenderSide(); RenderHero(); } };
                sp.Children.Add(Row("Name", "Shown in the library and the header.", name));
            }

            var swatches = new StackPanel { Orientation = Orientation.Horizontal };
            foreach (var a in Accents)
            {
                var b = new Border
                {
                    Width = 26, Height = 26, CornerRadius = new CornerRadius(13), Margin = new Thickness(6, 0, 0, 0), Cursor = Cursors.Hand,
                    Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(a)),
                    BorderBrush = Brushes.White, BorderThickness = new Thickness(string.Equals(a, cur.Accent, StringComparison.OrdinalIgnoreCase) ? 2 : 0),
                };
                var col = a;
                b.MouseLeftButtonUp += (s, e) => { cur.Accent = col; SaveConfig(); RenderSide(); RenderPage(); };
                swatches.Children.Add(b);
            }
            sp.Children.Add(Row("Colour", "The badge colour in the library.", swatches));
            if (cur.Kind != "custom" && cur.ForkId != null) sp.Children.Add(ArtRow());
            var prof0 = cur;
            sp.Children.Add(Row("Desktop shortcut", "A shortcut on your desktop that starts this build through Ember. Right-clicking Ember on the taskbar lists your builds too.", Btn("Create shortcut", () => CreateDesktopShortcut(prof0))));

            if (cur.Kind != "custom")
            {
                var game = new TextBox { Text = config.GameDir, Width = 360 };
                game.LostKeyboardFocus += (s, e) => { if (game.Text.Trim() != config.GameDir) SetGameDir(game.Text.Trim()); };
                var gameRow = new StackPanel { Orientation = Orientation.Horizontal };
                gameRow.Children.Add(game);
                gameRow.Children.Add(Btn("Browse…", () =>
                {
                    var dlg = new Microsoft.Win32.OpenFolderDialog { Title = "The folder with game_scarlett_master.exe" };
                    if (dlg.ShowDialog(this) == true) { game.Text = dlg.FolderName; SetGameDir(dlg.FolderName); }
                }));
                sp.Children.Add(Row("Game folder", "Where game_scarlett_master.exe is. Used by every installed version.", gameRow));
            }

            if (cur.Kind == "larp")
            {
                sp.Children.Add(Row("Console", "Which Xbox the game sees.", Combo(new[] { "Series X", "Series S" }, cur.Console == "s" ? "Series S" : "Series X", false, v => { cur.Console = v.EndsWith("S") ? "s" : "x"; SaveConfig(); RenderSide(); RenderHero(); })));
                var intro = new CheckBox { Style = (Style)FindResource("Switch"), IsChecked = !cur.Intro };
                intro.Click += (s, e) => { cur.Intro = intro.IsChecked != true; SaveConfig(); };
                sp.Children.Add(Row("Skip intro video", "Starts straight at the title screen (-skipToIIS).", intro));
                sp.Children.Add(Row("Extra larp arguments", "Added to larp.exe's command line before the game's own arguments.", TextField(cur.ExtraArgs, v => cur.ExtraArgs = v)));
            }
            else if (cur.Kind == "exe")
                sp.Children.Add(Row("Launch arguments", "{game} is the game's exe, {gamedir} its folder. Most VIctory-style forks take: run \"{game}\" --execute", TextField(cur.ExtraArgs, v => cur.ExtraArgs = v, 420)));
            else
            {
                sp.Children.Add(Row("Arguments", "Command-line arguments for the program.", TextField(cur.ExtraArgs, v => cur.ExtraArgs = v)));
                sp.Children.Add(Row("Working folder", "Empty: the program's own folder.", TextField(cur.WorkDir, v => cur.WorkDir = v)));
            }

            var env = new TextBox { Text = cur.ExtraEnv, Width = 360, Height = 120, AcceptsReturn = true, TextWrapping = TextWrapping.NoWrap, FontFamily = (FontFamily)FindResource("MonoFont"), FontSize = 12, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalContentAlignment = VerticalAlignment.Top };
            env.LostKeyboardFocus += (s, e) => { if (env.Text != cur.ExtraEnv) { cur.ExtraEnv = env.Text; SaveConfig(); RenderHero(); ToastMsg("Environment saved"); } };
            sp.Children.Add(Row("Environment", "KEY=VALUE per line, applied last. Example: LARP_ANISOTROPY=1 turns our forced 16x anisotropic filtering off (custom builds).", env));
            Page.Children.Add(Card(cur.Kind == "custom" ? "Program profile" : $"{ForkName(cur.ForkId)} {cur.Tag}", cur.Kind == "custom" ? "Any program." : cur.RunnerDir, sp));

            var manage = new StackPanel { Orientation = Orientation.Horizontal };
            if (cur.Kind == "custom")
            {
                manage.Children.Add(Btn("Remove profile", () =>
                {
                    if (MessageBox.Show(this, $"Remove \"{cur.Name}\" from Ember? The program itself is not touched.", "Ember", MessageBoxButton.OKCancel) != MessageBoxResult.OK) return;
                    config.Profiles.Remove(cur); SaveConfig(); Select(config.Profiles.FirstOrDefault());
                }, margin: new Thickness(0)));
                Page.Children.Add(Card("Manage", null, manage));
            }
            else
            {
                manage.Children.Add(Btn("Open folder", () => OpenFolder(cur.RunnerDir), margin: new Thickness(0)));
                var un = Btn("Uninstall this version", () => Uninstall(cur));
                Danger(un);
                manage.Children.Add(un);
                Page.Children.Add(Card("Manage", "Uninstall removes this version's files, and lets you choose whether its shader cache, logs, saves and custom builds go too.", manage));
            }
        }

        void SetGameDir(string dir)
        {
            config.GameDir = dir;
            foreach (var r in Store.Installed().Where(r => r.Kind == "larp"))
                try { File.WriteAllText(IOPath.Combine(r.Dir, "game-dir.txt"), dir + "\r\n", new UTF8Encoding(false)); } catch { }
            SaveConfig();
            RenderHero();
            bool ok = File.Exists(IOPath.Combine(dir, "game_scarlett_master.exe"));
            ToastMsg(ok ? "Game folder saved" : "Saved, but there is no game_scarlett_master.exe there", ok);
        }

        TextBox TextField(string value, Action<string> set, double width = 360)
        {
            var tb = new TextBox { Text = value ?? "", Width = width };
            tb.LostKeyboardFocus += (s, e) => { if (tb.Text != (value ?? "")) { value = tb.Text; set(tb.Text.Trim()); SaveConfig(); RenderHero(); ToastMsg("Saved"); } };
            return tb;
        }

        // ---------------- Ember's own updates + support ----------------

        SelfUpdate.Info selfLatest;
        string selfError;
        bool selfChecking, selfDownloading;
        double selfFrac;
        DateTime selfChecked;

        Version SelfStaged => SelfUpdate.Staged();
        bool SelfReady => SelfStaged != null && SelfStaged > SelfUpdate.Current;
        bool SelfAvailable => selfLatest != null && selfLatest.Version > SelfUpdate.Current;

        async Task CheckSelf(bool auto)
        {
            if (snapshot || selfChecking || selfDownloading) return;
            selfChecking = true; RenderSelfUpdate();
            try
            {
                selfLatest = await SelfUpdate.Check();
                selfChecked = DateTime.Now;
                selfError = null;
            }
            catch (Exception ex) { selfError = ex.Message; }
            finally { selfChecking = false; }
            RenderSelfUpdate();
            if (SelfAvailable && !SelfReady && (config.SelfAutoUpdate || !auto)) await DownloadSelf();
        }

        async Task DownloadSelf()
        {
            if (selfDownloading || selfLatest == null || !SelfUpdate.Supported) { if (!SelfUpdate.Supported) { selfError = "This copy of Ember is a development build; it does not update itself."; RenderSelfUpdate(); } return; }
            selfDownloading = true; selfFrac = 0; selfError = null; RenderSelfUpdate();
            var progress = new Progress<double>(f => { selfFrac = f; UpdateBarScale.ScaleX = f; UpdateSub.Text = $"Downloading {selfLatest.Tag} · {f:P0}"; });
            try
            {
                await Task.Run(() => SelfUpdate.Download(selfLatest, progress, System.Threading.CancellationToken.None));
                ToastMsg($"Ember {selfLatest.Tag} is ready. Restart Ember (bottom left) or it updates the next time it starts.");
            }
            catch (Exception ex) { selfError = "Update download failed: " + ex.Message; }
            finally { selfDownloading = false; RenderSelfUpdate(); if (page == "Settings") RenderPage(); }
        }

        void RenderSelfUpdate()
        {
            var cur = $"Ember v{SelfUpdate.Current}";
            UpdateText.Text = cur;
            UpdateBar.Visibility = selfDownloading ? Visibility.Visible : Visibility.Collapsed;
            UpdateAction.Visibility = Visibility.Collapsed;
            string green = "#3DDC97", orange = "#FF8A2B", grey = "#8E8EA3";
            string dot = green;
            if (SelfReady)
            {
                UpdateSub.Text = $"v{SelfStaged} ready to install";
                UpdateActionText.Text = "Restart";
                UpdateAction.Visibility = Visibility.Visible;
                dot = orange;
            }
            else if (selfDownloading) { UpdateSub.Text = $"Downloading {selfLatest?.Tag} · {selfFrac:P0}"; dot = orange; }
            else if (selfChecking) { UpdateSub.Text = "Checking for updates…"; dot = grey; }
            else if (selfError != null) { UpdateSub.Text = "Update check failed"; dot = grey; UpdateRow.ToolTip = selfError; }
            else if (SelfAvailable)
            {
                UpdateSub.Text = $"{selfLatest.Tag} available";
                UpdateActionText.Text = "Update";
                UpdateAction.Visibility = Visibility.Visible;
                dot = orange;
            }
            else UpdateSub.Text = selfChecked == default ? "Up to date" : $"Up to date · checked {Ago(selfChecked)}";
            UpdateDot.Fill = new SolidColorBrush((Color)ColorConverter.ConvertFromString(dot));
        }

        void UpdateRow_Click(object s, System.Windows.Input.MouseButtonEventArgs e)
        {
            if (SelfReady) RestartToUpdate();
            else if (SelfAvailable && !selfDownloading) _ = DownloadSelf();
            else if (!selfChecking && !selfDownloading) _ = CheckSelf(false);
        }

        void RestartToUpdate()
        {
            if (Busy) { ToastMsg("Ember updates after you close the game (or the next time it starts).", false); return; }
            SaveConfig();
            discord.Dispose();
            if (SelfUpdate.ApplyStaged("")) Application.Current.Shutdown();
            else ToastMsg("The update could not be applied now; it is tried again at the next start.", false);
        }

        void Coffee_Click(object s, RoutedEventArgs e) => OpenUrl(SelfUpdate.Support);

        void SelfUpdateCard()
        {
            var b = new StackPanel();
            var auto = new CheckBox { Style = (Style)FindResource("Switch"), IsChecked = config.SelfAutoUpdate };
            auto.Click += (s, e) => { config.SelfAutoUpdate = auto.IsChecked == true; SaveConfig(); if (config.SelfAutoUpdate) _ = CheckSelf(true); };
            b.Children.Add(Row("Update Ember automatically", "New releases from GitHub download in the background (checked against GitHub's SHA-256) and install when Ember restarts. Never while you play.", auto));
            string state = SelfReady ? $"v{SelfStaged} downloaded · restart to install" : selfDownloading ? $"downloading {selfLatest?.Tag}" : SelfAvailable ? $"{selfLatest.Tag} available" : selfError != null ? "check failed" : "up to date";
            var actions = new StackPanel { Orientation = Orientation.Horizontal };
            if (SelfReady) actions.Children.Add(Btn("Restart to update", RestartToUpdate, accent: true, margin: new Thickness(0)));
            else if (SelfAvailable) actions.Children.Add(Btn($"Download {selfLatest.Tag}", () => _ = DownloadSelf(), accent: true, margin: new Thickness(0)));
            else actions.Children.Add(Btn("Check now", () => _ = CheckSelf(false), margin: new Thickness(0)));
            if (selfLatest?.HtmlUrl != null) { var u = selfLatest.HtmlUrl; actions.Children.Add(Btn("Release notes", () => OpenUrl(u))); }
            b.Children.Add(Row($"Version {SelfUpdate.Current}", state + (selfError != null ? $" ({selfError})" : ""), actions));
            Page.Children.Add(Card("Ember updates", $"From github.com/{SelfUpdate.Repo}", b));

            var sup = new StackPanel();
            sup.Children.Add(Row("Support Ember", "Ember is free and open source. If it saved you time, a coffee keeps it going.", Btn("☕  Buy me a coffee", () => OpenUrl(SelfUpdate.Support), accent: true, margin: new Thickness(0))));
            sup.Children.Add(Row("Source code", $"github.com/{SelfUpdate.Repo} · GPL-3.0", Btn("Open GitHub", () => OpenUrl("https://github.com/" + SelfUpdate.Repo), margin: new Thickness(0))));
            sup.Children.Add(Row("Music", "Ember's theme: an original track by HeavyFeet. Turn it on under Appearance > Launcher music.",
                new TextBlock { Text = "♪  HeavyFeet", FontSize = 13.5, FontWeight = FontWeights.SemiBold, Foreground = new SolidColorBrush(Color.FromRgb(0xFF, 0x6F, 0xA8)), VerticalAlignment = VerticalAlignment.Center }));
            Page.Children.Add(Card("About", null, sup));

            // Installed copies (EmberSetup): the same uninstaller as Windows' Apps list.
            if (SetupInfo.IsInstalledHere())
            {
                var un = Btn("Uninstall Ember…", () =>
                {
                    if (Busy) { ToastMsg("Close the game first", false); return; }
                    try { Process.Start(new ProcessStartInfo(Environment.ProcessPath, "--uninstall-self") { UseShellExecute = false }); }
                    catch (Exception ex) { ToastMsg("Could not open the uninstaller: " + ex.Message, false); }
                });
                un.Foreground = new SolidColorBrush(Color.FromRgb(0xFF, 0x6B, 0x8E));
                Page.Children.Add(Card("Uninstall", $"Removes Ember from {AppContext.BaseDirectory.TrimEnd('\\')}, with a choice to also delete its builds, saves and caches. Same as Windows Settings > Apps > Ember > Uninstall.", null, un));
            }
        }

        // ---------------- Settings + Discord ----------------

        void Settings_Click(object s, RoutedEventArgs e)
        {
            page = "Settings";
            SearchBox.Text = "";
            RenderSide();
            Render();
            PageScroll.ScrollToTop();
        }

        void StartDiscord()
        {
            if (snapshot) return;
            if (config.DiscordEnabled) discord.Start(DiscordAppId);
            else discord.Stop();
            UpdatePresence();
        }

        /// What Discord shows: the build being played (with a timer), or what is selected in the launcher.
        void UpdatePresence()
        {
            if (snapshot || !config.DiscordEnabled) return;
            string fork = cur?.ForkId != null ? ForkName(cur.ForkId) : null;
            string repoUrl = cur?.ForkId != null && IsRepo(cur.ForkId) ? "https://github.com/" + cur.ForkId : null;
            if (Busy && running != null)
            {
                var cur = running;   // the build that was started, not the one being looked at
                fork = cur.ForkId != null ? ForkName(cur.ForkId) : null;
                repoUrl = cur.ForkId != null && IsRepo(cur.ForkId) ? "https://github.com/" + cur.ForkId : null;
                string build = cur.Kind == "larp" ? BuildInfo.Label(cur.Exe, cur.RunnerDir) : IOPath.GetFileNameWithoutExtension(cur.Exe);
                bool custom = cur.Kind == "larp" && !string.Equals(cur.Exe, InstallRecord.Load(cur.RunnerDir)?.ExePath, StringComparison.OrdinalIgnoreCase);
                var details = fork != null ? $"Playing on {fork} {cur.Tag}" : $"Running {cur.Name}";
                var game = GameVersion();
                var state = cur.Kind == "larp"
                    ? $"{(game != null ? $"Game v{game} · " : "")}{(custom ? "Custom" : "Official")} build {build} · Series {cur.Console.ToUpperInvariant()}"
                    : game != null ? $"Game v{game} · via Ember" : "via Ember";
                discord.Set(details, state, started, Gpu.Label, repoUrl != null ? $"View {fork}" : null, repoUrl);
            }
            else if (page == "Discover") discord.Set($"Browsing {Gpu.Label} builds", pw != null ? $"{pw.Builds.Count(b => b.ForGpu)} builds on PortWatch" : "PortWatch live board", null);
            else if (cur != null) discord.Set("In the launcher", fork != null ? $"{fork} {cur.Tag} selected" : $"{cur.Name} selected", null);
            else discord.Set("In the launcher", "Choosing a build", null);
        }

        bool lastDiscordRunning;

        (string text, string color) DiscordState()
        {
            bool running = DiscordPresence.DiscordRunning();
            lastDiscordRunning = running;
            if (!config.DiscordEnabled) return ("Off", "#8E8EA3");
            if (!running) return ("Discord is not running", "#8E8EA3");
            if (discord.Connected && discord.Status == "Connected") return ("Connected · showing on Discord", "#3DDC97");
            return ("Discord detected · " + discord.Status, "#FF8A2B");
        }

        string gameVerDir, gameVer;

        /// The game's own build number (Identity Version in MicrosoftGame.config or appxmanifest.xml), e.g. 1.0.2.1.
        string GameVersion()
        {
            var dir = config.GameDir;
            if (string.IsNullOrEmpty(dir)) return null;
            if (dir == gameVerDir) return gameVer;
            gameVerDir = dir; gameVer = null;
            foreach (var f in new[] { "MicrosoftGame.config", "appxmanifest.xml" })
            {
                try
                {
                    var path = IOPath.Combine(dir, f);
                    if (!File.Exists(path)) continue;
                    var m = System.Text.RegularExpressions.Regex.Match(File.ReadAllText(path), @"<Identity[^>]*Version=""([0-9.]+)""");
                    if (m.Success) { gameVer = m.Groups[1].Value; break; }
                }
                catch { }
            }
            return gameVer;
        }

        void RenderGeneralSettings()
        {
            var look = new StackPanel();
            look.Children.Add(Row("Window backdrop", "Acrylic: frosted glass that shows a blur of what's behind Ember. Mica: a calmer tint of your wallpaper. Smoke: Ember's own picture. Your picture: any picture you choose. Off: solid.",
                Combo(new[] { "Acrylic", "Mica", "Smoke", "Your picture…", "Off" },
                    config.Backdrop == "image" ? (string.IsNullOrEmpty(config.BackdropImage) ? "Smoke" : "Your picture…") : char.ToUpperInvariant(config.Backdrop[0]) + config.Backdrop.Substring(1), false, v =>
                {
                    if (v == "Your picture…")
                    {
                        var dlg = new Microsoft.Win32.OpenFileDialog { Title = "A picture for Ember's background", Filter = "Pictures|*.png;*.jpg;*.jpeg;*.bmp;*.webp" };
                        if (dlg.ShowDialog(this) != true) { RenderPage(); return; }
                        config.BackdropImage = dlg.FileName;
                    }
                    else if (v == "Smoke") config.BackdropImage = null;
                    config.Backdrop = v is "Smoke" or "Your picture…" ? "image" : v.ToLowerInvariant();
                    SaveConfig(); ApplyAppearance(); RenderSide(); RenderPage(); ToastMsg($"Backdrop: {(v == "Your picture…" ? IOPath.GetFileName(config.BackdropImage) : v)}");
                }, 180)));
            var fireOn = new CheckBox { Style = (Style)FindResource("Switch"), IsChecked = config.FireEffect };
            fireOn.Click += (s, e) => { config.FireEffect = fireOn.IsChecked == true; fire.Enabled = config.FireEffect; SaveConfig(); };
            look.Children.Add(Row("Fire on the header", "Press on the header to light a flame, hold and drag to carry it, let go and it burns out.", fireOn));
            var behave = new StackPanel();
            LaunchpadSettings(look, behave);
            Page.Children.Add(Card("Appearance", null, look));
            var trayOn = new CheckBox { Style = (Style)FindResource("Switch"), IsChecked = config.TrayIcon };
            trayOn.Click += (s, e) => { config.TrayIcon = trayOn.IsChecked == true; SaveConfig(); SetupTray(); ToastMsg(config.TrayIcon ? "Closing the window now keeps Ember in the tray" : "Closing the window now quits Ember"); };
            var trayRow = new StackPanel { Orientation = Orientation.Horizontal };
            trayRow.Children.Add(Btn("Open taskbar settings", () => OpenUrl("ms-settings:taskbar")));
            trayRow.Children.Add(trayOn);
            trayOn.VerticalAlignment = VerticalAlignment.Center; trayOn.Margin = new Thickness(10, 0, 0, 0);
            behave.Children.Add(Row("Keep Ember in the tray", "On: closing the window keeps Ember running in the system tray, with Play, Play without mods, Stop game and Quit on its icon. Off: closing the window quits Ember. Windows 11 hides new tray icons, so with this on Ember shows its own icon on the taskbar (only Ember's). If Windows ever hides it again: taskbar settings > Other system tray icons > Ember.", trayRow));
            Page.Children.Add(Card("Behaviour", null, behave));

            // Discord
            var d = new StackPanel();
            var on = new CheckBox { Style = (Style)FindResource("Switch"), IsChecked = config.DiscordEnabled };
            on.Click += (s, e) => { config.DiscordEnabled = on.IsChecked == true; SaveConfig(); if (!config.DiscordEnabled) discord.Clear(); StartDiscord(); RenderHero(); RenderPage(); };
            d.Children.Add(Row("Show Ember on Discord", "Your Discord profile shows \"Playing Ember\" with the logo, the fork and build you run, a timer and a link to the fork's GitHub. The game's name is not shown.", on));
            var (status, color) = DiscordState();
            d.Children.Add(Row("Status", "Detected automatically: Ember connects whenever Discord is open, and picks it up if you start Discord later.", Pill(status.ToUpperInvariant(), color)));
            Page.Children.Add(Card("Discord", null, d));

            // Game folder
            var game = new TextBox { Text = config.GameDir, Width = 360 };
            game.LostKeyboardFocus += (s, e) => { if (game.Text.Trim() != config.GameDir) SetGameDir(game.Text.Trim()); };
            var gameRow = new StackPanel { Orientation = Orientation.Horizontal };
            gameRow.Children.Add(game);
            gameRow.Children.Add(Btn("Browse…", () =>
            {
                var dlg = new Microsoft.Win32.OpenFolderDialog { Title = "The folder with game_scarlett_master.exe" };
                if (dlg.ShowDialog(this) == true) { game.Text = dlg.FolderName; SetGameDir(dlg.FolderName); }
            }));
            var g = new StackPanel();
            g.Children.Add(Row("Game folder", "Where game_scarlett_master.exe is. Used by every installed version.", gameRow));
            Page.Children.Add(Card("Game", null, g));
        }

        // ---------------- Graphics card (AMD / NVIDIA builds) ----------------

        void ApplyGpuBranding()
        {
            BrandTag.Text = $"{Gpu.Label} LAUNCHER";
            SplashTag.Text = $"{Gpu.Label} COMPATIBILITY LAUNCHER";
            Gpu.ApplyTheme();
            var (a, b) = Gpu.Accents;
            SplashTag.Foreground = new SolidColorBrush(Gpu.Soft);
            LiveDot.Fill = new SolidColorBrush(a);
            LiveText.Foreground = new SolidColorBrush(Gpu.Nvidia ? Gpu.C("#A6E05A") : Gpu.C("#FF6B8E"));
            GlowA.Fill = new SolidColorBrush(a);
            GlowB.Fill = new SolidColorBrush(b);
            fire?.Recolor();
        }

        void GpuCard()
        {
            var card = Gpu.DetectedCard();
            var autoLabel = card != null ? $"Auto ({card})" : "Auto (no AMD or NVIDIA card found)";
            var current = Gpu.Choice == "amd" ? "AMD" : Gpu.Choice == "nvidia" ? "NVIDIA" : autoLabel;
            var box = new StackPanel();
            box.Children.Add(Row("Builds for",
                "Auto follows the graphics card in this PC, checked at every start. AMD or NVIDIA keeps that vendor's builds on Discover, and its downloads, whatever the card.",
                Combo(new[] { autoLabel, "AMD", "NVIDIA" }, current, false, v => SetGpuMode(v == "AMD" ? "amd" : v == "NVIDIA" ? "nvidia" : "auto"), 320)));
            var cards = Gpu.Cards();
            box.Children.Add(Row("In this PC", cards.Count > 0 ? string.Join("\n", cards) : "No graphics card found in the driver list.",
                Pill(Gpu.Label + " BUILDS", Gpu.Nvidia ? "#76B900" : "#FF2E63")));
            Page.Children.Add(Card("Graphics card", "Builds you already installed stay and keep working when you switch.", box));
        }

        // ---------------- Achievements (Local Achievements by Kindeeer, built in) ----------------

        /// Downloads or updates the built-in achievements when they are on (at every start, in the background;
        /// manual: the Check for updates button, with a toast either way).
        async Task UpdateAchievements(bool manual)
        {
            if (!config.AchievementsOn || snapshot || Achievements.Busy) return;
            var progress = new Progress<string>(_ => { if (page == "Settings") RenderPage(); });
            try
            {
                if (page == "Settings") RenderPage();
                // Players who already have the photos (from before they were optional) keep them.
                if (config.AchievementPhotos == "ask" && Achievements.Pak != null) { config.AchievementPhotos = "on"; SaveConfig(); }
                var done = await Achievements.EnsureLatest(progress, default, config.AchievementPhotos == "on");
                if (done != null) { ToastMsg(done + $" · {Achievements.KeyLabel(Achievements.OpenKey())} or the Xbox / PS button in game"); PlaySound("chime"); }
                else if (manual) ToastMsg("Achievements are up to date");
            }
            catch (Exception ex) { if (manual || Achievements.Installed() == null) ToastMsg(ex.Message, false); }
            finally { if (page == "Settings" || page == "Achievements") RenderPage(); }
            // Its achievement icons, for the Achievements tab (from his repository; GitHub's API limit doesn't apply).
            if (await Achievements.EnsureIcons(AchievementBook.Load().Select(e => e.Id)) > 0 && page == "Achievements") RenderPage();
        }

        bool photosNotNow;

        /// The once-only question about the map photos, while it is open: in Settings and on the Achievements tab.
        void PhotosQuestion()
        {
            if (!config.AchievementsOn || config.AchievementPhotos != "ask" || photosNotNow || Achievements.Installed() == null || Achievements.PhotosOffered is not long size) return;
            var acts = new StackPanel { Orientation = Orientation.Horizontal };
            acts.Children.Add(Btn("Download", async () => { config.AchievementPhotos = "on"; SaveConfig(); RenderPage(); await UpdateAchievements(true); }, accent: true, margin: new Thickness(0)));
            acts.Children.Add(Btn("Not now", () => { photosNotNow = true; RenderPage(); }));
            acts.Children.Add(Btn("No thanks", () => { config.AchievementPhotos = "off"; SaveConfig(); ToastMsg("No map photos. Settings > Achievements turns them on any time."); RenderPage(); }));
            Page.Children.Add(Banner($"Achievements: download the map photos too? {size / 1048576.0:0} MB of photos of places for the mod's map of Leonida. Everything works without them; only the place photos are missing.", "#2EC5FF", acts));
        }

        /// Local Achievements' own settings (what its in-game gear changes), here too: each change writes that one line
        /// of its settings file, and the game reads them when it starts.
        void AchievementSettingsCard()
        {
            if (!config.AchievementsOn || Achievements.Installed() == null) return;
            var s = Achievements.ReadSettings();
            string Get(string k, string def) => s.TryGetValue(k, out var v) && v.Length > 0 ? v : def;
            var box = new StackPanel();
            void Set(string k, string v)
            {
                var err = Achievements.WriteSetting(k, v);
                ToastMsg(err == null ? (LarpRunning() ? "Saved: it applies the next time the game starts" : "Saved") : "Not saved: " + err, err == null);
                RenderPage();
            }
            void Head(string t) => box.Children.Add(new TextBlock { Text = t.ToUpperInvariant(), FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = (Brush)FindResource("Faint"), Margin = new Thickness(0, box.Children.Count == 0 ? 2 : 18, 0, 2) });
            void Pick(string title, string desc, string k, string def, IEnumerable<string> values, bool editable = false, Func<string, bool> ok = null, string bad = null)
                => box.Children.Add(Row(title, desc, Combo(values, Get(k, def), editable, v =>
                {
                    if (ok != null && !ok(v)) { ToastMsg(bad ?? "Not a value it understands", false); RenderPage(); return; }
                    Set(k, v);
                }), k));
            void Toggle(string title, string desc, string k, bool def)
            {
                var cb = new CheckBox { Style = (Style)FindResource("Switch"), IsChecked = Get(k, def ? "on" : "off").Equals("on", StringComparison.OrdinalIgnoreCase) };
                cb.Click += (o, e) => Set(k, cb.IsChecked == true ? "on" : "off");
                box.Children.Add(Row(title, desc, cb, k));
            }
            IEnumerable<string> Range(int from, int to, int step) { for (int i = from; i <= to; i += step) yield return i.ToString(); }

            // Presets: how a console's or Steam's own notices look and sound, in one click (the rows below fine-tune).
            var presets = new (string name, (string k, string v)[] set)[]
            {
                ("Xbox", new[] { ("popup_theme", "xbox"), ("sound_style", "xbox"), ("accent", "#107C10"), ("popup_position", "bottom"), ("popup_seconds", "6") }),
                ("PlayStation", new[] { ("popup_theme", "playstation"), ("sound_style", "ps5"), ("accent", "#0070D1"), ("popup_position", "top-right"), ("popup_seconds", "5") }),
                ("Steam", new[] { ("popup_theme", "minimal"), ("sound_style", "steam"), ("accent", "#66C0F4"), ("popup_position", "bottom-right"), ("popup_seconds", "6") }),
                ("Minimal", new[] { ("popup_theme", "glass"), ("sound_style", "chime"), ("accent", "#E6E6E6"), ("popup_position", "top-right"), ("popup_seconds", "4") }),
                ("Original", new[] { ("popup_theme", "own"), ("sound_style", "chime"), ("accent", "#6BBF3A"), ("popup_position", "top"), ("popup_seconds", "6") }),
            };
            var defaults = new Dictionary<string, string> { ["popup_theme"] = "own", ["sound_style"] = "chime", ["accent"] = "#6BBF3A", ["popup_position"] = "top", ["popup_seconds"] = "6" };
            string Now(string k) => Get(k, defaults[k]);
            var presetRow = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
            foreach (var (name, set) in presets)
            {
                bool isNow = set.All(p => string.Equals(Now(p.k), p.v, StringComparison.OrdinalIgnoreCase));
                presetRow.Children.Add(Btn(isNow ? "✓ " + name : name, () =>
                {
                    var err = set.Select(p => Achievements.WriteSetting(p.k, p.v)).FirstOrDefault(e => e != null);
                    ToastMsg(err == null ? $"{name} style: notices, sound, colour and place set" + (LarpRunning() ? " (the next time the game starts)" : "") : "Not saved: " + err, err == null);
                    RenderPage();
                }, accent: isNow, margin: new Thickness(6, 3, 0, 3)));
            }
            Head("Style presets");
            box.Children.Add(Row("Look and sound", "Notices styled like a console's or Steam's own: their look, sound, colour and place on screen. Fine-tune any of it below.", presetRow));

            Head("Controls");
            var key = Get("key", "F7");
            Pick("Open key", "The key that opens the list (Ctrl+, Shift+ or Alt+ in front work too; off: none)."
                + (key.Equals("F7", StringComparison.OrdinalIgnoreCase) || key.Equals("0x76", StringComparison.OrdinalIgnoreCase) ? " F7 is first-person view in larp-amd: the list would flash and close there." : ""),
                "key", "F7", new[] { "HOME", "END", "INSERT", "PAGEUP", "PAGEDOWN", "F1", "F2", "F3", "F4", "F5", "F6", "F7", "F8", "F9", "F10", "F11", "F12", "off" },
                editable: true, ok: v => Achievements.ValidKey(v), bad: "Not a key it knows: try Home, F4, Ctrl+J or a letter");
            Pick("Controller", "What opens the list on a controller: its own button (Xbox / PS), off, or 2-3 buttons held together. Windows opens the Game Bar on the Xbox button unless that's off in Windows Settings > Gaming.",
                "pad_button", "on", new[] { "on", "off", "LB+RB+Down", "LB+RB+Up", "LB+RB+Left", "LB+RB+Right", "LB+RB+Y", "View+Menu" },
                editable: true, ok: Achievements.ValidPad, bad: "Use on, off, or 2-3 buttons such as LB+RB+Down");
            Pick("Show hidden achievements key", "On the list, a key that shows or hides the hidden ones (off: none).", "reveal_key", "off",
                new[] { "off", "TAB", "INSERT", "DELETE", "F1", "F2", "F3", "F4" }, editable: true, ok: v => Achievements.ValidKey(v), bad: "Not a key it knows");

            Head("Notices");
            Toggle("Unlock notices", "A notice when an achievement unlocks.", "popup", true);
            Toggle("Sound", "A sound with the notice.", "sound", true);
            Pick("Sound style", "Chime is its own; Xbox's go by the points; PS5 has its own for the platinum.", "sound_style", "chime", new[] { "chime", "xbox", "ps4", "ps5", "steam", "steam2" });
            Pick("Volume", "Percent.", "volume", "100", Range(10, 100, 10));
            Pick("Notice style", "own, xbox (a round badge in a pill), playstation (a cup by grade), minimal (two lines) or glass (a progress ring). custom is set on the list's gear.", "popup_theme", "own", new[] { "own", "xbox", "playstation", "minimal", "glass", "custom" });
            Pick("Where notices show", null, "popup_position", "top", new[] { "top", "top-right", "bottom-right", "top-left", "bottom-left", "bottom" });
            Pick("Seconds on screen", null, "popup_seconds", "6", Range(2, 15, 1));
            Pick("Accent colour", "The notices' and the list's colour, as #RRGGBB.", "accent", "#6BBF3A", new[] { "#6BBF3A", "#107C10", "#0070D1", "#FF2E63", "#FF8A2B", "#B84DFF", "#E6E6E6" },
                editable: true, ok: v => System.Text.RegularExpressions.Regex.IsMatch(v, "^#[0-9A-Fa-f]{6}$"), bad: "Use a colour like #6BBF3A");

            Head("The list");
            Pick("Language", "auto: the game's; windows: Windows'.", "language", "auto", new[] { "auto", "windows", "en", "pl", "de", "fr", "it", "es", "pt", "ru", "ja", "ko", "zh-hans", "zh-hant", "tr" });
            Pick("Size", "Percent.", "list_scale", "100", Range(70, 130, 10));
            Pick("Side", null, "list_side", "middle", new[] { "middle", "left", "right" });
            Pick("Opacity", "Percent.", "list_opacity", "100", Range(50, 100, 10));
            Toggle("Pause the game", "The game stands still, blurred, while the list shows.", "pause_game", true);

            Head("Checklist");
            Pick("Counts from", "auto: the running game, each time the list opens; button: only when asked; manual: only your ticks.", "checklist", "auto", new[] { "auto", "button", "manual" });
            Toggle("Hide mission names", "No spoilers: a mission's name shows once the one before is ticked.", "hide_missions", true);
            Toggle("Welcome window", "Show the welcome window (the tutorial) at the next start.", "tutorial", true);

            var acts = new StackPanel { Orientation = Orientation.Horizontal };
            acts.Children.Add(Btn("Open the settings file", () => { var f = IOPath.Combine(Achievements.SharedHome, "local_achievements.txt"); if (File.Exists(f)) OpenUrl(f); else ToastMsg("It's made at the first game start", false); }, margin: new Thickness(0)));
            Page.Children.Add(Card("Achievement settings", (LarpRunning() ? "The game is running: changes apply the next time it starts. " : "The same settings as the list's gear in game; they apply the next time the game starts. ") + "Shared by every build.", box, acts));
        }

        void AchievementsCard()
        {
            PhotosQuestion();
            var box = new StackPanel();
            try
            {
                var img = new Image
                {
                    Source = new System.Windows.Media.Imaging.BitmapImage(new Uri("pack://application:,,,/Assets/local-achievements-banner.png")),
                    Stretch = Stretch.Uniform, MaxHeight = 260, Margin = new Thickness(0, 4, 0, 14),
                };
                box.Children.Add(new Border { CornerRadius = new CornerRadius(12), ClipToBounds = true, Child = img });
            }
            catch { }
            var on = new CheckBox { Style = (Style)FindResource("Switch"), IsChecked = config.AchievementsOn };
            on.Click += async (s, e) =>
            {
                config.AchievementsOn = on.IsChecked == true; SaveConfig();
                ToastMsg(config.AchievementsOn ? "Achievements on: they start with every larp build" : "Achievements off: taken out of each build at its next Play");
                RenderPage();
                if (config.AchievementsOn) await UpdateAchievements(false);
            };
            box.Children.Add(Row("Achievements in every game",
                $"Unlock notices, the list on {Achievements.KeyLabel(Achievements.OpenKey())} or the Xbox / PS button, a 100% checklist and a map. On in every larp build, even with Play without mods. One progress for all builds, on this PC only.", on));
            var have = Achievements.Installed();
            string state = Achievements.Busy ? (Achievements.Status ?? "Checking…")
                : have != null ? $"{have.Value.tag} installed · " + (Achievements.Pak != null ? "map photos included" : config.AchievementPhotos == "on" ? "map photos downloading" : "no map photos") + " · checked at every start"
                : config.AchievementsOn ? "Not downloaded yet: about 20 MB (the map photos are optional)" : "Off";
            var acts = new StackPanel { Orientation = Orientation.Horizontal };
            var check = Btn(Achievements.Busy ? "Downloading…" : have == null ? "Download now" : "Check for updates", async () => await UpdateAchievements(true), margin: new Thickness(0));
            check.IsEnabled = config.AchievementsOn && !Achievements.Busy;
            acts.Children.Add(check);
            acts.Children.Add(Btn("Progress folder", () => { Directory.CreateDirectory(Achievements.SharedHome); OpenFolder(Achievements.SharedHome); }));
            box.Children.Add(Row("Status", state, acts));
            var photos = new CheckBox { Style = (Style)FindResource("Switch"), IsChecked = config.AchievementPhotos == "on", IsEnabled = config.AchievementsOn && !Achievements.Busy };
            photos.Click += async (s, e) =>
            {
                if (photos.IsChecked == true) { config.AchievementPhotos = "on"; SaveConfig(); RenderPage(); await UpdateAchievements(true); }
                else { config.AchievementPhotos = "off"; SaveConfig(); Achievements.RemovePhotos(); ToastMsg("Map photos removed; each build's copy goes at its next Play"); RenderPage(); }
            };
            box.Children.Add(Row("Map photos", Achievements.Pak != null
                ? "Photos of places for the mod's map of Leonida (about 650 MB), updated only when Kindeeer changes them. Off removes them."
                : "Optional: photos of places for the mod's map of Leonida (about 650 MB). Without them everything works; only the place photos are missing.", photos));
            var credit = new StackPanel { Orientation = Orientation.Horizontal };
            credit.Children.Add(Btn("Support the creator", () => OpenUrl(Achievements.Support), accent: true, margin: new Thickness(0)));
            credit.Children.Add(Btn("Source on GitHub", () => OpenUrl(Achievements.Source)));
            credit.Children.Add(Btn("Licence", () => { var f = Achievements.LicenseFile; if (f != null) OpenFolder(f); else OpenUrl(Achievements.LicenseUrl); }));
            box.Children.Add(Row($"Made by {Achievements.Author}", "Built into Ember with his permission. GPL-3.0: its licence ships with it, source at github.com/Kindeeer/local-achievements. Enjoying it? Support him on Ko-fi.", credit));
            Page.Children.Add(Card("Achievements", "Local Achievements by Kindeeer · ko-fi.com/kindeeer", box));
        }

        void SetGpuMode(string choice)
        {
            var before = Gpu.Mode;
            config.GpuMode = choice; SaveConfig();
            Gpu.Set(choice);
            ApplyGpuBranding();
            pwSort = "Score";
            RenderSide(); RenderHero(); RenderPage();
            ToastMsg(before == Gpu.Mode ? $"Builds for: {(choice == "auto" ? "Auto" : Gpu.Label)} (still {Gpu.Label} builds)" : $"Now showing {Gpu.Label} builds");
        }

        // ---------------- Saves ----------------

        List<SavePack> packs;
        string packsError;
        bool packsLoading, savesBusy;

        string SavesFolder => cur == null || cur.Kind == "custom" ? null : Saves.Find(Saves.DataDir(cur));

        /// The saves folder to write into: the one in use, else data\<title>\saves when the game made a title
        /// folder but no saves yet. Null when the game has never run (no title folder).
        string SavesTarget()
        {
            var found = SavesFolder;
            if (found != null) return found;
            var data = Saves.DataDir(cur);
            if (!Directory.Exists(data)) return null;
            var title = Directory.GetDirectories(data).OrderByDescending(Directory.GetLastWriteTimeUtc).FirstOrDefault();
            return title == null ? null : IOPath.Combine(title, "saves");
        }

        void RenderSaves()
        {
            if (cur.Kind == "custom") { Page.Children.Add(Empty("Saves", "Program profiles have no saves Ember knows about.")); return; }
            var saves = SavesFolder;
            var backupDir = Saves.BackupDir(cur);
            var (files, bytes, newest) = Saves.Stats(saves);
            if (cur.Kind == "exe") Page.Children.Add(Banner("VIctory-style programs keep saves in %LOCALAPPDATA%\\victory, shared by every program of that kind.", "#2EC5FF"));
            if (LarpRunning()) Page.Children.Add(Banner("The game is running: restoring or installing saves waits until it is closed. Backups work any time."));

            var body = new StackPanel();
            var where = saves ?? "No saves yet: start the game once and it creates its saves folder.";
            var stats = saves == null ? "" : files == 0 ? "Empty" : $"{files} files  ·  {Size(bytes)}  ·  last saved {newest:MMM d, HH:mm}";
            var actions = new StackPanel { Orientation = Orientation.Horizontal };
            actions.Children.Add(Btn("Back up now", () => BackupSaves(null, false), accent: true, margin: new Thickness(0)));
            actions.Children.Add(Btn("Import…", ImportSaves));
            actions.Children.Add(Btn("Open folder", () => OpenFolder(saves ?? Saves.DataDir(cur))));
            body.Children.Add(Row(stats.Length > 0 ? stats : "Saves folder", where, actions));
            var auto = new CheckBox { Style = (Style)FindResource("Switch"), IsChecked = config.AutoBackupSaves };
            auto.Click += (s, e) => { config.AutoBackupSaves = auto.IsChecked == true; SaveConfig(); };
            body.Children.Add(Row("Back up before every Play", $"A quick zip of your saves each time you press Play. The newest {Saves.KeepAuto} automatic backups are kept; your own backups are never removed.", auto));
            Page.Children.Add(Card("Saves", cur.Kind == "larp" ? $"Shared by every {ForkName(cur.ForkId)} version." : null, body));

            // Backups
            var list = new StackPanel();
            var backups = Saves.List(backupDir);
            foreach (var b in backups.Take(30))
            {
                var g = new Grid { MinHeight = 50 };
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var left = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 8, 12, 8) };
                var t = new StackPanel { Orientation = Orientation.Horizontal };
                t.Children.Add(new TextBlock { Text = b.When.ToString("ddd MMM d, HH:mm"), FontSize = 13.5, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 10, 0) });
                if (b.Auto) t.Children.Add(Pill("AUTO", "#8E8EA3", "Made automatically before Play"));
                var label = System.Text.RegularExpressions.Regex.Replace(b.Name, @"^(auto-)?\d{4}-\d{2}-\d{2}_\d{6}-?", "").Replace('_', ' ');
                if (label.Length > 0) t.Children.Add(Pill(label.ToUpperInvariant(), "#FF8A2B"));
                left.Children.Add(t);
                left.Children.Add(new TextBlock { Text = $"{Size(b.Size)}  ·  {Ago(b.When)}", FontSize = 12, Foreground = (Brush)FindResource("Muted"), Margin = new Thickness(0, 3, 0, 0) });
                g.Children.Add(left);
                var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                var bb = b;
                right.Children.Add(Btn("Restore", async () => await RestoreSaves(bb.Path, $"the backup from {bb.When:MMM d, HH:mm}"), margin: new Thickness(0)));
                var del = Btn("Delete", async () =>
                {
                    if (!await ShowModal("Delete this backup?", $"{bb.When:ddd MMM d, HH:mm} · {Size(bb.Size)}. This cannot be undone.", null, "Delete", true)) return;
                    try { File.Delete(bb.Path); } catch (Exception ex) { ToastMsg(ex.Message, false); }
                    RenderPage();
                });
                Danger(del);
                right.Children.Add(del);
                Grid.SetColumn(right, 1);
                g.Children.Add(right);
                list.Children.Add(new Border { BorderBrush = (Brush)FindResource("StrokeSoft"), BorderThickness = new Thickness(0, 1, 0, 0), Child = g });
            }
            if (backups.Count == 0) list.Children.Add(new TextBlock { Text = "No backups yet.", FontSize = 12.5, Foreground = (Brush)FindResource("Muted") });
            Page.Children.Add(Card("Backups", $"{backups.Count} backup(s)  ·  {Size(backups.Sum(b => b.Size))}", list, Btn("Open backups", () => { Directory.CreateDirectory(backupDir); OpenFolder(backupDir); }, margin: new Thickness(0))));

            // Save packs
            var packBox = new StackPanel();
            if (packs == null)
            {
                if (packsError != null) packBox.Children.Add(new TextBlock { Text = "Could not load save packs: " + packsError, FontSize = 12.5, Foreground = (Brush)FindResource("Muted") });
                else for (int k = 0; k < 3; k++) packBox.Children.Add(Shimmer(30, double.NaN, 9));
                if (!packsLoading && packsError == null) _ = LoadPacks();
            }
            else foreach (var p in packs)
                {
                    var g = new Grid { MinHeight = 46 };
                    g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    var left = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 7, 12, 7) };
                    left.Children.Add(new TextBlock { Text = p.Name, FontSize = 13.5, FontWeight = FontWeights.SemiBold });
                    left.Children.Add(new TextBlock { Text = Size(p.Size), FontSize = 12, Foreground = (Brush)FindResource("Muted"), Margin = new Thickness(0, 2, 0, 0) });
                    g.Children.Add(left);
                    var pp = p;
                    var install = Btn("Install", async () => await InstallPack(pp), accent: true, margin: new Thickness(0));
                    install.IsEnabled = !savesBusy;
                    install.VerticalAlignment = VerticalAlignment.Center;
                    Grid.SetColumn(install, 1);
                    g.Children.Add(install);
                    packBox.Children.Add(new Border { BorderBrush = (Brush)FindResource("StrokeSoft"), BorderThickness = new Thickness(0, 1, 0, 0), Child = g });
                }
            var src = Btn("Source", () => OpenUrl($"https://github.com/{Saves.PacksRepo}/tree/HEAD/saves"), margin: new Thickness(0));
            Page.Children.Add(Card("Save packs", $"Community saves from github.com/{Saves.PacksRepo}. Installing one backs up your current saves first, so Restore always brings them back.", packBox, src));
        }

        async Task LoadPacks()
        {
            packsLoading = true;
            try { packs = await Saves.Packs(); packsError = null; }
            catch (Exception ex) { packsError = ex.Message; }
            finally { packsLoading = false; }
            if (page == "Saves") RenderPage();
        }

        string BackupSaves(string label, bool auto, bool quiet = false)
        {
            try
            {
                var zip = Saves.Backup(SavesFolder, Saves.BackupDir(cur), label, auto);
                if (!quiet) ToastMsg(zip == null ? "There are no saves to back up yet" : "Saves backed up", zip != null);
                if (page == "Saves" && !quiet) RenderPage();
                return zip;
            }
            catch (Exception ex) { if (!quiet) ToastMsg("Backup failed: " + ex.Message, false); return null; }
        }

        async Task<bool> ReplaceSaves(string zip, string what)
        {
            if (LarpRunning()) { ToastMsg("Close the game first: it would overwrite the saves when it saves next.", false); return false; }
            var target = SavesTarget();
            if (target == null) { ToastMsg("Start the game once first, so it creates its saves folder.", false); return false; }
            savesBusy = true;
            try
            {
                BackupSaves("before-" + what, false, quiet: true);
                var n = await Task.Run(() => Saves.Restore(zip, target));
                ToastMsg($"Installed {what} ({n} files). Your previous saves are in Backups.");
                return true;
            }
            catch (Exception ex) { ToastMsg("Nothing was changed: " + ex.Message, false); return false; }
            finally { savesBusy = false; if (page == "Saves") RenderPage(); }
        }

        async Task RestoreSaves(string zip, string what)
        {
            if (!await ShowModal("Restore these saves?", $"Your current saves are replaced by {what}. They are backed up first, so you can switch back from Backups.", null, "Restore", true)) return;
            await ReplaceSaves(zip, "restore");
        }

        async Task InstallPack(SavePack p)
        {
            if (!await ShowModal($"Install \"{p.Name}\"?", "Your current saves are replaced by this save pack. They are backed up first, so Restore in Backups brings them back.", null, "Install", true)) return;
            savesBusy = true; RenderPage();
            string file = null;
            try
            {
                ToastMsg($"Downloading {p.Name}…");
                file = await Saves.Download(p);
                savesBusy = false;
                await ReplaceSaves(file, p.Name);
            }
            catch (Exception ex) { ToastMsg("Download failed: " + ex.Message, false); }
            finally { savesBusy = false; if (file != null) try { File.Delete(file); } catch { } if (page == "Saves") RenderPage(); }
        }

        async void ImportSaves()
        {
            var dlg = new Microsoft.Win32.OpenFileDialog { Title = "A save zip (Cancel to pick a saves folder instead)", Filter = "Save zip (*.zip)|*.zip" };
            string zip = null; bool temp = false;
            if (dlg.ShowDialog(this) == true) zip = dlg.FileName;
            else
            {
                var fd = new Microsoft.Win32.OpenFolderDialog { Title = "A saves folder to import" };
                if (fd.ShowDialog(this) != true) return;
                zip = Saves.ZipFolder(fd.FolderName); temp = true;
            }
            if (await ShowModal("Import these saves?", $"{IOPath.GetFileName(zip.TrimEnd('\\'))} replaces your current saves. They are backed up first.", null, "Import", true))
                await ReplaceSaves(zip, "import");
            if (temp) try { File.Delete(zip); } catch { }
        }

        // ---------------- Mods ----------------

        readonly Dictionary<string, (ReleaseInfo rel, Asset asset)> modLatest = new Dictionary<string, (ReleaseInfo, Asset)>();
        bool modBusy;
        readonly Dictionary<string, string> modGone = new Dictionary<string, string>();

        void RenderMods()
        {
            if (cur.Kind == "custom") { Page.Children.Add(Empty("Mods", "Program profiles have no mods folder Ember knows about.")); return; }
            var dir = Mods.DirFor(cur);
            if (LarpRunning()) Page.Children.Add(Banner("The game is running: mods are loaded at start, so changes apply next time."));
            var global = Mods.List(Mods.GlobalLarpDir);
            if (cur.Kind == "larp" && global.Count > 0)
                Page.Children.Add(Banner($"{global.Count} mod(s) in %LOCALAPPDATA%\\larp\\mods are also loaded, by every larp on this PC.", "#FF8A2B", Btn("Open", () => OpenFolder(Mods.GlobalLarpDir))));

            CatalogCard();
            ModsHubCards();

            // Installed
            var list = new StackPanel();
            var mods = Mods.List(dir);
            foreach (var m in mods)
            {
                var mm = m;
                var g = new Grid { MinHeight = 50 };
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var sw = new CheckBox { Style = (Style)FindResource("Switch"), IsChecked = m.Enabled, VerticalAlignment = VerticalAlignment.Center, ToolTip = "On: loaded at the next start" };
                sw.Click += (s, e) => { try { Mods.SetEnabled(mm, sw.IsChecked == true); ToastMsg($"{mm.Name} {(sw.IsChecked == true ? "on" : "off")}"); } catch (Exception ex) { ToastMsg(ex.Message, false); } RenderPage(); };
                g.Children.Add(sw);
                var mid = new StackPanel { Margin = new Thickness(14, 8, 12, 8), VerticalAlignment = VerticalAlignment.Center };
                mid.Children.Add(new TextBlock { Text = m.Name, FontSize = 13.5, FontWeight = FontWeights.SemiBold, Foreground = m.Enabled ? (Brush)FindResource("Text") : (Brush)FindResource("Muted") });
                var tag = Mods.Tags(dir).TryGetValue(m.Name.ToLowerInvariant(), out var tg) ? $"  ·  {tg}" : "";
                mid.Children.Add(new TextBlock { Text = $"{Size(m.Size)}  ·  {m.Modified:MMM d, HH:mm}{tag}{(m.Enabled ? "" : "  ·  off")}", FontSize = 12, Foreground = (Brush)FindResource("Muted"), Margin = new Thickness(0, 2, 0, 0) });
                Grid.SetColumn(mid, 1);
                g.Children.Add(mid);
                var del = Btn("Remove", async () =>
                {
                    if (!await ShowModal($"Remove {mm.Name}?", "The file is deleted from this version's mods folder.", null, "Remove", true)) return;
                    try { File.Delete(mm.Path); } catch (Exception ex) { ToastMsg(ex.Message, false); }
                    RenderPage();
                }, margin: new Thickness(0));
                Danger(del);
                del.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetColumn(del, 2);
                g.Children.Add(del);
                list.Children.Add(new Border { BorderBrush = (Brush)FindResource("StrokeSoft"), BorderThickness = new Thickness(0, 1, 0, 0), Child = g });
            }
            if (mods.Count == 0) list.Children.Add(new TextBlock { Text = "No mods yet. Add a .dll or .asi mod, or install a featured one below.", FontSize = 12.5, Foreground = (Brush)FindResource("Muted") });
            var actions = new StackPanel { Orientation = Orientation.Horizontal };
            actions.Children.Add(Btn("Add mod file…", () =>
            {
                var dlg = new Microsoft.Win32.OpenFileDialog { Title = "A mod (.dll or .asi)", Filter = "Mods (*.dll;*.asi)|*.dll;*.asi", Multiselect = true };
                if (dlg.ShowDialog(this) != true) return;
                foreach (var f in dlg.FileNames) try { Mods.Add(dir, f); } catch (Exception ex) { ToastMsg(ex.Message, false); }
                ToastMsg($"Added {dlg.FileNames.Length} mod(s)");
                RenderPage();
            }, accent: true, margin: new Thickness(0)));
            actions.Children.Add(Btn("Open folder", () => { Directory.CreateDirectory(dir); OpenFolder(dir); }));
            var sub = cur.Kind == "larp" ? "Every .dll and .asi here loads when the game starts. Switch one off to keep it without loading it. New versions of this fork start with these mods." : "%LOCALAPPDATA%\\victory\\mods, shared by every VIctory-style program.";
            Page.Children.Add(Card($"Mods  ·  {mods.Count(m => m.Enabled)} on", sub, list, actions));

            ModProfilesCard(dir);

        }

        async Task LoadModLatest(FeaturedMod f)
        {
            modBusy = true;
            try { modLatest[f.Repo] = await Mods.Latest(f); }
            catch (Exception ex) { modLatest[f.Repo] = (null, null); modGone[f.Repo] = ex.Message; }
            finally { modBusy = false; }
            if (page == "Mods" && modLatest[f.Repo].rel != null) RenderPage();
        }

        async Task InstallFeatured(FeaturedMod f, ReleaseInfo rel, Asset asset, string dir)
        {
            modBusy = true; RenderPage();
            try { await Mods.Install(f, rel, asset, dir); ToastMsg($"{f.Name} {rel.Tag} installed; it loads at the next start."); }
            catch (Exception ex) { ToastMsg($"{f.Name}: {ex.Message}", false); }
            finally { modBusy = false; RenderPage(); }
        }

        // ---------------- modal + full uninstall ----------------

        TaskCompletionSource<bool> modalDone;

        Task<bool> ShowModal(string title, string text, UIElement body, string okText, bool danger)
        {
            ModalTitle.Text = title;
            ModalText.Text = text;
            ModalBody.Content = body;
            ModalOk.Content = okText;
            ModalOk.Background = null;
            if (danger) ModalOk.Style = (Style)FindResource("AccentButton");
            modalDone = new TaskCompletionSource<bool>();
            void Done(bool v) { Modal.Visibility = Visibility.Collapsed; ModalBody.Content = null; modalDone.TrySetResult(v); }
            ModalOk.Click -= ModalOk_Click; ModalCancel.Click -= ModalCancel_Click;
            ModalOk.Click += ModalOk_Click; ModalCancel.Click += ModalCancel_Click;
            modalClose = Done;
            Modal.Visibility = Visibility.Visible;
            ModalCard.RenderTransformOrigin = new Point(0.5, 0.5);
            var sc = new ScaleTransform(0.96, 0.96);
            ModalCard.RenderTransform = sc;
            var ease = new QuadraticEase { EasingMode = EasingMode.EaseOut };
            sc.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(160)) { EasingFunction = ease });
            sc.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(160)) { EasingFunction = ease });
            Modal.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(140)));
            return modalDone.Task;
        }

        Action<bool> modalClose;
        void ModalOk_Click(object s, RoutedEventArgs e) => modalClose?.Invoke(true);
        void ModalCancel_Click(object s, RoutedEventArgs e) => modalClose?.Invoke(false);

        static long DirSize(string dir)
        {
            try { return Directory.Exists(dir) ? new DirectoryInfo(dir).EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true }).Sum(f => f.Length) : 0; }
            catch { return 0; }
        }

        static string Size(long bytes) => bytes >= 1L << 30 ? $"{bytes / (double)(1L << 30):0.0} GB" : bytes >= 1L << 20 ? $"{bytes / (double)(1L << 20):0} MB" : $"{bytes / 1024.0:0} KB";

        CheckBox Option(StackPanel host, string title, string detail, bool on, bool enabled = true)
        {
            var text = new StackPanel();
            text.Children.Add(new TextBlock { Text = title, FontSize = 13.5, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
            text.Children.Add(new TextBlock { Text = detail, FontSize = 12, Foreground = (Brush)FindResource("Muted"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0), MaxWidth = 440 });
            var cb = new CheckBox { Style = (Style)FindResource("Switch"), IsChecked = on, IsEnabled = enabled, Content = text, Margin = new Thickness(0, 0, 0, 14) };
            host.Children.Add(cb);
            return cb;
        }

        void Uninstall(Profile prof) => _ = UninstallVersion(InstallRecord.Load(prof.RunnerDir));

        /// Red-pink label for buttons that delete things (the app's TextBlock style would keep it white).
        static void Danger(Button b)
        {
            if (b.Content is string t)
                b.Content = new TextBlock { Text = t, Foreground = new SolidColorBrush(Color.FromRgb(0xFF, 0x6B, 0x8E)), FontWeight = FontWeights.SemiBold };
        }

        Button UninstallButton()
        {
            var prof = cur;
            var b = Btn("Uninstall", () => Uninstall(prof));
            Danger(b);
            b.ToolTip = "Remove this version, with a choice of cache, logs, saves and custom builds";
            return b;
        }

        /// Removes a version Ember installed: its folder always; the fork's shader cache and logs, its saves and
        /// settings, and the custom builds in it as chosen. A fork folder left empty goes too.
        async Task UninstallVersion(InstallRecord rec, bool headless = false)
        {
            if (rec == null) return;
            if (LarpRunning() && Busy) { ToastMsg("Stop the game first", false); return; }
            if (jobs.ContainsKey(rec.Repo)) { ToastMsg("Wait for the install that is running", false); return; }
            var fork = Store.ForkDir(rec.Repo);
            var others = Store.Installed(rec.Repo).Where(r => !string.Equals(r.Dir, rec.Dir, StringComparison.OrdinalIgnoreCase)).ToList();
            bool last = others.Count == 0;
            var bin = IOPath.Combine(rec.Dir, "bin");
            var customs = Directory.Exists(bin) ? Directory.GetFiles(bin, "larp*.exe").Where(f => !string.Equals(f, rec.ExePath, StringComparison.OrdinalIgnoreCase)).ToList() : new List<string>();
            var kept = IOPath.Combine(fork, "custom-builds");
            var cacheDirs = new[] { IOPath.Combine(fork, "cache"), IOPath.Combine(fork, "logs") };
            var dataDir = IOPath.Combine(fork, "data");

            var sizes = await Task.Run(() => (ver: DirSize(rec.Dir), cache: cacheDirs.Sum(DirSize), data: DirSize(dataDir), custom: DirSize(kept)));

            var body = new StackPanel();
            Option(body, $"Version files  ·  {Size(sizes.ver)}", rec.Source == "source" ? "The downloaded source, the compiled output and the program." : "Everything this version installed: the program, its runtime files and options.", true, false);
            var cache = Option(body, $"Shader cache and logs  ·  {Size(sizes.cache)}",
                last ? "Built while playing; rebuilt on the next install's first start." : $"Shared with your other {ForkName(rec.Repo)} version(s): they would rebuild shaders on their next start.", last);
            CheckBox data = null, delCustoms = null, delKept = null;
            if (sizes.data > 0)
                data = Option(body, $"Saves and settings  ·  {Size(sizes.data)}",
                    last ? "Your game saves and settings.ini for this fork. Leave off to keep your progress for a later install." : $"Shared with your other {ForkName(rec.Repo)} version(s): their saves and settings would go too.", false);
            if (customs.Count > 0)
                delCustoms = Option(body, $"Your custom builds in this version  ·  {customs.Count}", "Off: they are moved to the fork's custom-builds folder and kept. On: deleted.", false);
            if (last && Directory.Exists(kept) && Directory.GetFiles(kept).Length > 0)
                delKept = Option(body, $"Custom builds kept from earlier uninstalls  ·  {Size(sizes.custom)}", "The fork's custom-builds folder.", false);

            var ok = headless || await ShowModal($"Uninstall {ForkName(rec.Repo)} {rec.Tag}?",
                "This deletes files from this PC; deleted files are not in the Recycle Bin. The game's own folder and your other forks are not touched.",
                body, "Uninstall", true);
            if (!ok) return;
            if (LarpRunning()) { ToastMsg("Close the game first, then uninstall", false); return; }

            bool wantCache = cache.IsChecked == true, wantData = data?.IsChecked == true, wantDelCustoms = delCustoms?.IsChecked == true, wantDelKept = delKept?.IsChecked == true;
            if (headless) { wantCache = true; wantData = true; wantDelCustoms = true; wantDelKept = true; }
            var selectedWasThis = cur != null && string.Equals(cur.RunnerDir, rec.Dir, StringComparison.OrdinalIgnoreCase);
            try
            {
                long freed = await Task.Run(() =>
                {
                    long f = 0;
                    if (!wantDelCustoms && customs.Count > 0)
                    {
                        Directory.CreateDirectory(kept);
                        foreach (var exe in customs) File.Copy(exe, IOPath.Combine(kept, IOPath.GetFileName(exe)), true);
                    }
                    f += sizes.ver;
                    Installer.Uninstall(rec);
                    if (wantCache) foreach (var d in cacheDirs) { f += DirSize(d); Installer.ForceDelete(d); }
                    if (wantData) { f += sizes.data; Installer.ForceDelete(dataDir); }
                    if (wantDelKept) { f += DirSize(kept); Installer.ForceDelete(kept); }
                    // Nothing of the fork left (no version, cache, data or kept builds): its folder goes too.
                    if (Directory.Exists(fork) && !Directory.EnumerateFileSystemEntries(fork, "*", SearchOption.AllDirectories).Any(e => File.Exists(e)))
                        Installer.ForceDelete(fork);
                    return f;
                });
                if (Store.Installed(rec.Repo).Count == 0) config.ForkAuto.Remove(rec.Repo);
                config.SyncInstalls();
                SaveConfig();
                if (selectedWasThis) cur = null;
                Select(cur ?? config.Profiles.FirstOrDefault());
                ToastMsg($"Uninstalled {rec.Tag}  ·  {Size(freed)} freed" + (!wantDelCustoms && customs.Count > 0 ? $"  ·  {customs.Count} custom build(s) kept" : ""));
            }
            catch (Exception ex)
            {
                config.SyncInstalls(); SaveConfig(); RenderSide(); RenderPage();
                ToastMsg("Uninstall stopped: " + ex.Message, false);
            }
        }

        // ---------------- Forks: download and build ----------------

        readonly HashSet<string> expanded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        class Job { public string Text = "Starting"; public double Frac; public TextBlock Label; public ScaleTransform Scale; }
        readonly Dictionary<string, Job> jobs = new Dictionary<string, Job>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, string> forkErrors = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        List<(string repo, string name, PwBuild pw)> GpuForks()
        {
            var list = new List<(string repo, string name, PwBuild pw)>();
            var builds = pw?.Builds.Where(b => b.ForGpu && IsRepo(b.Repo)).ToList() ?? new List<PwBuild>();
            foreach (var p in Pinned)
                if (!builds.Any(b => string.Equals(b.Repo, p.repo, StringComparison.OrdinalIgnoreCase))) list.Add((p.repo, p.name, null));
            foreach (var b in builds) list.Add((b.Repo, ForkName(b.Repo), b));
            foreach (var r in Store.Installed().Select(r => r.Repo).Distinct(StringComparer.OrdinalIgnoreCase))
                if (!list.Any(x => string.Equals(x.repo, r, StringComparison.OrdinalIgnoreCase))) list.Add((r, ForkName(r), null));
            return list.OrderByDescending(x => Store.Installed(x.repo).Count > 0).ThenByDescending(x => x.pw?.Score ?? 100).ToList();
        }

        void Discover_Click(object s, System.Windows.Input.MouseButtonEventArgs e) => ShowDiscover();

        void ShowDiscover(string expand = null)
        {
            if (expand != null) expanded.Add(expand);
            page = "Discover";
            SearchBox.Text = "";
            RenderSide();
            Render();
            PageScroll.ScrollToTop();
        }

        /// The pages that are not about the selected build.
        bool NoBuildPage => page == "Discover" || page == "Servers" || page == "Settings";

        void LeaveDiscover()
        {
            if (!NoBuildPage) return;
            var rb = new[] { NavBuilds, NavGraphics, NavRunner, NavSaves, NavMods, NavProfile, NavStats, NavAchievements, NavGallery, NavLog }.FirstOrDefault(r => r.IsChecked == true) ?? NavBuilds;
            page = PageName(rb);
        }

        void RenderDiscoverHero()
        {
            HeroTitle.Text = "Discover";
            HeroSub.Text = $"Every {Gpu.Label} build on PortWatch, live. Install any version or build it from source.";
            StatusText.Text = "LIVE";
            StatusDot.Fill = (Brush)FindResource("Accent");
            if (pw != null)
            {
                AddChip($"{Gpu.Label} builds", pw.Builds.Count(b => b.ForGpu).ToString());
                AddChip("Testers", pw.Testers.ToString("N0"));
                AddChip("Reports", pw.Reports.ToString("N0"));
                AddChip("Updated", Ago(pw.Updated));
            }
            var forks = Store.Installed().Select(r => r.Repo).Distinct(StringComparer.OrdinalIgnoreCase).Count();
            AddChip("Installed", $"{forks} fork{(forks == 1 ? "" : "s")}", forks > 0);
        }

        void RenderDiscover()
        {
            ContinueCard();
            var actions = new StackPanel { Orientation = Orientation.Horizontal };
            actions.Children.Add(Combo(new[] { "Score", $"{Gpu.Label} fps", $"{Gpu.Label} reports", "Stability", "Installed" }, pwSort, false, v => { pwSort = v; RenderPage(); }, 150));
            actions.Children.Add(Btn("Refresh", async () => await LoadPortWatch()));
            actions.Children.Add(Btn("Open PortWatch", () => OpenUrl(PortWatch.Site)));
            string sub;
            if (pw == null) sub = pwError != null ? "Could not reach portwatch-vi.xyz: " + pwError : "Loading the live board…";
            else sub = $"{Gpu.Label} builds only (Settings > Graphics card)  ·  updated {Ago(pw.Updated)}  ·  refreshes every minute" + (pw.Reference != null ? $"\nLab scores measured on {pw.Reference}. Versions install into Ember's own folder, side by side; saves, settings and caches are shared per fork; your custom builds are never touched." : "");
            Page.Children.Add(Card($"{Gpu.Label} builds  ·  live", sub, null, actions));
            if (pw == null && pwError == null) for (int k = 0; k < 4; k++) Page.Children.Add(ShimmerCard());

            IEnumerable<(string repo, string name, PwBuild pw)> list = GpuForks().Where(x => Matches(x.name, x.repo));
            list = pwSort switch
            {
                var s when s.EndsWith(" fps") => list.OrderByDescending(x => x.pw?.GpuFps ?? -1),
                var s when s.EndsWith(" reports") => list.OrderByDescending(x => x.pw?.GpuReports ?? -1),
                "Stability" => list.OrderBy(x => x.pw == null || x.pw.Crashes < 0 ? double.MaxValue : x.pw.Crashes),
                "Installed" => list.OrderByDescending(x => Store.Installed(x.repo).Count > 0).ThenByDescending(x => x.pw?.Score ?? -1),
                _ => list.OrderByDescending(x => x.pw?.Score ?? -1).ThenByDescending(x => x.pw?.GpuReports ?? 0),
            };
            int rank = 0;
            foreach (var (repo, name, b) in list) Page.Children.Add(DiscoverCard(b != null ? ++rank : 0, repo, name, b));
            if (pw != null)
            {
                var hidden = pw.Builds.Count(b => b.ForGpu && !IsRepo(b.Repo));
                if (hidden > 0) Page.Children.Add(new TextBlock { Text = $"{hidden} {Gpu.Label} build(s) on PortWatch have no public GitHub repository, so they cannot be installed here.", FontSize = 12, Foreground = (Brush)FindResource("Faint"), Margin = new Thickness(4, 4, 0, 10) });
            }
        }

        Border DiscoverCard(int rank, string repo, string name, PwBuild b)
        {
            var installed = Store.Installed(repo);
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(54) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.Children.Add(new TextBlock { Text = rank > 0 ? rank.ToString() : "—", FontSize = 38, FontFamily = (FontFamily)FindResource("TitleFont"), Margin = new Thickness(0, 2, 0, 0), Foreground = rank > 0 && rank <= 3 ? (Brush)FindResource("AccentGradText") : (Brush)FindResource("Faint") });

            var mid = new StackPanel { Margin = new Thickness(0, 0, 20, 0) };
            var head = new StackPanel { Orientation = Orientation.Horizontal };
            head.Children.Add(new TextBlock { Text = name, FontSize = 25, FontFamily = (FontFamily)FindResource("TitleFont"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) });
            if (installed.Count > 0) head.Children.Add(Pill(installed.Count == 1 ? $"INSTALLED · {installed[0].Tag}" : $"{installed.Count} VERSIONS INSTALLED", "#3DDC97"));
            if (IsNewBuild(repo)) head.Children.Add(Pill("NEW", "#FFC15C", "New on PortWatch since you last looked"));
            if (b?.Status != null && b.Status != "testing") head.Children.Add(Pill(b.Status.ToUpperInvariant(), "#FFD23F"));
            mid.Children.Add(head);
            var repoText = new TextBlock { Text = GitHub.Short(repo), FontSize = 12, Foreground = (Brush)FindResource("Muted"), Margin = new Thickness(0, 3, 0, 0), Cursor = Cursors.Hand };
            repoText.MouseLeftButtonUp += (s, e) => OpenUrl(GitHub.Web(repo));
            mid.Children.Add(repoText);
            if (b != null)
            {
                var chips = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
                if (b.Rt != null) chips.Children.Add(Pill("RT " + b.Rt.ToUpperInvariant(), b.Rt == "on" ? "#FF8A2B" : "#8E8EA3"));
                chips.Children.Add(Pill($"{Gpu.Label} · {b.GpuReports} REPORTS", Gpu.Nvidia ? "#76B900" : "#FF2E63"));
                foreach (var o in b.Oses) chips.Children.Add(Pill(o.ToUpperInvariant(), "#C9C9D6"));
                if (b.Reached != null) chips.Children.Add(Pill(b.Reached.ToUpperInvariant(), "#B84DFF", "Furthest stage reached in reports"));
                if (!Gpu.Nvidia && Gpu.NvidiaOnly(repo)) chips.Children.Add(Pill("NVIDIA BUILD", "#FFB040", "Made for NVIDIA cards: may crash on AMD"));
                mid.Children.Add(chips);
                var fill = b.Score >= 85 ? (Brush)FindResource("AccentGrad") : new SolidColorBrush(b.Score >= 60 ? Color.FromRgb(0xB8, 0x4D, 0xFF) : Color.FromRgb(0x5C, 0x5C, 0x70));
                var (bar, _) = Bar(b.Score < 0 ? 0 : b.Score / 100.0, fill, 7);
                bar.Margin = new Thickness(0, 12, 0, 0);
                mid.Children.Add(bar);
                var stats = new List<string>();
                if (b.GpuFps >= 0) stats.Add($"{b.GpuFps:0.0} fps on {Gpu.Label}");
                if (b.Fps >= 0) stats.Add($"{b.Fps:0.0} fps lab");
                if (b.Crashes >= 0) stats.Add($"{b.Crashes:0.##} crashes/h");
                if (b.Vram >= 0) stats.Add($"{b.Vram:0.#} GB VRAM");
                if (b.Works >= 0) stats.Add($"works for {b.Works:P0}");
                stats.Add($"{b.Testers:N0} testers");
                mid.Children.Add(new TextBlock { Text = string.Join("   ·   ", stats), FontSize = 12, Foreground = (Brush)FindResource("Muted"), Margin = new Thickness(0, 9, 0, 0), TextWrapping = TextWrapping.Wrap });
            }
            else mid.Children.Add(new TextBlock { Text = "Not on the PortWatch board right now.", FontSize = 12, Foreground = (Brush)FindResource("Faint"), Margin = new Thickness(0, 8, 0, 0) });
            if (!Gpu.Nvidia && Gpu.NvidiaOnly(repo))
                mid.Children.Add(new TextBlock { Text = "Made for NVIDIA cards: on AMD it may crash once the world starts drawing (the graphics card stops responding)." + (Gpu.AmdForkOf(repo) is { } alt ? $" For AMD, {ForkName(alt)} is its AMD fork." : ""), FontSize = 12, Foreground = new SolidColorBrush(Color.FromRgb(0xFF, 0xB0, 0x40)), Margin = new Thickness(0, 6, 0, 0), TextWrapping = TextWrapping.Wrap });
            Grid.SetColumn(mid, 1);
            g.Children.Add(mid);

            var right = new StackPanel { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
            var score = new TextBlock { HorizontalAlignment = HorizontalAlignment.Right };
            score.Inlines.Add(new System.Windows.Documents.Run(b != null && b.Score >= 0 ? b.Score.ToString("0.0") : "—") { FontSize = 42, FontFamily = (FontFamily)FindResource("TitleFont") });
            score.Inlines.Add(new System.Windows.Documents.Run(b != null && b.Score >= 0 ? " %" : "") { FontSize = 14, Foreground = (Brush)FindResource("Muted") });
            right.Children.Add(score);
            right.Children.Add(new TextBlock { Text = "lab score", FontSize = 11, Foreground = (Brush)FindResource("Faint"), HorizontalAlignment = HorizontalAlignment.Right });
            bool open = expanded.Contains(repo);
            var btns = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 12, 0, 0), HorizontalAlignment = HorizontalAlignment.Right };
            btns.Children.Add(Btn(GitHub.HostName(repo) != "GitHub" ? "Source" : "GitHub", () => OpenUrl(GitHub.Web(repo)), margin: new Thickness(0)));
            btns.Children.Add(Btn(open ? "Hide versions" : installed.Count > 0 ? "Versions" : "Install", () => { if (!expanded.Remove(repo)) expanded.Add(repo); RenderPage(); }, accent: !open, margin: new Thickness(6, 0, 0, 0)));
            right.Children.Add(btns);
            if (installed.Count > 0)
            {
                var auto = new CheckBox { Style = (Style)FindResource("Switch"), IsChecked = config.AutoFor(repo), HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0), Content = new TextBlock { Text = "Auto-update", FontSize = 12.5, Foreground = (Brush)FindResource("Muted") }, ToolTip = "Installs each new official release beside the ones you have (never while playing)." };
                auto.Click += (s, e) => { config.ForkAuto[repo] = auto.IsChecked == true; SaveConfig(); if (auto.IsChecked == true) _ = AutoUpdate(); };
                right.Children.Add(auto);
            }
            Grid.SetColumn(right, 2);
            g.Children.Add(right);

            var stack = new StackPanel();
            stack.Children.Add(g);
            if (jobs.TryGetValue(repo, out var job))
            {
                var (bar, scale) = Bar(job.Frac, (Brush)FindResource("AccentGrad"));
                bar.Margin = new Thickness(54, 14, 0, 0);
                job.Scale = scale;
                job.Label = new TextBlock { Text = job.Text, FontSize = 12, Foreground = (Brush)FindResource("Muted"), Margin = new Thickness(54, 8, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis };
                stack.Children.Add(bar);
                stack.Children.Add(job.Label);
            }
            if (forkErrors.TryGetValue(repo, out var err))
                stack.Children.Add(new TextBlock { Text = err, FontSize = 12, Foreground = new SolidColorBrush(Color.FromRgb(0xFF, 0xA2, 0x4D)), Margin = new Thickness(54, 10, 0, 0), TextWrapping = TextWrapping.Wrap });
            if (open)
            {
                var versions = VersionList(repo, installed);
                if (versions is FrameworkElement fe) fe.Margin = new Thickness(54, 16, 0, 0);
                stack.Children.Add(versions);
            }

            var dcard = Glass(new Border
            {
                CornerRadius = new CornerRadius(16), Padding = new Thickness(22, 18, 22, 18), Margin = new Thickness(0, 0, 0, 10),
                BorderThickness = new Thickness(1), Child = stack,
            });
            if (installed.Count > 0) dcard.BorderBrush = new LinearGradientBrush(Color.FromArgb(0x90, 0x3D, 0xDC, 0x97), Color.FromArgb(0x40, 0x3D, 0xDC, 0x97), 90);
            else HoverGlow(dcard);
            return dcard;
        }

        UIElement VersionList(string repo, List<InstallRecord> installed)
        {
            var box = new StackPanel();
            var rels = GitHub.Cached(repo);
            if (rels == null)
            {
                if (forkErrors.ContainsKey(repo)) box.Children.Add(new TextBlock { Text = "Releases could not be read.", FontSize = 12.5, Foreground = (Brush)FindResource("Muted") });
                else { box.Children.Add(Shimmer(34, double.NaN, 10)); box.Children.Add(Shimmer(34, double.NaN, 10)); }
                if (!forkErrors.ContainsKey(repo))
                    GitHub.Releases(repo).ContinueWith(t =>
                    {
                        if (t.IsFaulted) forkErrors[repo] = t.Exception.GetBaseException().Message;
                        if (page == "Discover") RenderPage();
                    }, TaskScheduler.FromCurrentSynchronizationContext());
                return box;
            }
            bool busy = jobs.ContainsKey(repo);
            // Only this mode's install options: a release shows when it has a download for Windows and this mode's
            // card; one that ships no program at all can be built from source, unless the fork publishes per-vendor
            // packages (then a source build cannot be told to be the right vendor's).
            static bool Ships(Asset a) => ReleaseInfo.IsWindowsProgram(a.Name) || System.Text.RegularExpressions.Regex.IsMatch(a.Name ?? "", @"\.(7z|flatpak|appimage|tar\.gz)$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            bool vendorSplit = rels.Any(r => r.VendorSplit);
            var shown = rels.Where(r => r.Pick() != null || (!vendorSplit && !r.Assets.Any(Ships))).ToList();
            int hiddenCount = rels.Count - shown.Count;
            var latest = shown.FirstOrDefault(x => !x.Pre);
            foreach (var r in shown.Take(12))
            {
                var asset = r.Pick();
                var g = new Grid { MinHeight = 52 };
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var left = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 8, 12, 8) };
                var t = new StackPanel { Orientation = Orientation.Horizontal };
                t.Children.Add(new TextBlock { Text = r.Tag, FontSize = 13.5, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center });
                if (r == latest) t.Children.Add(Pill("LATEST", "#3DDC97"));
                if (r.Pre) t.Children.Add(Pill("PRE-RELEASE", "#FFD23F"));
                left.Children.Add(t);
                var sub = $"{Ago(r.Published)}  ·  " + (asset != null ? $"{asset.Name}  ·  {asset.Size / 1048576.0:0} MB" + (asset.Sha256 != null ? "  ·  SHA-256 checked" : "") : "no Windows download: builds from source");
                if (!string.IsNullOrEmpty(r.Name) && r.Name != r.Tag) sub = r.Name + "\n" + sub;
                left.Children.Add(new TextBlock { Text = sub, FontSize = 12, Foreground = (Brush)FindResource("Muted"), Margin = new Thickness(0, 3, 0, 0), TextWrapping = TextWrapping.Wrap });
                g.Children.Add(left);

                var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                var rec = installed.FirstOrDefault(x => string.Equals(x.Tag, r.Tag, StringComparison.OrdinalIgnoreCase));
                if (r.HtmlUrl != null) { var url = r.HtmlUrl; right.Children.Add(Btn("Notes", () => OpenUrl(url), margin: new Thickness(0))); }
                if (rec != null)
                {
                    right.Children.Add(Btn("Open", () => { LeaveDiscover(); Select(config.Profiles.FirstOrDefault(p => string.Equals(p.RunnerDir, rec.Dir, StringComparison.OrdinalIgnoreCase))); }));
                    var un = Btn("Uninstall", async () => await UninstallVersion(rec));
                    Danger(un);
                    un.IsEnabled = !busy;
                    right.Children.Add(un);
                }
                else if (asset != null)
                {
                    var rel = r;
                    var b = Btn("Install", async () => await InstallFork(repo, rel), accent: true);
                    b.IsEnabled = !busy;
                    right.Children.Add(b);
                }
                else
                {
                    var tag = r.Tag;
                    var b = Btn("Build", async () => await BuildFork(repo, tag), accent: true);
                    b.IsEnabled = !busy;
                    right.Children.Add(b);
                }
                Grid.SetColumn(right, 1);
                g.Children.Add(right);
                box.Children.Add(new Border { BorderBrush = (Brush)FindResource("StrokeSoft"), BorderThickness = new Thickness(0, 1, 0, 0), Child = g });
            }
            if (hiddenCount > 0)
                box.Children.Add(new TextBlock { Text = $"{hiddenCount} release(s) hidden: no {Gpu.Label} download for Windows ({(Gpu.Nvidia ? "AMD" : "NVIDIA")}, Intel Arc or Linux only).", FontSize = 12, Foreground = (Brush)FindResource("Faint"), Margin = new Thickness(0, 10, 0, 0) });
            bool publishesPrograms = rels.Any(r => r.Assets.Any(Ships));
            if (!publishesPrograms)
            {
                var foot = new Grid { Margin = new Thickness(0, 12, 0, 0) };
                foot.Children.Add(new TextBlock { Text = rels.Count == 0 ? "No releases: this fork is only available as source." : "This fork publishes no downloads: build the newest commit (git + cargo, several minutes).", FontSize = 12, Foreground = (Brush)FindResource("Faint"), VerticalAlignment = VerticalAlignment.Center });
                var src = Btn("Build latest source", async () => await BuildFork(repo, null), accent: true);
                src.IsEnabled = !busy;
                src.HorizontalAlignment = HorizontalAlignment.Right;
                foot.Children.Add(src);
                box.Children.Add(foot);
            }
            else if (shown.Count == 0)
                box.Children.Add(new TextBlock { Text = $"No {Gpu.Label} download in this fork's recent releases.", FontSize = 12.5, Foreground = (Brush)FindResource("Muted"), Margin = new Thickness(0, 10, 0, 0) });
            return box;
        }

        Progress<(string text, double frac)> JobProgress(string repo)
        {
            var job = new Job();
            jobs[repo] = job;
            forkErrors.Remove(repo);
            return new Progress<(string text, double frac)>(v =>
            {
                job.Text = v.text; job.Frac = v.frac;
                if (job.Label != null) job.Label.Text = v.text;
                if (job.Scale != null) job.Scale.ScaleX = v.frac;
            });
        }

        async Task InstallFork(string repo, ReleaseInfo rel)
        {
            if (jobs.ContainsKey(repo)) return;
            var progress = JobProgress(repo);
            expanded.Add(repo);
            if (page == "Discover") RenderPage();
            ToastMsg($"Downloading {ForkName(repo)} {rel.Tag}");
            try
            {
                var rec = await Task.Run(() => Installer.InstallRelease(repo, rel, config.GameDir, progress, System.Threading.CancellationToken.None));
                Finished(rec, $"{ForkName(repo)} {rel.Tag} installed");
            }
            catch (Exception ex) { forkErrors[repo] = "Install failed: " + ex.Message; ToastMsg(forkErrors[repo], false); }
            finally { jobs.Remove(repo); RenderSide(); if (page == "Discover" || page == "Builds") RenderPage(); }
        }

        async Task BuildFork(string repo, string tag)
        {
            if (jobs.ContainsKey(repo)) return;
            if (MessageBox.Show(this, $"Build {repo} {(tag ?? "(newest commit)")} from source?\n\nEmber clones it from GitHub and runs cargo build, which compiles and runs the project's own build code on this PC. It takes several minutes.", "Ember", MessageBoxButton.OKCancel) != MessageBoxResult.OK) return;
            var progress = JobProgress(repo);
            expanded.Add(repo);
            if (page == "Discover") RenderPage();
            try
            {
                var rec = await Task.Run(() => Installer.BuildFromSource(repo, tag, progress, System.Threading.CancellationToken.None));
                Finished(rec, $"{ForkName(repo)} {rec.Tag} built");
            }
            catch (Exception ex) { forkErrors[repo] = "Build failed: " + ex.Message; ToastMsg(forkErrors[repo], false); }
            finally { jobs.Remove(repo); RenderSide(); if (page == "Discover" || page == "Builds") RenderPage(); }
        }

        void Finished(InstallRecord rec, string msg)
        {
            PlaySound("chime");
            config.SyncInstalls();
            SaveConfig();
            var p = config.Profiles.FirstOrDefault(x => string.Equals(x.RunnerDir, rec.Dir, StringComparison.OrdinalIgnoreCase));
            if (cur == null && p != null) Select(p);
            var done = msg + (rec.Kind == "larp" ? ". The first start translates shaders (20 to 30 minutes)." : ".");
            if (p != null) ToastAct(done, "Play now", () => { if (Busy) return; LeaveDiscover(); Select(p); StartPlay(false); });
            else ToastMsg(done);
        }

        /// For each fork with auto-update on: install its newest full release if it is newer than every installed one.
        async Task AutoUpdate()
        {
            if (snapshot) return;
            foreach (var repo in Store.Installed().Select(r => r.Repo).Distinct(StringComparer.OrdinalIgnoreCase).ToList())
            {
                if (!config.AutoFor(repo) || jobs.ContainsKey(repo)) continue;
                try
                {
                    var rels = await GitHub.Releases(repo, true);
                    var newest = rels.FirstOrDefault(r => !r.Pre && r.Pick() != null);
                    if (newest == null || Store.IsInstalled(repo, newest.Tag)) continue;
                    var installedNewest = Store.Installed(repo).Select(r => rels.FirstOrDefault(x => x.Tag == r.Tag)?.Published ?? DateTime.MinValue).DefaultIfEmpty().Max();
                    if (newest.Published <= installedNewest) continue;
                    if (LarpRunning()) { forkErrors[repo] = $"{newest.Tag} is out; it installs after you close the game."; continue; }
                    await InstallFork(repo, newest);
                }
                catch (Exception ex) { forkErrors[repo] = "Could not check for updates: " + ex.Message; }
            }
            if (page == "Builds") RenderPage();
        }

        // ---------------- PortWatch (AMD builds) ----------------

        PwData pw;
        string pwError;
        string pwSort = "Score";

        async Task LoadPortWatch()
        {
            try { pw = await PortWatch.Fetch(); pwError = null; }
            catch (Exception ex) { pwError = ex.Message; }
            RenderSide();
            if (page == "Discover")
            {
                RenderHero();
                var off = PageScroll.VerticalOffset;
                RenderPage();
                PageScroll.UpdateLayout();
                PageScroll.ScrollToVerticalOffset(off);
            }
        }

        // ---------------- Play ----------------

        void UpdatePlayState()
        {
            UpdateAmbient();
            if (Busy)
            {
                PlayText.Text = "STOP";
                PlayIcon.Data = Geometry.Parse("M0,0 L14,0 L14,14 L0,14 Z");
                PlayBtn.IsEnabled = true;
                bool other = running != null && cur != running;
                StatusText.Text = other ? $"RUNNING: {Label(running).ToUpperInvariant()}" : "RUNNING";
                StatusDot.Fill = (Brush)FindResource("Accent");
                PlayCleanLink.Visibility = Visibility.Collapsed;
                UpdatePresence();
                return;
            }
            UpdatePresence();
            PerfPill.Visibility = Visibility.Collapsed;
            PlayCleanLink.Visibility = Visibility.Collapsed;
            Dispatcher.BeginInvoke(new Action(UpdatePlayCleanLink), System.Windows.Threading.DispatcherPriority.Background);
            PlayText.Text = "PLAY";
            PlayIcon.Data = Geometry.Parse("M0,0 L14,8 L0,16 Z");
            bool gameKind = cur != null && cur.Kind != "custom";
            bool blocked = cur == null || (gameKind && externalRunning);
            PlayBtn.IsEnabled = !blocked;
            if (!NoBuildPage)   // those pages say something of their own there
            {
                StatusText.Text = cur == null ? "NOTHING SELECTED" : gameKind && externalRunning ? "LARP ALREADY RUNNING" : "READY";
                StatusDot.Fill = gameKind && externalRunning ? (Brush)FindResource("Accent") : (Brush)FindResource("Good");
            }
            PlayHint.Text = cur == null ? "" : gameKind && externalRunning ? "Close the running game first" : cur.Kind == "custom" ? "" : "Official releases auto-update · custom builds stay yours";
        }

        void Play_Click(object s, RoutedEventArgs e)
        {
            if (Busy)
            {
                if (MessageBox.Show(this, "Stop the game? Unsaved progress is lost.", "Ember", MessageBoxButton.OKCancel) == MessageBoxResult.OK)
                {
                    stoppedByUser = true;
                    try { proc.Kill(true); } catch { }
                }
                return;
            }
            if (cur == null) return;
            if (config.AutoBackupSaves && cur.Kind != "custom") BackupSaves(null, true, quiet: true);
            try
            {
                var notes = new List<string>();
                ProcessStartInfo psi;
                string log = null;
                if (cur.Kind == "larp")
                {
                    var p = Paths;
                    if (!string.IsNullOrEmpty(config.GameDir) && p.GameDir != config.GameDir) p.GameDir = config.GameDir;
                    psi = Launch.ForLarp(cur, p, notes);
                    log = IOPath.Combine(p.Logs, "play.log");
                }
                else if (cur.Kind == "exe")
                {
                    psi = Launch.ForExe(cur, config.GameDir, notes);
                    var logs = IOPath.Combine(cur.RunnerDir, "logs");
                    Directory.CreateDirectory(logs);
                    log = IOPath.Combine(logs, "play.log");
                }
                else psi = Launch.ForCustom(cur);

                var achNote = Achievements.Prepare(cur, config.AchievementsOn);
                if (achNote != null) notes.Add(achNote);
                if (config.AchievementsOn && Achievements.Supports(cur) && Achievements.Installed() != null)
                {
                    var keyNote = Achievements.FixKey(!config.AchievementsKeyMoved);
                    if (!config.AchievementsKeyMoved) { config.AchievementsKeyMoved = true; SaveConfig(); }
                    if (keyNote != null) notes.Add(keyNote);
                }
                ApplyCleanRun(psi);
                if (playClean && cur.Kind == "larp") Catalog.PauseLoaders(cur.RunnerDir);
                if (playClean && Achievements.Supports(cur)) notes.Add(config.AchievementsOn && Achievements.Installed() != null
                    ? "This run starts without your mods (achievements stay on); your mods stay as they are."
                    : "This run starts without mods; your mods stay as they are.");
                proc = new Process { StartInfo = psi, EnableRaisingEvents = true };
                if (log != null)
                {
                    var fs = new FileStream(log, FileMode.Create, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
                    logWriter = new StreamWriter(fs, new UTF8Encoding(false)) { AutoFlush = true };
                    logWriter.WriteLine($"scarlet: {psi.FileName} {psi.Arguments}");
                    foreach (var kv in psi.Environment.Where(k => k.Key.StartsWith("LARP_", StringComparison.OrdinalIgnoreCase)).OrderBy(k => k.Key))
                        logWriter.WriteLine($"scarlet: {kv.Key}={kv.Value}");
                    foreach (var n in notes) logWriter.WriteLine("scarlet: " + n);
                    var w = logWriter;
                    proc.OutputDataReceived += (o, a) => { if (a.Data != null) lock (w) w.WriteLine(a.Data); };
                    proc.ErrorDataReceived += (o, a) => { if (a.Data != null) lock (w) w.WriteLine(a.Data); };
                }
                proc.Exited += (o, a) => Dispatcher.BeginInvoke(new Action(OnExited));
                proc.Start();
                if (log != null) { proc.BeginOutputReadLine(); proc.BeginErrorReadLine(); }
                started = DateTime.Now;
                running = cur;
                RenderSide();
                foreach (var n in notes) ToastMsg(n, false);
                if (notes.Count == 0) ToastMsg($"Started {Label(cur)}");
                SessionStarted();
                launchHidePending = config.WhilePlaying != "keep";
                ShowLaunchScreen();
                if (!LaunchScreenUp || !launchHidePending) { launchHidePending = false; GameStateChanged(); }
                UpdatePlayState();
                IgnitePlay();
            }
            catch (Exception ex)
            {
                proc = null;
                ToastMsg(ex.Message, false);
            }
        }

        void OnExited()
        {
            int code = 0;
            try { code = proc.ExitCode; } catch { }
            var ran = DateTime.Now - started;
            var ran_ = running ?? cur;
            if (ran_ != null && code != 0 && !stoppedByUser)
                config.LastCrash = new CrashRec { ProfileId = ran_.Id, ExitCode = code, When = DateTime.Now, Seconds = ran.TotalSeconds, Build = ran_.Kind == "larp" ? BuildInfo.Label(ran_.Exe, ran_.RunnerDir) : IOPath.GetFileName(ran_.Exe) };
            else if (ran_ != null && code == 0 && config.LastCrash?.ProfileId == ran_.Id) config.LastCrash = null;
            if (ran_ != null && code != 0 && !stoppedByUser && config.LastCrash?.ProfileId == ran_.Id)
            {
                var crash = config.LastCrash;
                Dispatcher.BeginInvoke(new Action(() => ShowCrashWindow(crash, ran_)), System.Windows.Threading.DispatcherPriority.Background);
            }
            stoppedByUser = false;
            foreach (var r in Store.Installed().Where(r => r.Kind == "larp")) Catalog.ResumeLoaders(r.Dir);
            ResumeAllMods();
            SessionEnded(code);
            GameStateChanged();
            try { if (logWriter != null) lock (logWriter) { logWriter.WriteLine($"scarlet: exit {code} after {ran:hh\\:mm\\:ss}"); logWriter.Dispose(); } } catch { }
            logWriter = null;
            proc = null;
            running = null;
            RenderSide();
            UpdatePlayState();
            ToastMsg(code == 0 ? $"Closed after {ran:h\\:mm\\:ss}" : $"Exited with code {code} after {ran:h\\:mm\\:ss} — see the Log tab", code == 0);
            if (page == "Log") LoadLog(true);
            if (quitAfterGame)
            {
                // The window was closed while the game ran: now that it has ended, finish closing.
                quitAfterGame = false;
                if (config.TrayIcon && tray != null && !reallyQuit) return;   // tray mode: stay in the tray as asked
                reallyQuit = true;
                Close();
            }
        }

        void OnTick()
        {
            tick++;
            if (Busy) PlayHint.Text = running != null && cur != running
                ? $"{Label(running)} is running  ·  {DateTime.Now - started:h\\:mm\\:ss}  ·  Stop closes it"
                : $"Running  ·  {DateTime.Now - started:h\\:mm\\:ss}  ·  pid {proc.Id}";
            if (Busy && tick % 2 == 0) UpdatePerf();
            if (Busy) UpdateMini();
            UpdateDownloadsBadge();
            // Is a game already running outside Ember? Listing every process costs a little, so: every 5 s, and only
            // while Ember is on screen (nobody sees the Play button otherwise).
            if (tick % 5 == 0 && IsVisible && WindowState != WindowState.Minimized)
            {
                bool ext;
                try { ext = !Busy && Process.GetProcessesByName("larp").Length > 0; } catch { ext = false; }
                if (ext != externalRunning) { externalRunning = ext; UpdatePlayState(); }
            }
            if (page == "Log" && FollowLog.IsChecked == true) LoadLog(false);
            if (tick % 3 == 0 && page == "Settings" && DiscordPresence.DiscordRunning() != lastDiscordRunning) { RenderHero(); RenderPage(); }
            if (tick % 60 == 0) _ = LoadPortWatch();
            if (tick % 21600 == 0) _ = CheckSelf(true);    // Ember itself: every 6 hours
            if (tick % 1800 == 0) _ = AutoUpdate();
        }

        // ---------------- Log ----------------

        long lastLogLen = -1;

        string LogPath => LogPathOf(cur);

        static string LogPathOf(Profile p) => p == null || p.Kind == "custom" ? null
            : p.Kind == "larp" ? IOPath.Combine(RunnerPaths.For(p.RunnerDir).Logs, "play.log") : ExeLog(IOPath.Combine(p.RunnerDir, "logs"));

        /// "larp-amd amd-4.6.1": the fork and version of a build, or a program profile's name.
        string Label(Profile p) => p == null ? "" : p.ForkId != null ? $"{ForkName(p.ForkId)} {p.Tag}" : p.Name;

        /// A start script writes the engine's own log (*-runtime.log) beside play.log: show whichever is newer.
        static string ExeLog(string dir)
        {
            var play = IOPath.Combine(dir, "play.log");
            try
            {
                var rt = Directory.Exists(dir) ? new DirectoryInfo(dir).GetFiles("*-runtime.log").OrderByDescending(f => f.LastWriteTimeUtc).FirstOrDefault() : null;
                if (rt != null && (!File.Exists(play) || rt.LastWriteTimeUtc >= File.GetLastWriteTimeUtc(play).AddSeconds(-30))) return rt.FullName;
            }
            catch { }
            return play;
        }

        void LoadLog(bool force)
        {
            var path = LogPath;
            if (path == null || !File.Exists(path)) { LogBox.Text = path == null ? "Program profiles have no log." : "No log yet. Play writes logs\\play.log."; lastLogLen = -1; return; }
            try
            {
                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                if (!force && fs.Length == lastLogLen) return;
                lastLogLen = fs.Length;
                const int max = 400_000;
                fs.Seek(Math.Max(0, fs.Length - max), SeekOrigin.Begin);
                using var sr = new StreamReader(fs, Encoding.UTF8);
                var text = sr.ReadToEnd();
                if (fs.Length > max) text = "…" + text.Substring(text.IndexOf('\n') + 1);
                LogBox.Text = text;
                if (FollowLog.IsChecked == true) LogBox.ScrollToEnd();
            }
            catch (Exception ex) { LogBox.Text = ex.Message; }
        }

        void OpenFolder(string path)
        {
            try
            {
                if (Directory.Exists(path)) Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
                else ToastMsg("Folder does not exist yet", false);
            }
            catch (Exception ex) { ToastMsg(ex.Message, false); }
        }

        void OpenLogs_Click(object s, RoutedEventArgs e) { var l = LogPath; if (l != null) OpenFolder(IOPath.GetDirectoryName(l)); }
        void OpenRunner_Click(object s, RoutedEventArgs e) { if (cur != null) OpenFolder(cur.Kind == "custom" ? IOPath.GetDirectoryName(cur.Exe) : cur.RunnerDir); }
        void OpenData_Click(object s, RoutedEventArgs e) { if (Paths != null) OpenFolder(Paths.DataDir); }
    }
}
