using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using IOPath = System.IO.Path;

namespace Ember
{
    /// One Ember at a time: a second start (a taskbar or desktop "Play" shortcut) hands its arguments to the one
    /// already open and quits.
    public static class SingleInstance
    {
        const string Name = "Ember.Launcher.HeavyFeetDev";
        static Mutex mutex;

        /// True when another Ember is running and took the arguments (then this one should quit).
        public static bool Forward(string[] args)
        {
            mutex = new Mutex(true, Name, out bool first);
            if (first) return false;
            try
            {
                using var pipe = new NamedPipeClientStream(".", Name, PipeDirection.Out);
                pipe.Connect(2000);
                var bytes = Encoding.UTF8.GetBytes(string.Join("\n", args.DefaultIfEmpty("--show")));
                pipe.Write(bytes, 0, bytes.Length);
                return true;
            }
            catch { return false; }   // the other one did not answer: start normally
        }

        /// Listens for arguments from later starts and hands them to the UI thread.
        public static void Listen(Action<string[]> onArgs)
        {
            var t = new Thread(() =>
            {
                while (true)
                {
                    try
                    {
                        using var server = new NamedPipeServerStream(Name, PipeDirection.In, 1);
                        server.WaitForConnection();
                        using var ms = new MemoryStream();
                        server.CopyTo(ms);
                        var args = Encoding.UTF8.GetString(ms.ToArray()).Split('\n', StringSplitOptions.RemoveEmptyEntries);
                        onArgs(args);
                    }
                    catch { Thread.Sleep(500); }
                }
            }) { IsBackground = true, Name = "Ember pipe" };
            t.Start();
        }
    }

    public class GfxPreset
    {
        public string Name { get; set; }
        public Dictionary<string, string> Values { get; set; } = new Dictionary<string, string>();
    }

    public partial class MainWindow
    {
        // ================= play from the taskbar and desktop =================

        void InitLaunchpad()
        {
            if (snapshot) return;
            SingleInstance.Listen(args => Dispatcher.BeginInvoke(new Action(() => HandleArgs(args, fromOutside: true))));
            UpdateJumpList();
            InitScrollFade();
            InitPlayRing();
        }

        /// --play <profile id | owner/repo>: select that build and play it; anything else just brings Ember forward.
        void HandleArgs(string[] args, bool fromOutside)
        {
            if (fromOutside)
            {
                if (!IsVisible) Show();
                if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
                Activate();
            }
            int i = Array.IndexOf(args, "--play");
            if (i < 0 || i + 1 >= args.Length) return;
            var key = args[i + 1];
            var p = config.Profiles.FirstOrDefault(x => x.Id == key)
                 ?? config.Profiles.Where(x => string.Equals(x.ForkId, key, StringComparison.OrdinalIgnoreCase)).OrderByDescending(x => x.Tag).FirstOrDefault();
            if (p == null) { ToastMsg("That build is no longer installed", false); return; }
            LeaveDiscover();
            Select(p);
            if (Busy) { ToastMsg($"{Label(running)} is already running", false); return; }
            Play_Click(null, null);
        }

        string jumpKey;

        /// Right-click Ember on the taskbar: "Play <build>" for each installed build, most recently played first.
        void UpdateJumpList()
        {
            if (snapshot) return;
            try
            {
                var exe = Environment.ProcessPath;
                var order = config.RecentProfiles().Take(8).ToList();
                var key = exe + "|" + string.Join("|", order.Select(p => p.Id + Label(p)));
                if (key == jumpKey) return;
                jumpKey = key;
                var jl = new System.Windows.Shell.JumpList { ShowRecentCategory = false, ShowFrequentCategory = false };
                foreach (var p in order)
                    jl.JumpItems.Add(new System.Windows.Shell.JumpTask
                    {
                        Title = $"Play {Label(p)}", Description = $"Start {Label(p)} with Ember", CustomCategory = "Play",
                        ApplicationPath = exe, Arguments = $"--play {p.Id}", IconResourcePath = exe, IconResourceIndex = 0,
                    });
                System.Windows.Shell.JumpList.SetJumpList(Application.Current, jl);
                jl.Apply();
            }
            catch { }
        }

