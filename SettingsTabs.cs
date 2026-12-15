using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using IOPath = System.IO.Path;

namespace Ember
{
    /// Settings in tabs (General, Achievements, Hardware, Updates, About) with a search across all of them, and
    /// cards in two columns where the window is wide enough. The cards themselves are built where they always were.
    public partial class MainWindow
    {
        static readonly string[] SettingsTabs = { "General", "Achievements", "Hardware", "Updates", "About" };
        string settingsTab = "General";

        /// The tab pills, in the bar where a build's tabs are on its pages.
        void RenderSettingsBar()
        {
            DiscoverBarTop.Children.Clear();
            DiscoverBarTop.Visibility = page == "Settings" ? Visibility.Visible : Visibility.Collapsed;
            if (page != "Settings") return;
            bool searching = SearchBox.Text.Trim().Length > 0;
            foreach (var t in SettingsTabs)
            {
                var name = t;
                DiscoverBarTop.Children.Add(Btn(t, () => { settingsTab = name; SearchBox.Text = ""; PlaySound("tick"); RenderPage(); PageScroll.ScrollToTop(); },
                    accent: t == settingsTab && !searching, margin: new Thickness(0, 0, 6, 0)));
            }
        }

        void RenderSettings()
        {
            RenderSettingsBar();
            var q = SearchBox.Text.Trim();
            int from = Page.Children.Count;
            foreach (var tab in q.Length > 0 ? SettingsTabs : new[] { settingsTab })
                switch (tab)
                {
                    case "General": RenderGeneralSettings(); break;
                    case "Achievements": AchievementsCard(); AchievementSettingsCard(); break;
                    case "Hardware": HardwareCard(); GpuCard(); break;
                    case "Updates": SelfUpdateCard(); break;
                    case "About": AboutCards(); break;
                }
            ArrangeSettings(from, q, twoColumns: q.Length > 0 || settingsTab != "Achievements");
        }

