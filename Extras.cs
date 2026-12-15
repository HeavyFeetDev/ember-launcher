using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using IOPath = System.IO.Path;

namespace Ember
{
    /// Play clean, mod profiles, the crash helper and the tray icon.
    public partial class MainWindow
    {
        // ---------------- Play clean ----------------

        bool playClean, stoppedByUser, quitAfterGame;

        void PlayClean_Click(object s, System.Windows.Input.MouseButtonEventArgs e) => StartPlay(clean: true);

        void StartPlay(bool clean)
        {
            playClean = clean;
            try { Play_Click(null, null); }
            finally { playClean = false; }
        }

        /// larp skips its mods\ folders when LARP_NO_MODS=1 (one run only; nothing on disk changes). With the built-in
        /// achievements on, that would stop them too: the build's own mods are set aside for the run instead.
        void ApplyCleanRun(System.Diagnostics.ProcessStartInfo psi)
        {
            if (!playClean || !Achievements.Supports(cur)) return;
            if (config.AchievementsOn && Achievements.Installed() != null) Achievements.PauseMods(cur);
            else psi.Environment["LARP_NO_MODS"] = "1";
        }

        /// Puts back mods set aside for a run without mods (after the game, or at the next start).
        void ResumeAllMods()
        {
            var dirs = config.Profiles.Where(Achievements.Supports).Select(Mods.DirFor).Append(Mods.GlobalLarpDir);
            Achievements.ResumeMods(dirs);
        }

        void UpdatePlayCleanLink()
        {
            bool show = cur != null && Achievements.Supports(cur) && !Busy && !externalRunning && page != "Discover" && page != "Settings";
            PlayCleanLink.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            if (show)
            {
                var on = Mods.List(Mods.DirFor(cur)).Count(m => m.Enabled);
                PlayCleanLink.Text = on > 0 ? $"▷  Play without mods ({on} on)" : "▷  Play without mods";
            }
        }

        // ---------------- mod profiles ----------------

        const string ModProfilesFile = "ember-profiles.json";

        static Dictionary<string, List<string>> LoadModProfiles(string dir)
        {
            try
            {
                var f = IOPath.Combine(dir, ModProfilesFile);
                return File.Exists(f) ? JsonSerializer.Deserialize<Dictionary<string, List<string>>>(File.ReadAllText(f)) ?? new() : new();
            }
            catch { return new(); }
        }

        static void SaveModProfiles(string dir, Dictionary<string, List<string>> p)
        {
            Directory.CreateDirectory(dir);
            File.WriteAllText(IOPath.Combine(dir, ModProfilesFile), JsonSerializer.Serialize(p, new JsonSerializerOptions { WriteIndented = true }));
        }

        /// Switches every mod on or off so exactly the profile's mods are on.
        void ApplyModProfile(string dir, string name, IEnumerable<string> on)
        {
            var set = new HashSet<string>(on, StringComparer.OrdinalIgnoreCase);
            int changed = 0;
            foreach (var m in Mods.List(dir))
            {
                bool want = set.Contains(m.Name);
                if (m.Enabled != want) { Mods.SetEnabled(m, want); changed++; }
            }
            var missing = set.Count(n => !Mods.List(dir).Any(m => m.Name.Equals(n, StringComparison.OrdinalIgnoreCase)));
            ToastMsg($"Profile \"{name}\": {set.Count - missing} mod(s) on" + (missing > 0 ? $", {missing} no longer in the folder" : "") + (changed == 0 ? " (already set)" : ""), missing == 0);
            RenderPage();
        }