        /// A desktop shortcut that starts this build through Ember.
        void CreateDesktopShortcut(Profile p)
        {
            try
            {
                var exe = Environment.ProcessPath;
                var name = Regex.Replace($"Play {Label(p)}", @"[\\/:*?""<>|]", "-");
                var path = IOPath.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), name + ".lnk");
                var shellType = Type.GetTypeFromProgID("WScript.Shell");
                dynamic shell = Activator.CreateInstance(shellType);
                dynamic lnk = shell.CreateShortcut(path);
                lnk.TargetPath = exe;
                lnk.Arguments = $"--play {p.Id}";
                lnk.WorkingDirectory = IOPath.GetDirectoryName(exe);
                lnk.IconLocation = exe + ",0";
                lnk.Description = $"Start {Label(p)} with Ember";
                lnk.Save();
                Marshal.FinalReleaseComObject(lnk); Marshal.FinalReleaseComObject(shell);
                ToastMsg($"Shortcut \"{name}\" is on your desktop");
            }
            catch (Exception ex) { ToastMsg("Could not make the shortcut: " + ex.Message, false); }
        }

        // ================= graphics presets =================

        static readonly GfxPreset[] BuiltInPresets =
        {
            new GfxPreset { Name = "Performance", Values = new Dictionary<string, string> { ["upscaler"] = "fsr", ["upscaler_mode"] = "performance", ["upscaler_sharpening"] = "0.6", ["motion_blur"] = "off" } },
            new GfxPreset { Name = "Balanced", Values = new Dictionary<string, string> { ["upscaler"] = "fsr", ["upscaler_mode"] = "balanced", ["upscaler_sharpening"] = "0.5", ["motion_blur"] = "off" } },
            new GfxPreset { Name = "Quality", Values = new Dictionary<string, string> { ["upscaler"] = "fsr", ["upscaler_mode"] = "quality", ["upscaler_sharpening"] = "0.4" } },
        };

        static string PresetKey(Profile p) => p.ForkId ?? p.Id;

        List<GfxPreset> UserPresets(Profile p)
        {
            if (!config.Presets.TryGetValue(PresetKey(p), out var list)) config.Presets[PresetKey(p)] = list = new List<GfxPreset>();
            return list;
        }

        string SettingsIniOf(Profile p)
        {
            if (p == null) return null;
            if (p.Kind == "larp") return RunnerPaths.For(p.RunnerDir).SettingsIni;
            return ExeEngine.Of(p) != null ? ExeEngine.Paths(p).SettingsIni : null;
        }

        /// The preset the current settings match (all of its values), or null.
        string ActivePreset(Profile p, IniDoc doc = null)
        {
            try
            {
                doc ??= IniDoc.Load(SettingsIniOf(p));
                string Val(string k) => doc.Entries.FirstOrDefault(e => e.Key == k)?.Value;
                foreach (var pr in UserPresets(p).Concat(BuiltInPresets))
                {
                    var usable = pr.Values.Where(kv => doc.Entries.Any(e => e.Key == kv.Key)).ToList();
                    if (usable.Count > 0 && usable.All(kv => string.Equals(Val(kv.Key), kv.Value, StringComparison.OrdinalIgnoreCase))) return pr.Name;
                }
            }
            catch { }
            return null;
        }

        FrameworkElement PresetsCard(IniDoc doc)
        {
            var prof = cur;
            var active = ActivePreset(prof, doc);
            var wrap = new WrapPanel();
            void Apply(GfxPreset pr)
            {
                int n = 0;
                foreach (var kv in pr.Values)
                {
                    var en = doc.Entries.FirstOrDefault(e => e.Key == kv.Key);
                    if (en == null || (!en.FreeForm && !en.Values.Contains(kv.Value, StringComparer.OrdinalIgnoreCase))) continue;
                    doc.Set(kv.Key, kv.Value); n++;
                }
                PlaySound("tick");
                ToastMsg(n > 0 ? $"{pr.Name}: {n} setting(s) applied" : $"{pr.Name}: nothing in it applies to this build", n > 0);
                RenderHero(); RenderPage();
            }
            FrameworkElement Chip(GfxPreset pr, bool user)
            {
                bool on = pr.Name == active;
                var b = Btn((on ? "● " : "") + pr.Name, () => Apply(pr), accent: on);
                b.ToolTip = string.Join("\n", pr.Values.Select(kv => $"{IniDoc.Pretty(kv.Key)}: {kv.Value}")) + (user ? "\nRight-click to delete" : "");
                if (user) b.MouseRightButtonUp += (s, e) => { UserPresets(prof).Remove(pr); SaveConfig(); ToastMsg($"Preset {pr.Name} deleted"); RenderPage(); };
                return b;
            }
            foreach (var pr in BuiltInPresets) wrap.Children.Add(Chip(pr, false));
            foreach (var pr in UserPresets(prof)) wrap.Children.Add(Chip(pr, true));
            var name = new TextBox { Width = 160, VerticalContentAlignment = VerticalAlignment.Center, ToolTip = "Name for a preset of your current picture settings" };
            var nameHint = new TextBlock { Text = "Preset name…", Foreground = (Brush)FindResource("Faint"), FontSize = 13, Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
            name.TextChanged += (s, e) => nameHint.Visibility = name.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            var nameBox = new Grid { Margin = new Thickness(10, 0, 6, 0) };
            nameBox.Children.Add(name); nameBox.Children.Add(nameHint);
            var save = Btn("Save current", () =>
            {
                var n = name.Text.Trim();
                if (n.Length == 0) { ToastMsg("Type a name for the preset first", false); return; }
                var vals = doc.Entries.Where(e => e.Section == "picture" && e.Key != "language").ToDictionary(e => e.Key, e => e.Value);
                UserPresets(prof).RemoveAll(x => string.Equals(x.Name, n, StringComparison.OrdinalIgnoreCase));
                UserPresets(prof).Add(new GfxPreset { Name = n, Values = vals });
                SaveConfig(); ToastMsg($"Saved preset {n}"); RenderPage();
            });
            wrap.Children.Add(nameBox); wrap.Children.Add(save);
            return Card("Presets", (active != null ? $"Now: {active}. " : "Your settings don't match a preset. ") + "Presets set the upscaler and a few picture options in one click; your own presets keep every picture setting. Each session's preset shows on the Stats tab.", wrap);
        }

        // ================= what's new and new builds =================

        /// A release's notes as readable text: headings bold, bullets, links shown as their text; at most `lines`.
        FrameworkElement Notes(string md, int lines)
        {
            var sp = new StackPanel();
            if (string.IsNullOrWhiteSpace(md)) { sp.Children.Add(new TextBlock { Text = "This release has no notes.", Foreground = (Brush)FindResource("Muted"), FontSize = 12.5 }); return sp; }
            int shown = 0;
            foreach (var raw in md.Replace("\r", "").Split('\n'))
            {
                var line = raw.TrimEnd();
                if (line.Trim().Length == 0 || Regex.IsMatch(line, @"^\s*(<!--|---+\s*$|\|)")) continue;
                if (shown >= lines) { sp.Children.Add(new TextBlock { Text = "…", Foreground = (Brush)FindResource("Faint") }); break; }
                line = Regex.Replace(line, @"!\[[^\]]*\]\([^)]*\)", "");
                line = Regex.Replace(line, @"\[([^\]]+)\]\([^)]*\)", "$1");
                line = Regex.Replace(line, @"<[^>]+>", "");
                line = line.Replace("**", "").Replace("__", "").Replace("`", "");
                var h = Regex.Match(line, @"^\s*#{1,6}\s*(.*)$");
                var b = Regex.Match(line, @"^(\s*)[-*+]\s+(.*)$");
                TextBlock t;
                if (h.Success) t = new TextBlock { Text = h.Groups[1].Value, FontWeight = FontWeights.SemiBold, FontSize = 13.5, Margin = new Thickness(0, shown == 0 ? 0 : 8, 0, 2) };
                else if (b.Success) t = new TextBlock { Text = "•  " + b.Groups[2].Value, FontSize = 12.5, Foreground = (Brush)FindResource("Muted"), Margin = new Thickness(b.Groups[1].Value.Length > 1 ? 26 : 10, 1, 0, 1) };
                else t = new TextBlock { Text = line.Trim(), FontSize = 12.5, Foreground = (Brush)FindResource("Muted"), Margin = new Thickness(0, 1, 0, 1) };
                if (t.Text.Trim().Length == 0) continue;
                t.TextWrapping = TextWrapping.Wrap;
                sp.Children.Add(t);
                shown++;
            }
            return sp;
        }

        readonly HashSet<string> notesOpen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        /// On a build's page: what's new in this version, and a newer release if one is out.
        void WhatsNewCards()
        {
            if (cur?.ForkId == null || !IsRepo(cur.ForkId)) return;
            var rels = GitHub.Cached(cur.ForkId);
            if (rels == null) { _ = GitHub.Releases(cur.ForkId).ContinueWith(t => { if (!t.IsFaulted && page == "Builds") RenderPage(); }, TaskScheduler.FromCurrentSynchronizationContext()); return; }
            var mine = rels.FirstOrDefault(r => r.Tag == cur.Tag);
            var newest = rels.FirstOrDefault(r => !r.Pre && r.Pick() != null);
            var installed = Store.Installed(cur.ForkId).Select(r => r.Tag).ToHashSet();
            if (newest != null && !installed.Contains(newest.Tag) && newest.Published > (mine?.Published ?? DateTime.MinValue))
            {
                var repo = cur.ForkId; var rel = newest;
                var body = new StackPanel();
                body.Children.Add(Notes(rel.Body, 10));
                Page.Children.Add(Card($"{rel.Tag} is out", $"Released {Ago(rel.Published.ToLocalTime())}. It installs beside your current version; saves and settings carry over.", body,
                    Btn("Install " + rel.Tag, async () => await InstallFork(repo, rel), accent: true)));
            }
            if (mine != null)
            {
                var key = cur.ForkId + "@" + mine.Tag;
                bool isNew = !config.SeenNotes.Contains(key);
                bool open = isNew || notesOpen.Contains(key);
                var body = open ? Notes(mine.Body, isNew ? 14 : 40) : null;
                var action = Btn(open ? "Hide" : "Show", () => { if (!config.SeenNotes.Contains(key)) config.SeenNotes.Add(key); if (open) notesOpen.Remove(key); else notesOpen.Add(key); SaveConfig(); RenderPage(); });
                var title = isNew ? $"What's new in {mine.Tag}  ·  NEW" : $"What's new in {mine.Tag}";
                Page.Children.Add(Card(title, mine.HtmlUrl != null ? "From the fork's release on GitHub." : null, body, action));
            }
        }

        /// PortWatch builds Ember has not shown you yet (the first run takes everything as seen).
        int NewBuildCount()
        {
            if (pw == null) return 0;
            var names = pw.Builds.Where(b => b.IsAmd && IsRepo(b.Repo)).Select(b => b.Repo.ToLowerInvariant()).Distinct().ToList();
            if (config.SeenBuilds.Count == 0 && names.Count > 0) { config.SeenBuilds.AddRange(names); SaveConfig(); return 0; }
            return names.Count(n => !config.SeenBuilds.Contains(n));
        }

        bool IsNewBuild(string repo) => repo != null && config.SeenBuilds.Count > 0 && !config.SeenBuilds.Contains(repo.ToLowerInvariant());

        void MarkBuildsSeen()
        {
            if (pw == null) return;
            bool changed = false;
            foreach (var r in pw.Builds.Where(b => b.IsAmd && IsRepo(b.Repo)).Select(b => b.Repo.ToLowerInvariant()).Distinct())
                if (!config.SeenBuilds.Contains(r)) { config.SeenBuilds.Add(r); changed = true; }
            if (changed) SaveConfig();
        }

        // ================= screenshots =================

        [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr hWnd, int id, uint mods, uint vk);
        [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr hWnd, int id);
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool GetMonitorInfo(IntPtr mon, ref MonitorInfo info);
        [StructLayout(LayoutKind.Sequential)] struct RectI { public int L, T, R, B; }
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] struct MonitorInfo { public int Size; public RectI Monitor, Work; public uint Flags; }
        const int ShotHotkey = 0xE3B1;
        bool hotkeyOn;
        HwndSource hwndSource;

        string ShotDir(Profile p) => p?.ForkId != null ? IOPath.Combine(Store.ForkDir(p.ForkId), "screenshots") : IOPath.Combine(AppContext.BaseDirectory, "screenshots");

        /// The screenshot key works while a game started from Ember runs.
        void UpdateShotKey()
        {
            try
            {
                var h = new WindowInteropHelper(this).Handle;
                if (h == IntPtr.Zero || snapshot) return;
                if (hwndSource == null) { hwndSource = HwndSource.FromHwnd(h); hwndSource.AddHook(ShotHook); }
                bool want = Busy && config.ScreenshotKey != "off";
                if (want == hotkeyOn) return;
                if (want)
                {
                    uint mods = config.ScreenshotKey.StartsWith("Ctrl+") ? 2u : 0u;
                    var keyName = config.ScreenshotKey.Replace("Ctrl+", "");
                    uint vk = (uint)KeyInterop.VirtualKeyFromKey((Key)Enum.Parse(typeof(Key), keyName));
                    hotkeyOn = RegisterHotKey(h, ShotHotkey, mods | 0x4000 /* no repeat */, vk);
                }
                else { UnregisterHotKey(h, ShotHotkey); hotkeyOn = false; }
            }
            catch { }
        }

        IntPtr ShotHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == 0x0312 && wParam.ToInt32() == ShotHotkey) { handled = true; TakeShot(); }
            return IntPtr.Zero;
        }

        /// Captures the screen the game is on (it runs borderless, so the screen is the game) into the fork's folder.
        void TakeShot()
        {
            try
            {
                var mon = MonitorFromWindow(GetForegroundWindow(), 2);
                var mi = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
                if (!GetMonitorInfo(mon, ref mi)) return;
                int w = mi.Monitor.R - mi.Monitor.L, h = mi.Monitor.B - mi.Monitor.T;
                using var bmp = new System.Drawing.Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format24bppRgb);
                using (var g = System.Drawing.Graphics.FromImage(bmp)) g.CopyFromScreen(mi.Monitor.L, mi.Monitor.T, 0, 0, new System.Drawing.Size(w, h));
                var dir = ShotDir(running ?? cur);
                Directory.CreateDirectory(dir);
                var file = IOPath.Combine(dir, $"{DateTime.Now:yyyy-MM-dd_HH-mm-ss}.png");
                bmp.Save(file, System.Drawing.Imaging.ImageFormat.Png);
                PlaySound("shutter");
                if (page == "Gallery") RenderPage();
            }
            catch { }
        }

        /// Pictures of this fork: Ember's own captures and the build's, plus Xbox Game Bar captures of the game.
        List<FileInfo> Shots(Profile p)
        {
            var list = new List<FileInfo>();
            void Add(string dir, Func<FileInfo, bool> keep = null)
            {
                try
                {
                    if (!Directory.Exists(dir)) return;
                    foreach (var f in new DirectoryInfo(dir).EnumerateFiles("*.*", SearchOption.TopDirectoryOnly))
                        if (Regex.IsMatch(f.Extension, @"^\.(png|jpe?g|jxr|bmp)$", RegexOptions.IgnoreCase) && (keep == null || keep(f))) list.Add(f);
                }
                catch { }
            }
            Add(ShotDir(p));
            var exeName = IOPath.GetFileNameWithoutExtension(p.Exe ?? "");
            Add(IOPath.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "Captures"),
                f => f.Name.Contains(exeName, StringComparison.OrdinalIgnoreCase) || f.Name.Contains("Grand Theft Auto", StringComparison.OrdinalIgnoreCase));
            return list.GroupBy(f => f.FullName).Select(g => g.First()).OrderByDescending(f => f.LastWriteTime).ToList();
        }

        void RenderGallery()
        {
            var shots = Shots(cur);
            var keyText = config.ScreenshotKey == "off" ? "Turn on a screenshot key in Settings to capture the game." : $"Press {config.ScreenshotKey} while playing to capture the game.";
            var actions = new StackPanel { Orientation = Orientation.Horizontal };
            actions.Children.Add(Btn("Open folder", () => { Directory.CreateDirectory(ShotDir(cur)); OpenFolder(ShotDir(cur)); }));
            Page.Children.Add(Card($"Screenshots  ·  {shots.Count}", keyText + " Xbox Game Bar captures of the game show here too.", null, actions));
            if (shots.Count == 0)
            {
                Page.Children.Add(config.ScreenshotKey == "off"
                    ? EmptyArt("No screenshots yet", "Turn on a screenshot key and capture the game while you play. Xbox Game Bar captures show here too.", "Choose a key", () => Settings_Click(null, null))
                    : EmptyArt("No screenshots yet", $"Press {config.ScreenshotKey} while playing and your shots land here, ready to open, copy or share.", "Play now", () => { if (!Busy) StartPlay(false); }));
                return;
            }
            var grid = new UniformGrid { Columns = 3 };
            foreach (var f in shots.Take(48))
            {
                var file = f;
                var img = new Image { Stretch = Stretch.UniformToFill };
                try { var b = new BitmapImage(); b.BeginInit(); b.CacheOption = BitmapCacheOption.OnLoad; b.DecodePixelWidth = 420; b.UriSource = new Uri(file.FullName); b.EndInit(); b.Freeze(); img.Source = b; }
                catch { continue; }
                var tile = new Border { CornerRadius = new CornerRadius(12), Height = 170, Margin = new Thickness(0, 0, 10, 10), ClipToBounds = true, Cursor = Cursors.Hand, Background = (Brush)FindResource("Card"), BorderThickness = new Thickness(1) };
                tile.Child = new Grid { Children = { img, new Border { VerticalAlignment = VerticalAlignment.Bottom, Background = new LinearGradientBrush(Color.FromArgb(0, 0, 0, 0), Color.FromArgb(0xB0, 0, 0, 0), 90), Padding = new Thickness(10, 14, 10, 7), Child = new TextBlock { Text = file.LastWriteTime.ToString("MMM d, HH:mm"), FontSize = 11.5, Foreground = Brushes.White } } } };
                tile.Clip = null;
                HoverGlow(tile);
                tile.MouseLeftButtonUp += (s, e) => OpenViewer(shots, shots.IndexOf(file));
                grid.Children.Add(tile);
            }
            Page.Children.Add(grid);
        }

        Grid viewer;

        /// Full-window picture viewer: arrows or the keyboard to move, Esc to close.
        void OpenViewer(List<FileInfo> shots, int index)
        {
            viewer?.Children.Clear();
            if (viewer == null) { viewer = new Grid { Background = new SolidColorBrush(Color.FromArgb(0xF0, 4, 4, 7)) }; Grid.SetColumnSpan(viewer, 2); RootGrid.Children.Add(viewer); }
            viewer.Visibility = Visibility.Visible;
            var img = new Image { Stretch = Stretch.Uniform, Margin = new Thickness(40, 50, 40, 70) };
            var caption = new TextBlock { Foreground = (Brush)FindResource("Muted"), FontSize = 12.5, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 26) };
            void Show(int i)
            {
                index = (i + shots.Count) % shots.Count;
                try { var b = new BitmapImage(); b.BeginInit(); b.CacheOption = BitmapCacheOption.OnLoad; b.DecodePixelWidth = 2560; b.UriSource = new Uri(shots[index].FullName); b.EndInit(); b.Freeze(); img.Source = b; }
                catch { img.Source = null; }
                caption.Text = $"{index + 1} / {shots.Count}   ·   {shots[index].LastWriteTime:ddd MMM d, HH:mm}   ·   {shots[index].Name}   ·   ← → to move, Esc to close";
            }
            var bar = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 46, 40, 0) };
            bar.Children.Add(Btn("Show in folder", () => Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{shots[index].FullName}\"") { UseShellExecute = true })));
            bar.Children.Add(Btn("Copy", () => { try { Clipboard.SetImage((BitmapSource)img.Source); ToastMsg("Copied"); } catch { } }));
            bar.Children.Add(Btn("Close", CloseViewer));
            var prev = Btn("‹", () => Show(index - 1)); prev.HorizontalAlignment = HorizontalAlignment.Left; prev.VerticalAlignment = VerticalAlignment.Center; prev.Margin = new Thickness(16, 0, 0, 0); prev.FontSize = 22;
            var next = Btn("›", () => Show(index + 1)); next.HorizontalAlignment = HorizontalAlignment.Right; next.VerticalAlignment = VerticalAlignment.Center; next.Margin = new Thickness(0, 0, 16, 0); next.FontSize = 22;
            viewer.Children.Add(img); viewer.Children.Add(caption); viewer.Children.Add(bar);
            if (shots.Count > 1) { viewer.Children.Add(prev); viewer.Children.Add(next); }
            viewerStep = d => Show(index + d);
            Show(index);
            Focus();
        }

        Action<int> viewerStep;

        void CloseViewer() { if (viewer != null) viewer.Visibility = Visibility.Collapsed; viewerStep = null; }

        // ================= Now Playing mini bar =================

        Window mini;
        TextBlock miniTitle, miniInfo;
        bool hiddenForGame;

        /// While a game runs: leave Ember as it is, minimize it, or swap it for a small glass bar.
        void GameStateChanged()
        {
            if (snapshot) return;
            UpdateShotKey();
            if (Busy)
            {
                if (config.WhilePlaying == "minimize" && WindowState != WindowState.Minimized) { WindowState = WindowState.Minimized; hiddenForGame = true; }
                else if (config.WhilePlaying == "minibar") { ShowMini(); if (IsVisible) { Hide(); hiddenForGame = true; } }
            }
            else
            {
                if (mini != null) { mini.Close(); mini = null; }
                if (hiddenForGame && !quitAfterGame)
                {
                    hiddenForGame = false;
                    if (!IsVisible) Show();
                    if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
                }
            }
        }

        void ShowMini()
        {
            if (mini != null) return;
            miniTitle = new TextBlock { FontSize = 13.5, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, TextTrimming = TextTrimming.CharacterEllipsis };
            miniInfo = new TextBlock { FontSize = 11.5, Foreground = (Brush)FindResource("Muted"), Margin = new Thickness(0, 2, 0, 0) };
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 10, 0) };
            text.Children.Add(miniTitle); text.Children.Add(miniInfo);
            var open = Btn("Ember", () => { mini?.Close(); mini = null; hiddenForGame = false; Show(); Activate(); });
            var stop = Btn("Stop", () => { if (Busy) { stoppedByUser = true; try { proc.Kill(true); } catch { } } }, accent: true);
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var dot = new Ellipse { Width = 9, Height = 9, Fill = (Brush)FindResource("Good"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 0, 0) };
            g.Children.Add(dot);
            Grid.SetColumn(text, 1); g.Children.Add(text);
            var btns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
            btns.Children.Add(open); btns.Children.Add(stop);
            Grid.SetColumn(btns, 2); g.Children.Add(btns);
            var card = new Border
            {
                CornerRadius = new CornerRadius(16), BorderThickness = new Thickness(1), Child = g, Margin = new Thickness(12),
                Background = new LinearGradientBrush(Color.FromArgb(0xF0, 0x22, 0x22, 0x2D), Color.FromArgb(0xEC, 0x12, 0x12, 0x19), 90),
                BorderBrush = new LinearGradientBrush(Color.FromArgb(0x50, 255, 255, 255), Color.FromArgb(0x14, 255, 255, 255), 90),
                Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 24, ShadowDepth = 6, Opacity = 0.5, Color = Colors.Black },
            };
            mini = new Window
            {
                Width = 440, Height = 92, WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent,
                ResizeMode = ResizeMode.NoResize, ShowInTaskbar = true, Title = "Ember · playing", Content = card, Icon = Icon,
                Left = SystemParameters.WorkArea.Right - 460, Top = SystemParameters.WorkArea.Bottom - 112,
            };
            card.MouseLeftButtonDown += (s, e) => { try { mini.DragMove(); } catch { } };
            UpdateMini();
            mini.Show();
        }

        void UpdateMini()
        {
            if (mini == null || !Busy) return;
            miniTitle.Text = $"Playing {Label(running)}";
            var fps = PerfFps?.Text;
            miniInfo.Text = $"{DateTime.Now - started:h\\:mm\\:ss}" + (PerfPill.Visibility == Visibility.Visible && fps != null && fps != "--" ? $"  ·  {fps} fps  ·  {PerfDetail.Text}" : "");
        }

        // ================= downloads =================

        /// Everything downloading now: installs, mods, components and Ember's own update.
        List<(string name, string text, double frac)> ActiveDownloads()
        {
            var list = new List<(string, string, double)>();
            foreach (var kv in jobs) list.Add((ForkName(kv.Key), kv.Value.Text, kv.Value.Frac));
            foreach (var id in catalogBusy.Where(x => !x.StartsWith("rel:"))) list.Add((id, "Installing mod", -1));
            if (fetching) list.Add(("AMD FSR and DirectX 12 runtime", "Downloading", -1));
            if (selfDownloading) list.Add(($"Ember {selfLatest?.Tag}", $"Downloading · {selfFrac:P0}", selfFrac));
            return list;
        }

        Grid downloadsLayer;

        void ToggleDownloads()
        {
            if (downloadsLayer?.Visibility == Visibility.Visible) { downloadsLayer.Visibility = Visibility.Collapsed; return; }
            if (downloadsLayer == null)
            {
                downloadsLayer = new Grid { Background = Brushes.Transparent };
                Grid.SetColumnSpan(downloadsLayer, 2);
                downloadsLayer.MouseLeftButtonDown += (s, e) => { if (e.OriginalSource == downloadsLayer) downloadsLayer.Visibility = Visibility.Collapsed; };
                RootGrid.Children.Add(downloadsLayer);
            }
            downloadsLayer.Visibility = Visibility.Visible;
            DrawDownloads();
        }

        void DrawDownloads()
        {
            if (downloadsLayer == null || downloadsLayer.Visibility != Visibility.Visible) return;
            downloadsLayer.Children.Clear();
            var sp = new StackPanel();
            sp.Children.Add(new TextBlock { Text = "Downloads", FontSize = 16, FontWeight = FontWeights.SemiBold, FontFamily = (FontFamily)FindResource("DisplayFont"), Margin = new Thickness(0, 0, 0, 10) });
            var items = ActiveDownloads();
            if (items.Count == 0) sp.Children.Add(new TextBlock { Text = "Nothing is downloading.", Foreground = (Brush)FindResource("Muted"), FontSize = 12.5 });
            foreach (var (name, text, frac) in items)
            {
                var row = new Grid { Margin = new Thickness(0, 4, 0, 8) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.Children.Add(Ring(frac, 34));
                var t = new StackPanel { Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
                t.Children.Add(new TextBlock { Text = name, FontSize = 13, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
                t.Children.Add(new TextBlock { Text = text, FontSize = 11.5, Foreground = (Brush)FindResource("Muted"), TextTrimming = TextTrimming.CharacterEllipsis });
                Grid.SetColumn(t, 1); row.Children.Add(t);
                sp.Children.Add(row);
            }
            var card = Glass(new Border { CornerRadius = new CornerRadius(16), BorderThickness = new Thickness(1), Padding = new Thickness(18, 16, 18, 10), Width = 320, Child = sp, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(18, 0, 0, 120) });
            card.BorderBrush = new LinearGradientBrush(Color.FromArgb(0x50, 255, 255, 255), Color.FromArgb(0x14, 255, 255, 255), 90);
            card.Background = new LinearGradientBrush(Color.FromArgb(0xF0, 0x22, 0x22, 0x2D), Color.FromArgb(0xEC, 0x12, 0x12, 0x19), 90);
            downloadsLayer.Children.Add(card);
        }

        /// A progress ring; an unknown amount spins slowly.
        FrameworkElement Ring(double frac, double size)
        {
            var g = new Grid { Width = size, Height = size };
            g.Children.Add(new Ellipse { Stroke = new SolidColorBrush(Color.FromArgb(0x30, 255, 255, 255)), StrokeThickness = 3 });
            double f = frac < 0 ? 0.28 : Math.Clamp(frac, 0, 0.9999);
            double r = (size - 3) / 2, c = size / 2, a = f * 2 * Math.PI;
            var end = new Point(c + r * Math.Sin(a), c - r * Math.Cos(a));
            var fig = new PathFigure { StartPoint = new Point(c, c - r) };
            fig.Segments.Add(new ArcSegment(end, new Size(r, r), 0, f > 0.5, SweepDirection.Clockwise, true));
            var path = new System.Windows.Shapes.Path { Data = new PathGeometry(new[] { fig }), Stroke = (Brush)FindResource("AccentGrad"), StrokeThickness = 3, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, RenderTransformOrigin = new Point(0.5, 0.5) };
            if (frac < 0 && !snapshot && !ReducedMotion) { var rot = new RotateTransform(); path.RenderTransform = rot; rot.BeginAnimation(RotateTransform.AngleProperty, Slow(new DoubleAnimation(0, 360, TimeSpan.FromSeconds(1.2)) { RepeatBehavior = RepeatBehavior.Forever })); }
            g.Children.Add(path);
            if (frac >= 0) g.Children.Add(new TextBlock { Text = $"{frac * 100:0}", FontSize = 10, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Foreground = (Brush)FindResource("Muted") });
            return g;
        }

        void UpdateDownloadsBadge()
        {
            int n = ActiveDownloads().Count;
            DownloadsBadge.Visibility = n > 0 ? Visibility.Visible : Visibility.Collapsed;
            DownloadsBadgeText.Text = n.ToString();
            UpdateTaskbarProgress();
            DrawDownloads();
        }

        // ================= Play ring, scrollbars, header title =================

        Border playRing;
        RotateTransform playRingTurn;

        /// A light that travels slowly around the Play button's edge.
        void InitPlayRing()
        {
            var brush = new LinearGradientBrush { StartPoint = new Point(0, 0.5), EndPoint = new Point(1, 0.5) };
            brush.GradientStops.Add(new GradientStop(Color.FromArgb(0, 255, 220, 180), 0.0));
            brush.GradientStops.Add(new GradientStop(Color.FromArgb(0, 255, 220, 180), 0.38));
            brush.GradientStops.Add(new GradientStop(Color.FromArgb(0xE0, 255, 236, 210), 0.5));
            brush.GradientStops.Add(new GradientStop(Color.FromArgb(0, 255, 220, 180), 0.62));
            brush.GradientStops.Add(new GradientStop(Color.FromArgb(0, 255, 220, 180), 1.0));
            playRingTurn = new RotateTransform(0, 0.5, 0.5);
            brush.RelativeTransform = playRingTurn;
            playRing = new Border { CornerRadius = new CornerRadius(34), BorderThickness = new Thickness(1.6), BorderBrush = brush, IsHitTestVisible = false, Width = PlayBtn.Width, Height = PlayBtn.Height, HorizontalAlignment = HorizontalAlignment.Center };
            var parent = (Panel)PlayBtn.Parent;
            var host = new Grid();
            int at = parent.Children.IndexOf(PlayBtn);
            parent.Children.RemoveAt(at);
            host.Children.Add(PlayBtn);
            host.Children.Add(playRing);
            parent.Children.Insert(at, host);
            playRing.SetBinding(UIElement.OpacityProperty, new System.Windows.Data.Binding("Opacity") { Source = PlayBtn });
            playRing.RenderTransformOrigin = new Point(0.5, 0.5);
            playRing.RenderTransform = PlayScale;
        }

        void PlayRingMotion(bool on)
        {
            if (playRingTurn == null) return;
            if (on) playRingTurn.BeginAnimation(RotateTransform.AngleProperty, Slow(new DoubleAnimation(0, 360, TimeSpan.FromSeconds(5.5)) { RepeatBehavior = RepeatBehavior.Forever }));
            else playRingTurn.BeginAnimation(RotateTransform.AngleProperty, null);
            playRing.Visibility = on ? Visibility.Visible : Visibility.Hidden;
        }

        /// Scrollbars are a thin glass line that shows while you scroll or point at it, and fades away after.
        void InitScrollFade()
        {
            void Hook(ScrollViewer sv)
            {
                DispatcherTimerLite fade = null;
                sv.ScrollChanged += (s, e) =>
                {
                    if (e.VerticalChange == 0 && e.ExtentHeightChange == 0) return;
                    var bar = FindBar(sv);
                    if (bar == null) return;
                    bar.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(120)));
                    fade ??= new DispatcherTimerLite(() => { if (!bar.IsMouseOver) bar.BeginAnimation(OpacityProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(500))); });
                    fade.Restart(TimeSpan.FromMilliseconds(1100));
                };
                sv.Loaded += (s, e) => { var bar = FindBar(sv); if (bar != null) bar.Opacity = 0; };
            }
            Hook(PageScroll);
        }

        static ScrollBar FindBar(DependencyObject root)
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            {
                var c = VisualTreeHelper.GetChild(root, i);
                if (c is ScrollBar sb && sb.Orientation == Orientation.Vertical) return sb;
                var deep = FindBar(c);
                if (deep != null) return deep;
            }
            return null;
        }

        /// The header title: the fork's name in a soft gradient, its version on a glass badge.
        void StyleHeroTitle(string name, string version)
        {
            HeroTitle.Inlines.Clear();
            var grad = new LinearGradientBrush(Colors.White, Color.FromRgb(0xFF, 0xD8, 0xC4), 90);
            grad.Freeze();
            HeroTitle.Inlines.Add(new Run(name) { Foreground = grad });
            if (string.IsNullOrEmpty(version)) return;
            var badge = new Border
            {
                CornerRadius = new CornerRadius(10), Padding = new Thickness(12, 3, 12, 5), Margin = new Thickness(14, 0, 0, 6), BorderThickness = new Thickness(1),
                Background = new LinearGradientBrush(Color.FromArgb(0x30, 255, 255, 255), Color.FromArgb(0x12, 255, 255, 255), 90),
                BorderBrush = new LinearGradientBrush(Color.FromArgb(0x55, 255, 255, 255), Color.FromArgb(0x10, 255, 255, 255), 90),
                Child = new TextBlock { Text = version, FontSize = 20, FontWeight = FontWeights.SemiBold, FontFamily = (FontFamily)FindResource("DisplayFont"), Foreground = Brushes.White },
            };
            HeroTitle.Inlines.Add(new InlineUIContainer(badge) { BaselineAlignment = BaselineAlignment.Center });
        }

        // ================= sounds and reduced motion =================

        static readonly Dictionary<string, byte[]> sounds = new Dictionary<string, byte[]>();

        /// Short synthesized sounds (no files): a soft whoosh, a tick, a two-note chime, a shutter. Off by default.
        void PlaySound(string name)
        {
            if (!config.Sounds || snapshot) return;
            try
            {
                byte[] wav;
                lock (sounds) if (!sounds.TryGetValue(name, out wav)) sounds[name] = wav = Synth(name);
                var player = new System.Media.SoundPlayer(new MemoryStream(wav));
                player.Play();
            }
            catch { }
        }

        static byte[] Synth(string name)
        {
            const int Rate = 44100;
            var rng = new Random(3);
            double len = name switch { "whoosh" => 0.9, "chime" => 0.9, "shutter" => 0.18, _ => 0.04 };
            int n = (int)(Rate * len);
            var s = new double[n];
            double lp = 0;
            for (int i = 0; i < n; i++)
            {
                double t = (double)i / Rate, u = t / len;
                switch (name)
                {
                    case "whoosh":   // filtered noise swelling and fading, a little low rumble
                        double cut = 0.02 + 0.25 * Math.Sin(Math.PI * Math.Min(1, u * 1.2));
                        lp += (rng.NextDouble() * 2 - 1 - lp) * cut;
                        s[i] = lp * Math.Sin(Math.PI * u) * 0.55 + Math.Sin(2 * Math.PI * 70 * t) * 0.12 * Math.Sin(Math.PI * u);
                        break;
                    case "chime":    // two soft bell tones
                        double e1 = Math.Exp(-t * 5), e2 = t > 0.12 ? Math.Exp(-(t - 0.12) * 4.5) : 0;
                        s[i] = 0.22 * e1 * Math.Sin(2 * Math.PI * 880 * t) + 0.2 * e2 * Math.Sin(2 * Math.PI * 1318.5 * t) + 0.05 * e1 * Math.Sin(2 * Math.PI * 1760 * t);
                        break;
                    case "shutter":
                        s[i] = (rng.NextDouble() * 2 - 1) * Math.Exp(-t * 40) * 0.35 + (t > 0.08 ? (rng.NextDouble() * 2 - 1) * Math.Exp(-(t - 0.08) * 50) * 0.25 : 0);
                        break;
                    default:         // tick
                        s[i] = Math.Sin(2 * Math.PI * 2200 * t) * Math.Exp(-t * 160) * 0.18;
                        break;
                }
            }
            using var ms = new MemoryStream();
            using var w = new BinaryWriter(ms);
            w.Write(Encoding.ASCII.GetBytes("RIFF")); w.Write(36 + n * 2); w.Write(Encoding.ASCII.GetBytes("WAVEfmt "));
            w.Write(16); w.Write((short)1); w.Write((short)1); w.Write(Rate); w.Write(Rate * 2); w.Write((short)2); w.Write((short)16);
            w.Write(Encoding.ASCII.GetBytes("data")); w.Write(n * 2);
            foreach (var v in s) w.Write((short)Math.Round(Math.Clamp(v, -1, 1) * 32000));
            return ms.ToArray();
        }

        /// Less movement: Windows' "Animation effects" off (with Motion on Auto), or Motion set to Reduced.
        bool ReducedMotion => config.Motion == "reduced" || (config.Motion == "auto" && !SystemParameters.ClientAreaAnimation);

        /// The Settings rows for everything above.
        void LaunchpadSettings(StackPanel look, StackPanel behave)
        {
            look.Children.Add(Row("Motion", "Auto follows Windows' \"Animation effects\" setting. Reduced keeps Ember still: no drifting glows, parallax, zoom or slide-ins.",
                Combo(new[] { "Auto", "Full", "Reduced" }, char.ToUpperInvariant(config.Motion[0]) + config.Motion.Substring(1), false, v =>
                { config.Motion = v.ToLowerInvariant(); SaveConfig(); ambientOn = !ambientOn; UpdateAmbient(); ToastMsg($"Motion: {v}"); }, 180)));
            var musicRow = new StackPanel { Orientation = Orientation.Horizontal };
            var vol = Combo(new[] { "20%", "40%", "60%", "80%", "100%" }, $"{config.MusicVolume}%", false, v =>
            { config.MusicVolume = int.Parse(v.TrimEnd('%')); SaveConfig(); LauncherMusic.SetVolume(config.MusicVolume / 100.0); }, 100);
            var mus = new CheckBox { Style = (Style)FindResource("Switch"), IsChecked = config.Music, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
            mus.Click += (s, e) => { config.Music = mus.IsChecked == true; SaveConfig(); UpdateMusic(); };
            musicRow.Children.Add(vol); musicRow.Children.Add(mus);
            look.Children.Add(Row("Launcher music", "Ember's theme, on a seamless loop. Pauses while you play or when Ember is minimized, and picks up where it left off.", musicRow));
            var snd = new CheckBox { Style = (Style)FindResource("Switch"), IsChecked = config.Sounds };
            snd.Click += (s, e) => { config.Sounds = snd.IsChecked == true; SaveConfig(); PlaySound("chime"); };
            look.Children.Add(Row("Sounds", "Soft sounds for igniting Play, switching tabs, finished installs and screenshots. Made by Ember itself, very quiet.", snd));
            behave.Children.Add(Row("While playing", "What Ember does when a game starts. Mini bar: a small glass bar with the build, time, FPS and Stop, instead of the full window.",
                Combo(new[] { "Keep open", "Minimize", "Mini bar" }, config.WhilePlaying == "minimize" ? "Minimize" : config.WhilePlaying == "minibar" ? "Mini bar" : "Keep open", false, v =>
                { config.WhilePlaying = v == "Minimize" ? "minimize" : v == "Mini bar" ? "minibar" : "keep"; SaveConfig(); ToastMsg($"While playing: {v}"); }, 180)));
            var pad = new CheckBox { Style = (Style)FindResource("Switch"), IsChecked = config.Gamepad };
            pad.Click += (s, e) => { config.Gamepad = pad.IsChecked == true; SaveConfig(); UpdatePadTimer(); ToastMsg(config.Gamepad ? "Controller on" : "Controller off"); };
            behave.Children.Add(Row("Controller", "Drive Ember with an Xbox controller: D-pad or stick to move, A to press, B back, LB/RB tabs, LT/RT builds, Start to play, Y to search, View for Discover. Only read while Ember is the focused window.", pad));
            behave.Children.Add(Row("Screenshot key", "Captures the game while it runs, into the fork's screenshots folder; they show on the Gallery tab.",
                Combo(new[] { "F12", "Ctrl+F12", "F11", "off" }, config.ScreenshotKey, false, v =>
                { config.ScreenshotKey = v; SaveConfig(); hotkeyOn = !hotkeyOn; UpdateShotKey(); ToastMsg(v == "off" ? "Screenshot key off" : $"Screenshot key: {v}"); }, 180)));
        }
    }

    /// A one-shot timer that can be pushed back (fading scrollbars).
    sealed class DispatcherTimerLite
    {
        readonly System.Windows.Threading.DispatcherTimer t = new System.Windows.Threading.DispatcherTimer();
        public DispatcherTimerLite(Action fire) { t.Tick += (s, e) => { t.Stop(); fire(); }; }
        public void Restart(TimeSpan after) { t.Stop(); t.Interval = after; t.Start(); }
    }
}