        /// The cards just added: those that match the search (all of them without one), in one or two columns.
        void ArrangeSettings(int from, string q, bool twoColumns)
        {
            var cards = Page.Children.Cast<UIElement>().Skip(from).ToList();
            foreach (var c in cards) Page.Children.Remove(c);
            if (q.Length > 0) cards = cards.Where(c => TextOf(c).Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();
            if (cards.Count == 0)
            {
                Page.Children.Add(EmptyArt("No settings match", $"Nothing in Settings mentions \"{q}\". Try another word."));
                return;
            }
            double width = PageScroll.ActualWidth > 0 ? PageScroll.ActualWidth - 40 : 940;
            if (!twoColumns || cards.Count < 2 || width < 980) { foreach (var c in cards) Page.Children.Add(c); return; }

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(18) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var left = new StackPanel(); var right = new StackPanel();
            Grid.SetColumn(right, 2);
            grid.Children.Add(left); grid.Children.Add(right);
            double colW = (width - 18) / 2, hl = 0, hr = 0;
            foreach (var c in cards)
            {
                c.Measure(new Size(colW, double.PositiveInfinity));
                double h = c.DesiredSize.Height;
                if (hl <= hr) { left.Children.Add(c); hl += h; } else { right.Children.Add(c); hr += h; }
            }
            Page.Children.Add(grid);
        }

        /// Every text in an element (titles, descriptions, button and pill labels), for the search.
        static string TextOf(DependencyObject root)
        {
            var sb = new System.Text.StringBuilder();
            void Walk(object o)
            {
                switch (o)
                {
                    case TextBlock tb: sb.Append(tb.Text).Append(' '); break;
                    case TextBox tx: sb.Append(tx.Text).Append(' '); break;
                    case ContentControl cc when cc.Content is string s: sb.Append(s).Append(' '); break;
                    case ComboBox cb: foreach (var i in cb.Items) sb.Append(i).Append(' '); break;
                }
                if (o is DependencyObject d) foreach (var child in LogicalTreeHelper.GetChildren(d)) Walk(child);
            }
            Walk(root);
            return sb.ToString();
        }

        // ---------------- Hardware: this PC, checked ----------------

        [StructLayout(LayoutKind.Sequential)]
        struct MemoryStatus { public uint Length, Load; public ulong Total, Avail, TotalPage, AvailPage, TotalVirtual, AvailVirtual, AvailExtended; }
        [DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx(ref MemoryStatus m);

        sealed record Check(string Name, string Value, bool Ok, string Advice = null, Action Fix = null, string FixLabel = null);

        static object Reg(RegistryKey hive, string path, string name) { try { using var k = hive.OpenSubKey(path); return k?.GetValue(name); } catch { return null; } }

        /// What Ember can read of this PC without asking for anything: the graphics card and its driver, Windows, memory,
        /// processor, disk space, the page file, and Windows' Bottom-up ASLR (off, builds on larp's engine crash at start).
        List<Check> HardwareChecks()
        {
            var list = new List<Check>();

            // Graphics card, its driver and video memory (the display adapter class in the registry; readable without admin).
            try
            {
                const string cls = @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}";
                using var root = Registry.LocalMachine.OpenSubKey(cls);
                var adapters = new List<(string name, string ver, string date, ulong vram)>();
                foreach (var sub in root?.GetSubKeyNames().Where(n => n.All(char.IsDigit)) ?? Enumerable.Empty<string>())
                {
                    using var k = root.OpenSubKey(sub);
                    var name = k?.GetValue("DriverDesc") as string;
                    if (string.IsNullOrEmpty(name) || name.Contains("Basic Display", StringComparison.OrdinalIgnoreCase) || name.Contains("Remote", StringComparison.OrdinalIgnoreCase)) continue;
                    ulong vram = k.GetValue("HardwareInformation.qwMemorySize") is long q ? (ulong)q : k.GetValue("HardwareInformation.qwMemorySize") is byte[] b && b.Length >= 8 ? BitConverter.ToUInt64(b, 0) : 0;
                    adapters.Add((name, k.GetValue("DriverVersion") as string, k.GetValue("DriverDate") as string, vram));
                }
                var main = adapters.OrderByDescending(a => Gpu.IsMine(a.name)).ThenByDescending(a => a.vram).FirstOrDefault();
                if (main.name != null)
                {
                    bool vendor = Gpu.IsAmdName(main.name) || Gpu.IsNvidiaName(main.name);
                    list.Add(new Check("Graphics card", main.name, vendor, vendor ? null : "Builds need an AMD or NVIDIA card; Intel and others aren't supported by most builds."));
                    list.Add(new Check("Graphics driver", $"{main.ver ?? "unknown"}" + (main.date != null ? $"  ·  {main.date}" : ""), main.ver != null,
                        main.ver == null ? "No driver version found: install your card's driver from AMD or NVIDIA." : null,
                        () => OpenUrl(Gpu.IsNvidiaName(main.name) ? "https://www.nvidia.com/drivers" : "https://www.amd.com/support/download/drivers.html"), "Get the newest driver"));
                    if (main.vram > 0)
                        list.Add(new Check("Video memory", $"{main.vram / 1073741824.0:0.#} GB", main.vram >= 8UL << 30, main.vram >= 8UL << 30 ? null : "Under 8 GB: use lower texture settings, or builds may run out of video memory."));
                }
                else list.Add(new Check("Graphics card", "None found", false, "Windows lists no graphics card: install its driver."));
            }
            catch { list.Add(new Check("Graphics card", "Could not be read", false)); }

            // Windows.
            const string nt = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion";
            var build = Reg(Registry.LocalMachine, nt, "CurrentBuild") as string;
            int.TryParse(build, out int b2);
            var disp = Reg(Registry.LocalMachine, nt, "DisplayVersion") as string;
            var ubr = Reg(Registry.LocalMachine, nt, "UBR");
            list.Add(new Check("Windows", $"{(b2 >= 22000 ? "Windows 11" : "Windows 10")} {disp}  ·  build {build}{(ubr != null ? "." + ubr : "")}", b2 >= 19045,
                b2 >= 19045 ? null : "Update Windows: builds need Windows 10 22H2 or Windows 11."));

            // Memory.
            var ms = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
            if (GlobalMemoryStatusEx(ref ms))
                list.Add(new Check("System memory", $"{ms.Total / 1073741824.0:0.#} GB  ·  {ms.Avail / 1073741824.0:0.#} GB free now", ms.Total >= 15UL << 30,
                    ms.Total >= 15UL << 30 ? null : "Under 16 GB: close other programs while playing."));

            // Processor.
            var cpu = (Reg(Registry.LocalMachine, @"HARDWARE\DESCRIPTION\System\CentralProcessor\0", "ProcessorNameString") as string)?.Trim();
            list.Add(new Check("Processor", $"{cpu ?? "unknown"}  ·  {Environment.ProcessorCount} threads", Environment.ProcessorCount >= 8,
                Environment.ProcessorCount >= 8 ? null : "Fewer than 8 threads: the first start (shaders) takes longer."));

            // Disk space where builds and the game live.
            foreach (var path in new[] { AppContext.BaseDirectory, config.GameDir }.Where(p => !string.IsNullOrEmpty(p)).Select(p => IOPath.GetPathRoot(IOPath.GetFullPath(p))).Distinct(StringComparer.OrdinalIgnoreCase))
                try
                {
                    var d = new DriveInfo(path);
                    double gb = d.AvailableFreeSpace / 1073741824.0;
                    list.Add(new Check($"Free space on {path.TrimEnd('\\')}", $"{gb:0} GB free of {d.TotalSize / 1073741824.0:0} GB", gb >= 40,
                        gb >= 40 ? null : "Under 40 GB: builds, their shader caches and the page file need room."));
                }
                catch { }

            // Page file: Windows-managed is right.
            var paging = Reg(Registry.LocalMachine, @"SYSTEM\CurrentControlSet\Control\Session Manager\Memory Management", "PagingFiles") as string[];
            // "?:\pagefile.sys" (all drives, automatic) or "<drive>:\pagefile.sys 0 0" (system managed size): Windows sizes it.
            bool auto = paging != null && paging.Any(p => p.StartsWith("?:") || System.Text.RegularExpressions.Regex.IsMatch(p.Trim(), @"pagefile\.sys(\s+0\s+0)?$", System.Text.RegularExpressions.RegexOptions.IgnoreCase));
            bool none = paging == null || paging.All(p => string.IsNullOrWhiteSpace(p));
            list.Add(new Check("Page file", auto ? "Windows manages it" : none ? "Off" : "Set by hand", auto,
                auto ? null : "Let Windows manage it (System > About > Advanced system settings > Performance > Advanced > Virtual memory): builds can run out of memory without it.",
                () => OpenUrl("ms-settings:about"), "Open system settings"));

            // Bottom-up ASLR (system-wide): off, builds on larp's engine stop at start with 0x80000003.
            var mit = Reg(Registry.LocalMachine, @"SYSTEM\CurrentControlSet\Control\Session Manager\kernel", "MitigationOptions") as byte[];
            int bottomUp = mit != null && mit.Length >= 3 ? (mit[2] & 0x3) : 0;   // bits 16-17: 0 default (on), 1 on, 2 off
            list.Add(new Check("Bottom-up ASLR", bottomUp == 2 ? "Off" : "On", bottomUp != 2,
                bottomUp == 2 ? "Off: builds on larp's engine stop at start (0x80000003). Run the command in PowerShell as administrator, then restart Windows." : null,
                () => { try { Clipboard.SetText("Set-ProcessMitigation -System -Enable BottomUp"); ToastMsg("Copied: Set-ProcessMitigation -System -Enable BottomUp"); } catch { } }, "Copy the command"));

            // Game folder.
            bool game = !string.IsNullOrEmpty(config.GameDir) && File.Exists(IOPath.Combine(config.GameDir, "game_scarlett_master.exe"));
            list.Add(new Check("Game folder", string.IsNullOrEmpty(config.GameDir) ? "Not set" : config.GameDir, game,
                game ? null : "Set it on the General tab: the folder with game_scarlett_master.exe.", () => { settingsTab = "General"; RenderPage(); }, "Go to General"));
            return list;
        }

        void HardwareCard()
        {
            var checks = HardwareChecks();
            int bad = checks.Count(c => !c.Ok);
            var box = new StackPanel();
            foreach (var c in checks)
            {
                var g = new Grid { Margin = new Thickness(0, 9, 0, 9) };
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(34) });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(170) });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                var mark = new Border
                {
                    Width = 22, Height = 22, CornerRadius = new CornerRadius(6), VerticalAlignment = VerticalAlignment.Top,
                    Background = new SolidColorBrush(c.Ok ? Color.FromArgb(0x33, 0x3D, 0xDC, 0x97) : Color.FromArgb(0x33, 0xFF, 0x8A, 0x2B)),
                    Child = new TextBlock { Text = c.Ok ? "✓" : "!", FontSize = 12, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                        Foreground = new SolidColorBrush(c.Ok ? Color.FromRgb(0x3D, 0xDC, 0x97) : Color.FromRgb(0xFF, 0x8A, 0x2B)) },
                };
                g.Children.Add(mark);
                var name = new TextBlock { Text = c.Name, FontSize = 13.5, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 0, 0) };
                Grid.SetColumn(name, 1); g.Children.Add(name);
                var right = new StackPanel();
                right.Children.Add(new TextBlock { Text = c.Value, FontSize = 13, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) });
                if (!c.Ok && c.Advice != null)
                {
                    right.Children.Add(new TextBlock { Text = c.Advice, FontSize = 12, Foreground = new SolidColorBrush(Color.FromRgb(0xFF, 0xB0, 0x70)), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) });
                    if (c.Fix != null) { var fb = Btn(c.FixLabel ?? "Fix", c.Fix, margin: new Thickness(0, 8, 0, 0)); fb.HorizontalAlignment = HorizontalAlignment.Left; right.Children.Add(fb); }
                }
                Grid.SetColumn(right, 2); g.Children.Add(right);
                box.Children.Add(new Border { BorderBrush = (Brush)FindResource("StrokeSoft"), BorderThickness = new Thickness(0, 0, 0, 1), Child = g });
            }
            var acts = new StackPanel { Orientation = Orientation.Horizontal };
            acts.Children.Add(Pill(bad == 0 ? "READY" : $"{bad} TO CHECK", bad == 0 ? "#3DDC97" : "#FF8A2B"));
            acts.Children.Add(Btn("Check again", () => RenderPage(), margin: new Thickness(10, 0, 0, 0)));
            Page.Children.Add(Card("Detected configuration", bad == 0 ? "Everything Ember checks looks right for playing." : "Ember found something that can stop builds or slow them; what to do is under each.", box, acts));
        }

        // ---------------- About ----------------

        void AboutCards()
        {
            var ver = System.Reflection.Assembly.GetExecutingAssembly().GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
                .OfType<System.Reflection.AssemblyInformationalVersionAttribute>().FirstOrDefault()?.InformationalVersion ?? "";
            var plus = ver.IndexOf('+');
            string version = plus > 0 ? ver.Substring(0, plus) : ver, commit = plus > 0 ? ver.Substring(plus + 1, Math.Min(7, ver.Length - plus - 1)) : null;

            var v = new StackPanel();
            v.Children.Add(Row("Ember", "Launcher for GTA VI PC compatibility builds: installs, updates and runs them, with your saves, mods and achievements.", Pill("v" + version, "#FF8A2B")));
            if (commit != null) v.Children.Add(Row("Build", "The source it was built from, on GitHub.", Btn(commit, () => OpenUrl($"https://github.com/{SelfUpdate.Repo}/commit/{commit}"), margin: new Thickness(0))));
            var vl = new StackPanel { Orientation = Orientation.Horizontal };
            vl.Children.Add(Btn("GitHub", () => OpenUrl($"https://github.com/{SelfUpdate.Repo}"), margin: new Thickness(0)));
            vl.Children.Add(Btn("Report an issue", () => OpenUrl($"https://github.com/{SelfUpdate.Repo}/issues")));
            vl.Children.Add(Btn("Buy me a coffee", () => OpenUrl(SelfUpdate.Support), accent: true));
            v.Children.Add(Row("Links", null, vl));
            Page.Children.Add(Card("Ember", null, v));

            var cr = new StackPanel();
            cr.Children.Add(Row("Local Achievements", "Achievements, the checklist and the map in game, their names and icons, by Kindeeer.", Btn("Support on Ko-fi", () => OpenUrl(Achievements.Support), margin: new Thickness(0))));
            cr.Children.Add(Row("PortWatch", "The live board of builds, scores, reports and mods on Discover and the Mods tab.", Btn("portwatch-vi.xyz", () => OpenUrl("https://portwatch-vi.xyz"), margin: new Thickness(0))));
            var authors = Store.Installed().Select(r => r.Repo).Where(r => r != null && r.Contains('/')).Select(r => r.Split('/')[0]).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(a => a).ToList();
            cr.Children.Add(Row("The builds", authors.Count > 0 ? "Made by their own authors; the ones you have: " + string.Join(", ", authors) + "." : "Every build on Discover is made by its own author; Ember installs their releases as they publish them.", new StackPanel()));
            Page.Children.Add(Card("Credits", null, cr));

            var lic = new StackPanel();
            lic.Children.Add(Row("Ember", "GPL-3.0. Free to use, study, change and share; changes shared under the same licence.", Btn("Licence", () => OpenUrl($"https://github.com/{SelfUpdate.Repo}/blob/main/LICENSE"), margin: new Thickness(0))));
            lic.Children.Add(Row("Local Achievements", "GPL-3.0-or-later; its LICENSE ships with it in every build's mods folder.", Btn("Licence", () => OpenUrl(Achievements.LicenseUrl), margin: new Thickness(0))));
            lic.Children.Add(Row("Not affiliated", "Not affiliated with Rockstar Games, Take-Two, Microsoft, AMD or NVIDIA. Grand Theft Auto VI and its names and pictures belong to their owners.", new StackPanel()));
            Page.Children.Add(Card("Licences", null, lic));

            var keys = new StackPanel();
            foreach (var (what, key) in new[]
            {
                ("Command palette: jump to any build, page or action", "Ctrl+K"), ("Close a window or the palette", "Esc"), ("Previous / next picture in the gallery", "← →"),
                ("Controller: move · press · back", "D-pad / stick · A · B"), ("Controller: tabs · builds", "LB RB · LT RT"),
                ("Controller: play or stop · palette · Discover", "Start · Y · View"),
            })
                keys.Children.Add(Row(what, null, new Border { CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1), BorderBrush = (Brush)FindResource("StrokeSoft"), Padding = new Thickness(8, 3, 8, 3),
                    Child = new TextBlock { Text = key, FontSize = 12, FontFamily = (FontFamily)FindResource("MonoFont") } }));
            Page.Children.Add(Card("Keyboard and controller", null, keys));
        }
    }
}