        void ModProfilesCard(string dir)
        {
            var mods = Mods.List(dir);
            var profiles = LoadModProfiles(dir);
            var currentOn = mods.Where(m => m.Enabled).Select(m => m.Name).ToList();
            var body = new StackPanel();

            FrameworkElement ProfileRow(string name, List<string> on, bool builtIn)
            {
                bool active = on.Count == currentOn.Count && on.All(n => currentOn.Contains(n, StringComparer.OrdinalIgnoreCase));
                var g = new Grid { MinHeight = 48 };
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var left = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 7, 12, 7) };
                var t = new StackPanel { Orientation = Orientation.Horizontal };
                t.Children.Add(new TextBlock { Text = name, FontSize = 13.5, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 10, 0) });
                if (active) t.Children.Add(Pill("ACTIVE", "#3DDC97"));
                left.Children.Add(t);
                left.Children.Add(new TextBlock
                {
                    Text = on.Count == 0 ? "Every mod off" : $"{on.Count} on: " + string.Join(", ", on.Take(4)) + (on.Count > 4 ? $" +{on.Count - 4}" : ""),
                    FontSize = 12, Foreground = (Brush)FindResource("Muted"), Margin = new Thickness(0, 2, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis,
                });
                g.Children.Add(left);
                var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                var apply = Btn("Apply", () => ApplyModProfile(dir, name, on), accent: !active, margin: new Thickness(0));
                apply.IsEnabled = !active;
                right.Children.Add(apply);
                if (!builtIn)
                {
                    var del = Btn("Delete", () => { var p = LoadModProfiles(dir); p.Remove(name); SaveModProfiles(dir, p); RenderPage(); });
                    Danger(del);
                    right.Children.Add(del);
                }
                Grid.SetColumn(right, 1);
                g.Children.Add(right);
                return new Border { BorderBrush = (Brush)FindResource("StrokeSoft"), BorderThickness = new Thickness(0, 1, 0, 0), Child = g };
            }

            body.Children.Add(ProfileRow("Vanilla", new List<string>(), true));
            foreach (var kv in profiles.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase)) body.Children.Add(ProfileRow(kv.Key, kv.Value, false));
            var save = Btn("Save current as…", async () =>
            {
                var box = new TextBox { Width = 380, Text = "" };
                var ok = await ShowModal("Save mod profile", $"Saves which mods are on right now ({currentOn.Count}). Applying it later switches exactly these on and the rest off.", box, "Save", false);
                var name = box.Text.Trim();
                if (!ok || name.Length == 0) return;
                if (name.Equals("Vanilla", StringComparison.OrdinalIgnoreCase)) { ToastMsg("\"Vanilla\" is built in; pick another name", false); return; }
                var p = LoadModProfiles(dir);
                p[name] = currentOn;
                SaveModProfiles(dir, p);
                ToastMsg($"Saved \"{name}\"");
                RenderPage();
            }, accent: true, margin: new Thickness(0));
            Page.Children.Add(Card("Mod profiles", "Named sets of mods. Apply one to switch exactly those mods on and every other mod off.", body, save));
        }

        // ---------------- crash helper ----------------

        /// After a run that ended with an error, on the build's page: one line, and the details in their own window.
        void CrashCard()
        {
            var c = config.LastCrash;
            if (c == null || cur == null || c.ProfileId != cur.Id) return;
            var why = CrashRules.Match(c.ExitCode, c.Seconds, CrashLog(cur).all, cur.ForkId, Gpu.Nvidia);
            var actions = new StackPanel { Orientation = Orientation.Horizontal };
            actions.Children.Add(Btn("Details", () => ShowCrashWindow(c, cur), accent: true, margin: new Thickness(0)));
            actions.Children.Add(Btn("Dismiss", () => { config.LastCrash = null; SaveConfig(); RenderPage(); }));
            Page.Children.Add(Banner($"The last run stopped with an error ({ExitText(c.ExitCode)}, {c.When:MMM d, HH:mm})" + (why != null ? $". Likely cause: {why.Title}." : "."), "#FF5A36", actions));
        }

        static string ExitText(int code) => code < 0 ? $"0x{code:X8}" : code.ToString();

        /// The end of a build's log: every line, and the warnings and errors closest to the end (scrubbed, for showing).
        (List<string> all, List<string> shown) CrashLog(Profile p)
        {
            var all = new List<string>(); var shown = new List<string>();
            try
            {
                var log = LogPathOf(p);
                if (log != null && File.Exists(log))
                {
                    using var fs = new FileStream(log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    fs.Seek(Math.Max(0, fs.Length - 200 * 1024), SeekOrigin.Begin);
                    all = new StreamReader(fs).ReadToEnd().Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Length > 0).ToList();
                    var bad = all.Where(l => Regex.IsMatch(l, @"\b(ERROR|WARN|panic|fatal|device (removed|lost|hung)|DXGI_ERROR|exception|crash)", RegexOptions.IgnoreCase) && !l.Contains("refused dll")).ToList();
                    shown = (bad.Count > 0 ? bad : all).TakeLast(10).Select(l => Regex.Replace(l, @"^\d{4}-\d\d-\d\dT[\d:\.]+Z\s+", "")).Select(Scrub).ToList();
                }
            }
            catch { }
            return (all, shown);
        }

        Window crashWindow;

        /// The crash explainer, in its own window: the likely cause in plain words with what to try (crash-rules.json),
        /// the log lines that matter, and a report zip. Opens by itself when a run ends with an error.
        void ShowCrashWindow(CrashRec c, Profile p)
        {
            if (c == null || p == null) return;
            try { crashWindow?.Close(); } catch { }
            var (all, lines) = CrashLog(p);
            var why = CrashRules.Match(c.ExitCode, c.Seconds, all, p.ForkId, Gpu.Nvidia);
            Window w = null;
            void Done(Action then = null) { try { w?.Close(); } catch { } then?.Invoke(); }

            var body = new StackPanel();
            var head = new Grid();
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var titles = new StackPanel();
            titles.Children.Add(new TextBlock { Text = $"THE GAME STOPPED WITH AN ERROR  ·  EXIT {ExitText(c.ExitCode)}", FontSize = 22, FontFamily = (FontFamily)FindResource("TitleFont"), TextWrapping = TextWrapping.Wrap });
            titles.Children.Add(new TextBlock { Text = $"{Label(p)}  ·  {c.When:ddd MMM d, HH:mm} after {Dur(c.Seconds)}", FontSize = 12, Foreground = (Brush)FindResource("Muted"), Margin = new Thickness(0, 2, 0, 0) });
            head.Children.Add(titles);
            var x = Btn("✕", () => Done(), margin: new Thickness(12, 0, 0, 0)); x.VerticalAlignment = VerticalAlignment.Top;
            Grid.SetColumn(x, 1); head.Children.Add(x);
            body.Children.Add(head);

            var whyBox = new StackPanel();
            if (why != null)
            {
                var alt = Gpu.AmdForkOf(p.ForkId);
                string text = (alt == null && why.TextNoAlt != null ? why.TextNoAlt : why.Text).Replace("{build}", p.ForkId != null ? ForkName(p.ForkId) : p.Name).Replace("{alt}", alt != null ? ForkName(alt) : "its AMD fork");
                whyBox.Children.Add(new TextBlock { Text = "Likely cause: " + why.Title, FontSize = 15, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
                whyBox.Children.Add(new TextBlock { Text = text, FontSize = 12.5, Foreground = (Brush)FindResource("Muted"), Margin = new Thickness(0, 5, 0, 0), TextWrapping = TextWrapping.Wrap });
                FrameworkElement act = null;
                if (why.Action == "alt" && alt != null)
                {
                    var altProfile = config.Profiles.Where(q => string.Equals(q.ForkId, alt, StringComparison.OrdinalIgnoreCase)).OrderByDescending(q => q.Tag).FirstOrDefault();
                    act = altProfile != null ? Btn($"Open {ForkName(alt)}", () => Done(() => { Activate(); Select(altProfile); }), accent: true, margin: new Thickness(0))
                        : Btn($"Get {ForkName(alt)}", () => Done(() => { Activate(); ShowDiscover(alt); }), accent: true, margin: new Thickness(0));
                }
                else if (why.Action == "copy" && !string.IsNullOrEmpty(why.Value))
                    act = Btn(why.ActionLabel ?? "Copy", () => { try { Clipboard.SetText(why.Value); ToastMsg("Copied: " + why.Value); } catch { } }, accent: true, margin: new Thickness(0));
                else if (why.Action == "url" && Uri.TryCreate(why.Value, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps)
                    act = Btn(why.ActionLabel ?? "Open the guide", () => OpenUrl(u.ToString()), accent: true, margin: new Thickness(0));
                if (act != null) { act.Margin = new Thickness(0, 10, 0, 0); act.HorizontalAlignment = HorizontalAlignment.Left; whyBox.Children.Add(act); }
            }
            else
            {
                whyBox.Children.Add(new TextBlock { Text = "No known cause matched", FontSize = 15, FontWeight = FontWeights.SemiBold });
                whyBox.Children.Add(new TextBlock { Text = "The lines below are the warnings and errors closest to the end of the log. A report zip has everything the build's developers need.", FontSize = 12.5, Foreground = (Brush)FindResource("Muted"), Margin = new Thickness(0, 5, 0, 0), TextWrapping = TextWrapping.Wrap });
            }
            body.Children.Add(new Border { CornerRadius = new CornerRadius(10), Background = new SolidColorBrush(Color.FromArgb(0x30, 0xFF, 0x8A, 0x2B)), BorderBrush = new SolidColorBrush(Color.FromArgb(0x66, 0xFF, 0x8A, 0x2B)), BorderThickness = new Thickness(1), Padding = new Thickness(14, 12, 14, 12), Margin = new Thickness(0, 16, 0, 12), Child = whyBox });

            body.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(10), Background = new SolidColorBrush(Color.FromArgb(0x80, 0x08, 0x08, 0x0C)), Padding = new Thickness(14, 10, 14, 10),
                Child = new TextBlock { Text = lines.Count == 0 ? "The log has no lines to show." : string.Join("\n", lines.Select(l => l.Length > 190 ? l.Substring(0, 190) + "…" : l)), FontFamily = (FontFamily)FindResource("MonoFont"), FontSize = 11.5, Foreground = new SolidColorBrush(Color.FromRgb(0xC9, 0xB8, 0xB8)), TextWrapping = TextWrapping.Wrap },
            });
            var actions = new WrapPanel { Margin = new Thickness(0, 14, 0, 0) };
            actions.Children.Add(Btn("Zip logs for a report", () => MakeReport(c), accent: why == null, margin: new Thickness(0, 0, 6, 6)));
            if (p.ForkId != null && IsRepo(p.ForkId)) { var repo = p.ForkId; actions.Children.Add(Btn($"Report on {(GitHub.HostName(repo) != "GitHub" ? "their tracker" : "GitHub")}", () => OpenUrl($"{GitHub.Web(repo)}/issues"), margin: new Thickness(0, 0, 6, 6))); }
            if (p.Kind == "larp") actions.Children.Add(Btn("Try without mods", () => Done(() => { Activate(); if (cur != p) Select(p); StartPlay(clean: true); }), margin: new Thickness(0, 0, 6, 6)));
            actions.Children.Add(Btn("Show in Ember", () => Done(() => { Activate(); if (cur != p) Select(p); }), margin: new Thickness(0, 0, 6, 6)));
            actions.Children.Add(Btn("Dismiss", () => Done(() => { config.LastCrash = null; SaveConfig(); RenderPage(); }), margin: new Thickness(0, 0, 6, 6)));
            body.Children.Add(actions);
            body.Children.Add(new TextBlock { Text = $"Crash causes: {CrashRules.Source} (version {CrashRules.Current.Version}).", FontSize = 10.5, Foreground = (Brush)FindResource("Faint"), Margin = new Thickness(0, 8, 0, 0) });

            var card = new Border
            {
                CornerRadius = new CornerRadius(16), BorderThickness = new Thickness(1), Child = body, Margin = new Thickness(14), Padding = new Thickness(22, 18, 22, 16),
                Background = new LinearGradientBrush(Color.FromArgb(0xF8, 0x22, 0x1A, 0x22), Color.FromArgb(0xF6, 0x12, 0x12, 0x19), 90),
                BorderBrush = new SolidColorBrush(Color.FromArgb(0x99, 0xFF, 0x5A, 0x36)),
                Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 28, ShadowDepth = 6, Opacity = 0.55, Color = Colors.Black },
            };
            System.Windows.Documents.TextElement.SetForeground(card, (Brush)FindResource("Text"));
            System.Windows.Documents.TextElement.SetFontFamily(card, FontFamily);
            w = new Window
            {
                Width = 720, SizeToContent = SizeToContent.Height, WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent,
                ResizeMode = ResizeMode.NoResize, ShowInTaskbar = true, Title = "Ember · the game stopped", Content = new Grid { Children = { card } }, Icon = Icon,
                WindowStartupLocation = WindowStartupLocation.CenterScreen, Topmost = true,
            };
            card.MouseLeftButtonDown += (s, e) => { try { w.DragMove(); } catch { } };
            w.KeyDown += (s, e) => { if (e.Key == System.Windows.Input.Key.Escape) Done(); };
            w.Loaded += (s, e) => { w.Topmost = false; w.Activate(); };
            w.Closed += (s, e) => { if (crashWindow == w) crashWindow = null; };
            crashWindow = w;
            w.Show();
        }

        /// The Windows user name never leaves this PC in a report.
        static string Scrub(string text)
        {
            if (string.IsNullOrEmpty(text)) return text;
            var user = Environment.UserName;
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (!string.IsNullOrEmpty(home)) text = text.Replace(home, @"C:\Users\<user>", StringComparison.OrdinalIgnoreCase);
            if (!string.IsNullOrEmpty(user) && user.Length > 2) text = Regex.Replace(text, Regex.Escape(user), "<user>", RegexOptions.IgnoreCase);
            return text;
        }

        void MakeReport(CrashRec c)
        {
            try
            {
                var dir = IOPath.Combine(AppContext.BaseDirectory, "reports");
                Directory.CreateDirectory(dir);
                var zip = IOPath.Combine(dir, $"ember-report-{DateTime.Now:yyyy-MM-dd_HHmmss}.zip");
                using (var z = ZipFile.Open(zip, ZipArchiveMode.Create))
                {
                    void AddText(string name, string text)
                    {
                        var e = z.CreateEntry(name);
                        using var w = new StreamWriter(e.Open(), new UTF8Encoding(false));
                        w.Write(Scrub(text));
                    }
                    void AddFile(string name, string path)
                    {
                        if (path == null || !File.Exists(path)) return;
                        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                        AddText(name, new StreamReader(fs).ReadToEnd());
                    }
                    var info = new StringBuilder();
                    info.AppendLine($"Ember {SelfUpdate.Current}");
                    info.AppendLine($"Fork {cur.ForkId} {cur.Tag}, build {c.Build}, {IOPath.GetFileName(cur.Exe)}");
                    info.AppendLine($"Exit code {c.ExitCode} after {Dur(c.Seconds)} on {c.When:yyyy-MM-dd HH:mm}");
                    info.AppendLine($"Windows {Environment.OSVersion.Version}, {Environment.ProcessorCount} logical processors");
                    try
                    {
                        using var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}\0000");
                        if (k != null) info.AppendLine($"Graphics {k.GetValue("DriverDesc")} driver {k.GetValue("DriverVersion")}");
                    }
                    catch { }
                    AddText("report.txt", info.ToString());
                    AddFile("play.log", LogPath);
                    if (cur.Kind == "larp")
                    {
                        var p = Paths;
                        AddFile("options.ini", p.OptionsIni);
                        AddFile("settings.ini", p.SettingsIni);
                        AddFile("system.log", IOPath.Combine(p.Logs, "system.log"));
                    }
                    var mods = Mods.List(Mods.DirFor(cur));
                    AddText("mods.txt", mods.Count == 0 ? "no mods" : string.Join("\n", mods.Select(m => $"{m.Name}  {(m.Enabled ? "on" : "off")}  {m.Size} bytes")));
                }
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{zip}\"") { UseShellExecute = true });
                ToastMsg("Report zipped (your Windows user name is removed from it). Attach it to an issue on the fork's GitHub.");
            }
            catch (Exception ex) { ToastMsg("Could not make the report: " + ex.Message, false); }
        }

        /// Ember's own errors: written to crash-reports\ (scrubbed) instead of closing the app silently.
        public static void LogEmberCrash(Exception ex, string where)
        {
            try
            {
                var dir = IOPath.Combine(AppContext.BaseDirectory, "crash-reports");
                Directory.CreateDirectory(dir);
                File.WriteAllText(IOPath.Combine(dir, $"ember-crash-{DateTime.Now:yyyy-MM-dd_HHmmss}.txt"),
                    Scrub($"Ember {SelfUpdate.Current}\n{where}\n{DateTime.Now:O}\nWindows {Environment.OSVersion.Version}\n\n{ex}"));
            }
            catch { }
        }

        // ---------------- tray ----------------

        System.Windows.Forms.NotifyIcon tray;
        bool reallyQuit, trayHintShown;

        /// Windows 11 keeps one record per tray icon under HKCU\Control Panel\NotifyIconSettings; IsPromoted = 1 shows
        /// it on the taskbar instead of the hidden icons. Only Ember's own record is touched, and only while the user
        /// has the tray switched on. The record appears a moment after the icon does, so this looks a few times.
        async void PinTrayIcon()
        {
            var exe = Environment.ProcessPath;
            for (int attempt = 0; attempt < 6 && tray != null; attempt++)
            {
                try
                {
                    using var root = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Control Panel\NotifyIconSettings");
                    if (root != null)
                        foreach (var name in root.GetSubKeyNames())
                        {
                            using var k = root.OpenSubKey(name, writable: true);
                            if (k == null || !string.Equals(k.GetValue("ExecutablePath") as string, exe, StringComparison.OrdinalIgnoreCase)) continue;
                            if (k.GetValue("IsPromoted") is int v && v == 1) return;
                            k.SetValue("IsPromoted", 1, Microsoft.Win32.RegistryValueKind.DWord);
                            // Show it again so Explorer reads the new value.
                            tray.Visible = false; tray.Visible = true;
                            return;
                        }
                }
                catch { return; }
                await System.Threading.Tasks.Task.Delay(1500);
            }
        }

        void SetupTray()
        {
            if (snapshot) return;
            if (!config.TrayIcon) { tray?.Dispose(); tray = null; return; }
            if (tray != null) return;
            System.Drawing.Icon icon = null;
            try
            {
                var res = Application.GetResourceStream(new Uri("pack://application:,,,/ember.ico"));
                if (res != null) icon = new System.Drawing.Icon(res.Stream, 32, 32);
            }
            catch { }
            tray = new System.Windows.Forms.NotifyIcon { Icon = icon ?? System.Drawing.SystemIcons.Application, Text = "Ember", Visible = true };
            var menu = new System.Windows.Forms.ContextMenuStrip
            {
                Renderer = new TrayMenuRenderer(), ShowImageMargin = false, ShowCheckMargin = false,
                BackColor = System.Drawing.Color.FromArgb(22, 22, 30), ForeColor = System.Drawing.Color.FromArgb(242, 242, 247),
                Font = new System.Drawing.Font("Segoe UI", 9.75f), Padding = new System.Windows.Forms.Padding(4, 6, 4, 6),
            };
            // Built fresh each time it opens: every build, the most recently played first.
            menu.Opening += (s, e) =>
            {
                e.Cancel = false;
                menu.Items.Clear();
                System.Windows.Forms.ToolStripMenuItem Item(string text, Action act, bool enabled = true, bool bold = false)
                {
                    var it = new System.Windows.Forms.ToolStripMenuItem(text) { Enabled = enabled, Padding = new System.Windows.Forms.Padding(10, 5, 18, 5) };
                    if (bold) it.Font = new System.Drawing.Font(menu.Font, System.Drawing.FontStyle.Bold);
                    it.Click += (o, a) => act();
                    return it;
                }
                menu.Items.Add(Item("Open Ember", ShowFromTray, bold: true));
                menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
                bool canPlay = !Busy && !externalRunning;
                // The build played last (the selected one if nothing was played yet), and the same without mods.
                var last = config.Profiles.FirstOrDefault(p => p.Id == config.LastPlayedId)
                        ?? config.RecentProfiles().FirstOrDefault(p => config.Sessions.Any(x => x.ProfileId == p.Id)) ?? cur;
                if (last != null)
                {
                    var prof = last;
                    menu.Items.Add(Item((Busy && running == prof ? "●  " : "▶  ") + $"Play {Label(prof)}", () => { ShowFromTray(); HandleArgs(new[] { "--play", prof.Id }, fromOutside: false); }, canPlay));
                    if (prof.Kind == "larp")
                        menu.Items.Add(Item($"▶  Play {Label(prof)} without mods", () => { ShowFromTray(); if (Busy) return; LeaveDiscover(); Select(prof); StartPlay(clean: true); }, canPlay));
                }
                menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
                menu.Items.Add(Item(Busy ? $"■  Stop {Label(running)}" : "■  Stop game", () => { if (Busy) { stoppedByUser = true; try { proc.Kill(true); } catch { } } }, Busy));
                menu.Items.Add(Item("Quit Ember", () => { reallyQuit = true; Close(); }));
            };
            menu.Opened += (s, e) =>
            {
                // Windows 11's rounded corners for the menu window.
                try { int round = 2; DwmSetWindowAttribute(menu.Handle, 33, ref round, 4); } catch { }
            };
            menu.Items.Add("Open Ember");   // a placeholder so Windows opens the menu; Opening fills it in
            tray.ContextMenuStrip = menu;
            // Windows 11 hides new tray icons; with the tray switched on, Ember shows its own on the taskbar.
            Dispatcher.BeginInvoke(new Action(PinTrayIcon), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            tray.MouseClick += (s, e) => { if (e.Button == System.Windows.Forms.MouseButtons.Left) ShowFromTray(); };
        }

        void ShowFromTray()
        {
            Show();
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            Activate();
        }

        /// With the tray switch on, closing the window keeps Ember running in the tray; otherwise it quits.
        void OnWindowClosing(object s, System.ComponentModel.CancelEventArgs e)
        {
            // The game writes its log through Ember: if Ember quit while it runs, nothing would read that output and
            // the game would freeze at its next log line (changing a setting writes one). So Ember stays, hidden,
            // and quits by itself when the game ends.
            if (Busy && !snapshot)
            {
                e.Cancel = true;
                quitAfterGame = true;
                Hide();
                if (tray != null && !trayHintShown)
                {
                    trayHintShown = true;
                    tray.ShowBalloonTip(3000, "Ember closes when the game does", "It keeps the game's log going until then.", System.Windows.Forms.ToolTipIcon.None);
                }
                return;
            }
            if (config.TrayIcon && tray != null && !reallyQuit && !snapshot)
            {
                e.Cancel = true;
                Hide();
                if (!trayHintShown)
                {
                    trayHintShown = true;
                    tray.ShowBalloonTip(4000, "Ember is still running", "It's in the tray: right-click its icon to play or quit. Don't see it? Windows hides new icons: Settings > Personalization > Taskbar > Other system tray icons > Ember.", System.Windows.Forms.ToolTipIcon.None);
                }
                return;
            }
            SaveConfig();
            LauncherMusic.Stop();
            discord.Dispose();
            if (tray != null) { tray.Visible = false; tray.Dispose(); tray = null; }
        }
    }

    /// Ember's colours for the tray menu: dark glass, an ember highlight, quiet separators.
    sealed class TrayMenuRenderer : System.Windows.Forms.ToolStripProfessionalRenderer
    {
        public TrayMenuRenderer() : base(new Colors()) { RoundedEdges = true; }

        protected override void OnRenderItemText(System.Windows.Forms.ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = e.Item.Enabled ? System.Drawing.Color.FromArgb(242, 242, 247) : System.Drawing.Color.FromArgb(92, 92, 112);
            base.OnRenderItemText(e);
        }

        sealed class Colors : System.Windows.Forms.ProfessionalColorTable
        {
            static readonly System.Drawing.Color Bg = System.Drawing.Color.FromArgb(22, 22, 30);
            static readonly System.Drawing.Color Hot = System.Drawing.Color.FromArgb(70, 40, 34);
            public override System.Drawing.Color ToolStripDropDownBackground => Bg;
            public override System.Drawing.Color MenuBorder => System.Drawing.Color.FromArgb(52, 52, 66);
            public override System.Drawing.Color MenuItemBorder => System.Drawing.Color.FromArgb(120, 255, 90, 54);
            public override System.Drawing.Color MenuItemSelected => Hot;
            public override System.Drawing.Color MenuItemSelectedGradientBegin => Hot;
            public override System.Drawing.Color MenuItemSelectedGradientEnd => Hot;
            public override System.Drawing.Color MenuItemPressedGradientBegin => Hot;
            public override System.Drawing.Color MenuItemPressedGradientEnd => Hot;
            public override System.Drawing.Color ImageMarginGradientBegin => Bg;
            public override System.Drawing.Color ImageMarginGradientMiddle => Bg;
            public override System.Drawing.Color ImageMarginGradientEnd => Bg;
            public override System.Drawing.Color SeparatorDark => System.Drawing.Color.FromArgb(44, 44, 56);
            public override System.Drawing.Color SeparatorLight => Bg;
        }
    }

    public class CrashRec
    {
        public string ProfileId { get; set; }
        public int ExitCode { get; set; }
        public DateTime When { get; set; }
        public double Seconds { get; set; }
        public string Build { get; set; }
    }
}
