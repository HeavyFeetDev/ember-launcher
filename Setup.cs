using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using Microsoft.Win32;

namespace Ember
{
    /// Ember installs itself: the release's EmberSetup.exe is Ember. Started under that name (or with --setup) it shows
    /// this window instead of the launcher; "--uninstall-self" (from Windows' Apps list) shows the uninstaller.
    /// Everything is per user: no admin, the Apps entry lives under HKCU.
    public static class SetupInfo
    {
        public const string Key = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\Ember";
        public static string DefaultDir => System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Ember");
        public static string Version => typeof(SetupInfo).Assembly.GetName().Version is Version v ? $"{v.Major}.{v.Minor}.{v.Build}" : "";

        public static bool IsSetupStart(string[] args) =>
            args.Contains("--setup") || System.IO.Path.GetFileNameWithoutExtension(Environment.ProcessPath ?? "").Contains("setup", StringComparison.OrdinalIgnoreCase);

        public static string InstalledDir()
        {
            try { using var k = Registry.CurrentUser.OpenSubKey(Key); return k?.GetValue("InstallLocation") as string; } catch { return null; }
        }

        /// Whether this Ember is the installed one (Windows' Apps entry names its folder).
        public static bool IsInstalledHere()
        {
            var d = InstalledDir();
            return d != null && string.Equals(d.TrimEnd('\\'), AppContext.BaseDirectory.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
        }

        /// An installed Ember keeps its Apps entry's version current after it updates itself.
        public static void RefreshVersion()
        {
            try
            {
                using var k = Registry.CurrentUser.OpenSubKey(Key, writable: true);
                if (k == null) return;
                var dir = (k.GetValue("InstallLocation") as string ?? "").TrimEnd('\\');
                if (!string.Equals(dir, AppContext.BaseDirectory.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) return;
                if (k.GetValue("DisplayVersion") as string != Version) k.SetValue("DisplayVersion", Version);
            }
            catch { }
        }
    }

    public sealed class SetupWindow : Window
    {
        readonly bool uninstall;
        readonly StackPanel body = new StackPanel();
        readonly StackPanel footer = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        TextBox dirBox;
        TextBlock spaceText, errorText;
        CheckBox desktop, startMenu, launch, deleteData;
        ProgressBar bar;

        public SetupWindow(bool uninstall)
        {
            this.uninstall = uninstall;
            Title = uninstall ? "Uninstall Ember" : "Ember Setup";
            Width = 640; SizeToContent = SizeToContent.Height;
            WindowStyle = WindowStyle.None; AllowsTransparency = true; Background = Brushes.Transparent; ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            try { Icon = System.Windows.Media.Imaging.BitmapFrame.Create(new Uri("pack://application:,,,/ember.ico")); } catch { }
            FontFamily = (FontFamily)FindResource("UiFont");
            // A see-through window can't use ClearType: grayscale smoothing keeps text (the folder box included) crisp.
            TextOptions.SetTextRenderingMode(this, TextRenderingMode.Grayscale);
            TextOptions.SetTextFormattingMode(this, TextFormattingMode.Ideal);
            Foreground = (Brush)FindResource("Text");

            // The panel: deep violet glass with the sunset glowing behind the logo.
            var root = new Grid();
            var glow = new Border
            {
                CornerRadius = new CornerRadius(22), IsHitTestVisible = false,
                Background = new RadialGradientBrush { Center = new Point(0.5, 0.05), GradientOrigin = new Point(0.5, 0.05), RadiusX = 0.8, RadiusY = 0.55, GradientStops = { new GradientStop(Color.FromArgb(0x70, 0xFF, 0x2E, 0x88), 0), new GradientStop(Color.FromArgb(0x26, 0x7B, 0x2E, 0xFF), 0.5), new GradientStop(Color.FromArgb(0, 0x7B, 0x2E, 0xFF), 1) } },
            };
            var panel = new Border
            {
                CornerRadius = new CornerRadius(22), Margin = new Thickness(18), BorderThickness = new Thickness(1),
                Background = new LinearGradientBrush(Color.FromRgb(0x1C, 0x0E, 0x24), Color.FromRgb(0x0B, 0x08, 0x10), 90),
                BorderBrush = new LinearGradientBrush(Color.FromArgb(0x55, 255, 255, 255), Color.FromArgb(0x12, 255, 255, 255), 90),
                Effect = new DropShadowEffect { BlurRadius = 36, ShadowDepth = 10, Opacity = 0.55, Color = Colors.Black },
            };
            var inner = new Grid();
            inner.Children.Add(glow);
            var stack = new StackPanel { Margin = new Thickness(36, 30, 36, 28) };
            stack.Children.Add(Header());
            stack.Children.Add(body);
            footer.Margin = new Thickness(0, 22, 0, 0);
            stack.Children.Add(footer);
            inner.Children.Add(stack);
            var close = new Button { Content = "✕", Style = (Style)FindResource("ChromeButton"), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 6, 6, 0) };
            close.Click += (s, e) => Close();
            inner.Children.Add(close);
            panel.Child = inner;
            root.Children.Add(panel);
            Content = root;
            MouseLeftButtonDown += (s, e) => { if (e.OriginalSource is not TextBox) try { DragMove(); } catch { } };

            if (uninstall) ShowUninstall(); else ShowInstall();
            Loaded += async (s, e) => await TestSwitches();
        }

        /// Test switches: --snapshot <png> renders this window; --auto-install <folder> installs there without asking;
        /// --auto uninstalls (keeping what the switches default to). Each writes setup-test.log next to this exe.
        async Task TestSwitches()
        {
            var a = Environment.GetCommandLineArgs();
            var log = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(Environment.ProcessPath), "setup-test.log");
            int snap = Array.IndexOf(a, "--snapshot");
            if (snap >= 0 && snap + 1 < a.Length)
            {
                await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                await Task.Delay(400);
                var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap((int)ActualWidth, (int)ActualHeight, 96, 96, PixelFormats.Pbgra32);
                rtb.Render((Visual)Content);
                var enc = new System.Windows.Media.Imaging.PngBitmapEncoder(); enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(rtb));
                using (var f = File.Create(a[snap + 1])) enc.Save(f);
                Close(); return;
            }
            int ai = Array.IndexOf(a, "--auto-install");
            if (!uninstall && ai >= 0 && ai + 1 < a.Length)
            {
                dirBox.Text = a[ai + 1]; launch.IsChecked = false;
                if (a.Contains("--no-desktop")) desktop.IsChecked = false;
                await Install();
                File.AppendAllText(log, $"install -> {a[ai + 1]}: {(body.Children.OfType<TextBlock>().FirstOrDefault()?.Text ?? "?")} {errorText?.Text}{Environment.NewLine}");
                Close(); return;
            }
            if (uninstall && a.Contains("--auto"))
            {
                if (deleteLegacy != null && !a.Contains("--with-legacy")) deleteLegacy.IsChecked = false;   // tests never touch AppData
                Uninstall();
                File.AppendAllText(log, $"uninstall: {(body.Children.OfType<TextBlock>().FirstOrDefault()?.Text ?? "?")}{Environment.NewLine}");
                Close();
            }
        }

        FrameworkElement Header()
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 22) };
            row.Children.Add(Flame(64));
            var t = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(18, 0, 0, 0) };
            t.Children.Add(new TextBlock { Text = "EMBER", FontSize = 34, FontWeight = FontWeights.Bold, FontFamily = (FontFamily)FindResource("DisplayFont"), Foreground = new LinearGradientBrush(Colors.White, Color.FromRgb(0xFF, 0xD9, 0xE6), 0) });
            t.Children.Add(new TextBlock { Text = (uninstall ? "UNINSTALL" : "SETUP") + $"  ·  v{SetupInfo.Version}", FontSize = 11.5, FontWeight = FontWeights.SemiBold, Foreground = new SolidColorBrush(Color.FromRgb(0xFF, 0x6F, 0xA8)), Margin = new Thickness(2, 2, 0, 0) });
            row.Children.Add(t);
            return row;
        }

        /// The Sunset flame, drawn (no image files): sunset gradient, horizon stripes cut out.
        public static FrameworkElement Flame(double size)
        {
            const string fl = "M50,4 C74,32 96,50 96,80 C96,106 76,124 50,124 C24,124 4,106 4,80 C4,56 22,42 36,24 C38,42 46,52 56,54 C52,38 48,20 50,4 Z";
            var geo = new CombinedGeometry(GeometryCombineMode.Exclude, Geometry.Parse(fl),
                new GeometryGroup { Children = { new RectangleGeometry(new Rect(0, 83, 100, 4)), new RectangleGeometry(new Rect(0, 95, 100, 5)), new RectangleGeometry(new Rect(0, 108, 100, 6.5)) } });
            var sun = new LinearGradientBrush { StartPoint = new Point(0.5, 0), EndPoint = new Point(0.5, 1), GradientStops = { new GradientStop(Color.FromRgb(0xFF, 0xD6, 0x6E), 0), new GradientStop(Color.FromRgb(0xFF, 0x7A, 0x2E), 0.33), new GradientStop(Color.FromRgb(0xFF, 0x2E, 0x88), 0.66), new GradientStop(Color.FromRgb(0x7B, 0x2E, 0xFF), 1) } };
            var canvas = new Canvas { Width = 100, Height = 128 };
            canvas.Children.Add(new System.Windows.Shapes.Path { Data = geo, Fill = sun, Effect = new DropShadowEffect { Color = Color.FromRgb(0xFF, 0x2E, 0x88), BlurRadius = 24, ShadowDepth = 0, Opacity = 0.55 } });
            return new Viewbox { Width = size, Height = size * 1.28, Child = canvas };
        }

        static TextBlock Muted(string text, double size = 12.5) => new TextBlock { Text = text, FontSize = size, Foreground = (Brush)Application.Current.FindResource("Muted"), TextWrapping = TextWrapping.Wrap };

        FrameworkElement SwitchRow(string title, string sub, bool on, out CheckBox box)
        {
            var g = new Grid { Margin = new Thickness(0, 7, 0, 7) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var t = new StackPanel();
            t.Children.Add(new TextBlock { Text = title, FontSize = 14, FontWeight = FontWeights.SemiBold });
            if (sub != null) t.Children.Add(Muted(sub, 12));
            g.Children.Add(t);
            box = new CheckBox { Style = (Style)FindResource("Switch"), IsChecked = on, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(box, 1); g.Children.Add(box);
            return g;
        }

        Button Btn(string text, bool accent, Action click)
        {
            var b = new Button { Content = text, Margin = new Thickness(10, 0, 0, 0), Padding = new Thickness(22, 10, 22, 10), MinWidth = 110 };
            if (accent) b.Style = (Style)FindResource("AccentButton");
            b.Click += (s, e) => click();
            return b;
        }

        // ---------------- install ----------------

        void ShowInstall()
        {
            body.Children.Clear(); footer.Children.Clear();
            var existing = SetupInfo.InstalledDir();
            body.Children.Add(new TextBlock { Text = existing != null ? "Update Ember" : "Install Ember", FontSize = 20, FontWeight = FontWeights.SemiBold, FontFamily = (FontFamily)FindResource("DisplayFont") });
            body.Children.Add(Muted(existing != null
                ? "Ember is already installed. Installing again updates it in place; your builds, saves and settings stay."
                : "The AMD-first compatibility launcher. Choose where it goes; builds you install later are kept in a forks folder there.", 13));
            body.Children.Add(new TextBlock { Text = "Install to", FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = (Brush)FindResource("Muted"), Margin = new Thickness(0, 20, 0, 6) });
            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            dirBox = new TextBox { Text = existing ?? SetupInfo.DefaultDir, VerticalAlignment = VerticalAlignment.Center };
            TextOptions.SetTextRenderingMode(dirBox, TextRenderingMode.Grayscale);
            dirBox.TextChanged += (s, e) => UpdateSpace();
            row.Children.Add(dirBox);
            var browse = Btn("Browse…", false, () =>
            {
                var dlg = new OpenFolderDialog { Title = "Where should Ember go?", InitialDirectory = Directory.Exists(dirBox.Text) ? dirBox.Text : null };
                if (dlg.ShowDialog(this) == true) dirBox.Text = dlg.FolderName.EndsWith("Ember", StringComparison.OrdinalIgnoreCase) ? dlg.FolderName : System.IO.Path.Combine(dlg.FolderName, "Ember");
            });
            Grid.SetColumn(browse, 1); row.Children.Add(browse);
            body.Children.Add(row);
            spaceText = Muted("", 12); spaceText.Margin = new Thickness(2, 6, 0, 10);
            body.Children.Add(spaceText);
            body.Children.Add(SwitchRow("Desktop shortcut", null, true, out desktop));
            body.Children.Add(SwitchRow("Start menu shortcut", "Find Ember in Start and search.", true, out startMenu));
            body.Children.Add(SwitchRow("Launch Ember when done", null, true, out launch));
            errorText = new TextBlock { Foreground = new SolidColorBrush(Color.FromRgb(0xFF, 0x6B, 0x6B)), FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0), Visibility = Visibility.Collapsed };
            body.Children.Add(errorText);
            bar = new ProgressBar { Height = 4, Margin = new Thickness(0, 14, 0, 0), IsIndeterminate = true, Visibility = Visibility.Collapsed, Foreground = (Brush)FindResource("AccentGrad"), Background = new SolidColorBrush(Color.FromArgb(0x30, 255, 255, 255)), BorderThickness = new Thickness(0) };
            body.Children.Add(bar);
            footer.Children.Add(Btn("Cancel", false, Close));
            footer.Children.Add(Btn(existing != null ? "Update" : "Install", true, async () => await Install()));
            UpdateSpace();
        }

        void UpdateSpace()
        {
            try
            {
                var root = System.IO.Path.GetPathRoot(System.IO.Path.GetFullPath(dirBox.Text));
                var d = new DriveInfo(root);
                spaceText.Text = $"{d.AvailableFreeSpace / 1073741824.0:0} GB free on {root.TrimEnd('\\')}. Ember is about 75 MB; each build you install takes 1 to 5 GB.";
            }
            catch { spaceText.Text = "Choose a folder on a drive with room for your builds."; }
        }

        async Task Install()
        {
            string dir;
            try { dir = System.IO.Path.GetFullPath(dirBox.Text.Trim()); }
            catch { Error("That isn't a valid folder."); return; }
            if (dir.Length < 4 || dir.TrimEnd('\\').Length <= 3) { Error("Pick a folder, not the root of a drive."); return; }
            errorText.Visibility = Visibility.Collapsed;
            bar.Visibility = Visibility.Visible;
            foreach (UIElement c in footer.Children) c.IsEnabled = false;
            bool wantDesktop = desktop.IsChecked == true, wantStart = startMenu.IsChecked == true, wantLaunch = launch.IsChecked == true;
            var target = System.IO.Path.Combine(dir, "Ember.exe");
            try
            {
                await Task.Run(() =>
                {
                    // An Ember already running from there is closed first (its window is asked to close, then it is ended).
                    foreach (var p in Process.GetProcessesByName("Ember"))
                    {
                        try
                        {
                            if (p.Id == Environment.ProcessId || !string.Equals(p.MainModule?.FileName, target, StringComparison.OrdinalIgnoreCase)) continue;
                            p.CloseMainWindow();
                            if (!p.WaitForExit(6000)) { p.Kill(); p.WaitForExit(3000); }
                        }
                        catch { }
                    }
                    Directory.CreateDirectory(dir);
                    var me = Environment.ProcessPath;
                    if (!string.Equals(me, target, StringComparison.OrdinalIgnoreCase))
                    {
                        var tmp = target + ".new";
                        File.Copy(me, tmp, true);
                        if (File.Exists(target)) File.Delete(target);
                        File.Move(tmp, target);
                    }
                    WriteLicense(dir);
                    var desk = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Ember.lnk");
                    var start = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "Ember.lnk");
                    if (wantDesktop) Shortcut(desk, target); else if (File.Exists(desk) && LinkTarget(desk) == target) File.Delete(desk);
                    if (wantStart) Shortcut(start, target); else if (File.Exists(start) && LinkTarget(start) == target) File.Delete(start);
                    using var k = Registry.CurrentUser.CreateSubKey(SetupInfo.Key);
                    k.SetValue("DisplayName", "Ember");
                    k.SetValue("DisplayVersion", SetupInfo.Version);
                    k.SetValue("Publisher", "HeavyFeetDev");
                    k.SetValue("DisplayIcon", $"\"{target}\",0");
                    k.SetValue("InstallLocation", dir);
                    k.SetValue("UninstallString", $"\"{target}\" --uninstall-self");
                    k.SetValue("URLInfoAbout", "https://github.com/" + SelfUpdate.Repo);
                    k.SetValue("HelpLink", "https://github.com/" + SelfUpdate.Repo + "/issues");
                    k.SetValue("NoModify", 1, RegistryValueKind.DWord);
                    k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
                    k.SetValue("EstimatedSize", (int)(new FileInfo(target).Length / 1024), RegistryValueKind.DWord);
                    k.SetValue("InstallDate", DateTime.Now.ToString("yyyyMMdd"));
                });
            }
            catch (Exception ex)
            {
                bar.Visibility = Visibility.Collapsed;
                foreach (UIElement c in footer.Children) c.IsEnabled = true;
                Error("Install failed: " + ex.Message);
                return;
            }
            Done("Ember is installed", $"In {dir}." + (wantDesktop || wantStart ? " Shortcuts are ready." : "") + " Ember updates itself from now on.", wantLaunch ? target : null);
        }

        void Error(string text) { errorText.Text = text; errorText.Visibility = Visibility.Visible; }

        void Done(string title, string text, string launchExe)
        {
            body.Children.Clear(); footer.Children.Clear();
            var check = new Grid { Width = 56, Height = 56, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 4, 0, 14) };
            check.Children.Add(new Ellipse { Fill = new SolidColorBrush(Color.FromArgb(0x30, 0x3D, 0xDC, 0x97)), Stroke = new SolidColorBrush(Color.FromRgb(0x3D, 0xDC, 0x97)), StrokeThickness = 1.5 });
            check.Children.Add(new System.Windows.Shapes.Path { Data = Geometry.Parse("M17,29 L25,37 L40,20"), Stroke = new SolidColorBrush(Color.FromRgb(0x3D, 0xDC, 0x97)), StrokeThickness = 3.5, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round });
            body.Children.Add(check);
            body.Children.Add(new TextBlock { Text = title, FontSize = 22, FontWeight = FontWeights.SemiBold, FontFamily = (FontFamily)FindResource("DisplayFont") });
            body.Children.Add(Muted(text, 13));
            if (launchExe != null)
                footer.Children.Add(Btn("Launch Ember", true, () => { try { Process.Start(new ProcessStartInfo(launchExe) { UseShellExecute = true, WorkingDirectory = System.IO.Path.GetDirectoryName(launchExe) }); } catch { } Close(); }));
            footer.Children.Add(Btn("Close", launchExe == null, Close));
        }

        static void WriteLicense(string dir)
        {
            try
            {
                using var s = typeof(SetupWindow).Assembly.GetManifestResourceStream("LICENSE.txt");
                if (s == null) return;
                using var f = File.Create(System.IO.Path.Combine(dir, "LICENSE.txt"));
                s.CopyTo(f);
            }
            catch { }
        }

        static void Shortcut(string path, string target)
        {
            var shellType = Type.GetTypeFromProgID("WScript.Shell");
            dynamic shell = Activator.CreateInstance(shellType);
            dynamic lnk = shell.CreateShortcut(path);
            lnk.TargetPath = target;
            lnk.WorkingDirectory = System.IO.Path.GetDirectoryName(target);
            lnk.IconLocation = target + ",0";
            lnk.Description = "Ember: the AMD-first compatibility launcher";
            lnk.Save();
            Marshal.FinalReleaseComObject(lnk); Marshal.FinalReleaseComObject(shell);
        }

        static string LinkTarget(string path)
        {
            try
            {
                dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
                dynamic lnk = shell.CreateShortcut(path);
                string t = lnk.TargetPath;
                Marshal.FinalReleaseComObject(lnk); Marshal.FinalReleaseComObject(shell);
                return t;
            }
            catch { return null; }
        }

        // ---------------- uninstall ----------------

        /// Folders the builds kept in AppData before Ember gave them their own (larp's, victory-bogdy's, VIctory's).
        static string[] LegacyDirs()
        {
            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            return new[] { "larp", "VIctoryBogdy", "victory" }.Select(n => System.IO.Path.Combine(local, n)).Where(Directory.Exists).ToArray();
        }

        static long SizeOf(string dir)
        {
            try { return new DirectoryInfo(dir).EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true }).Sum(f => f.Length); }
            catch { return 0; }
        }

        static string Gb(long bytes) => bytes >= 1073741824 ? $"{bytes / 1073741824.0:0.0} GB" : $"{bytes / 1048576.0:0} MB";

        CheckBox deleteLegacy;

        void ShowUninstall()
        {
            body.Children.Clear(); footer.Children.Clear();
            var dir = AppContext.BaseDirectory.TrimEnd('\\');
            var forks = Store.Root;
            long forkBytes = Directory.Exists(forks) ? SizeOf(forks) : 0;
            var legacy = LegacyDirs();
            long legacyBytes = legacy.Sum(SizeOf);
            body.Children.Add(new TextBlock { Text = "Uninstall Ember", FontSize = 20, FontWeight = FontWeights.SemiBold, FontFamily = (FontFamily)FindResource("DisplayFont") });
            body.Children.Add(Muted($"Removes Ember from {dir}, its shortcuts (including \"Play\" ones), its taskbar list and its entry in Windows' Apps list. The game's own folder is never touched.", 13));
            body.Children.Add(new Border { Height = 14 });
            body.Children.Add(SwitchRow($"Delete installed builds, saves and caches  ·  {Gb(forkBytes)}",
                $"Every build Ember installed, with its saves, save backups, shader caches, screenshots and logs ({forks}). Switch off to keep your saves for a reinstall.", true, out deleteData));
            if (legacy.Length > 0)
                body.Children.Add(SwitchRow($"Delete the builds' old folders in AppData  ·  {Gb(legacyBytes)}",
                    "What builds kept before Ember gave them their own folders: " + string.Join(", ", legacy.Select(System.IO.Path.GetFileName)) + " in %LOCALAPPDATA%. Includes the original copies of saves Ember moved in.", true, out deleteLegacy));
            var warn = Muted("", 12);
            warn.Foreground = new SolidColorBrush(Color.FromRgb(0xFF, 0xB0, 0x6B));
            warn.Margin = new Thickness(0, 8, 0, 0);
            void Warn() => warn.Text = deleteData.IsChecked == true ? "Your saves for these builds will be deleted too. Back them up first (Saves tab) if you want to keep them." : "";
            deleteData.Click += (s, e) => Warn();
            Warn();
            body.Children.Add(warn);
            footer.Children.Add(Btn("Cancel", false, Close));
            footer.Children.Add(Btn("Uninstall", true, Uninstall));
        }

        void Uninstall()
        {
            var dir = AppContext.BaseDirectory.TrimEnd('\\');
            var exe = Environment.ProcessPath;
            bool all = deleteData.IsChecked == true, old = deleteLegacy?.IsChecked == true;
            // Only ever this Ember's own folder, and only when Windows' Apps entry names it (or there is none).
            var reg = (SetupInfo.InstalledDir() ?? dir).TrimEnd('\\');
            if (!string.Equals(reg, dir, StringComparison.OrdinalIgnoreCase) || dir.Length <= 3 || !File.Exists(System.IO.Path.Combine(dir, "Ember.exe")))
            { MessageBox.Show(this, "This copy of Ember isn't the installed one, so nothing was removed.", "Uninstall Ember"); return; }
            if (Process.GetProcessesByName("larp").Concat(Process.GetProcessesByName("victory-amd")).Concat(Process.GetProcessesByName("MiniXS")).Any())
            { MessageBox.Show(this, "A game is running. Close it first, then uninstall.", "Uninstall Ember"); return; }
            foreach (var p in Process.GetProcessesByName("Ember"))
                try { if (p.Id != Environment.ProcessId && string.Equals(p.MainModule?.FileName, exe, StringComparison.OrdinalIgnoreCase)) { p.CloseMainWindow(); if (!p.WaitForExit(6000)) p.Kill(); } } catch { }
            // Shortcuts that start this Ember: the setup's and any "Play <build>" ones.
            foreach (var folder in new[] { Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), Environment.GetFolderPath(Environment.SpecialFolder.Programs) })
                try { foreach (var lnk in Directory.GetFiles(folder, "*.lnk")) if (string.Equals(LinkTarget(lnk), exe, StringComparison.OrdinalIgnoreCase)) File.Delete(lnk); } catch { }
            // Windows' records of Ember: the Apps entry, the taskbar list, the tray icon's record.
            try { Registry.CurrentUser.DeleteSubKeyTree(SetupInfo.Key, false); } catch { }
            try { var jl = new System.Windows.Shell.JumpList(); System.Windows.Shell.JumpList.SetJumpList(Application.Current, jl); jl.Apply(); } catch { }
            try
            {
                using var root = Registry.CurrentUser.OpenSubKey(@"Control Panel\NotifyIconSettings", writable: true);
                if (root != null)
                    foreach (var name in root.GetSubKeyNames())
                    {
                        bool mine; using (var k = root.OpenSubKey(name)) mine = string.Equals(k?.GetValue("ExecutablePath") as string, exe, StringComparison.OrdinalIgnoreCase);
                        if (mine) root.DeleteSubKeyTree(name, false);
                    }
            }
            catch { }
            // Folders: Ember's own (everything, or all but forks and settings), Ember's forks folder when it sits outside
            // (a portable layout), and the builds' old AppData folders. They go once this program has exited; rd removes
            // the cache folders' junctions without following them.
            var targets = new System.Collections.Generic.List<string> { dir };
            var forks = Store.Root.TrimEnd('\\');
            if (all && !forks.StartsWith(dir + "\\", StringComparison.OrdinalIgnoreCase) && System.IO.Path.GetFileName(forks).Equals("forks", StringComparison.OrdinalIgnoreCase)) targets.Add(forks);
            if (old) targets.AddRange(LegacyDirs());
            var keep = all ? "" : "forks scarlet.json";
            var script =
                "$p=" + Environment.ProcessId + "; while (Get-Process -Id $p -ErrorAction SilentlyContinue) { Start-Sleep -Milliseconds 300 }; " +
                "$keep=($env:EMBER_KEEP -split ' ') | Where-Object { $_ }; $first=$true; " +
                "foreach ($d in ($env:EMBER_DIRS -split '\\|')) { if (-not $d -or -not (Test-Path -LiteralPath $d)) { $first=$false; continue }; " +
                "Get-ChildItem -LiteralPath $d -Force | Where-Object { -not $first -or $keep -notcontains $_.Name } | ForEach-Object { if ($_.PSIsContainer) { cmd /c rd /s /q \"$($_.FullName)\" } else { Remove-Item -LiteralPath $_.FullName -Force } }; " +
                "if (-not (Get-ChildItem -LiteralPath $d -Force)) { Remove-Item -LiteralPath $d -Force }; $first=$false }";
            var psi = new ProcessStartInfo("powershell.exe", $"-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -Command \"{script.Replace("\"", "\\\"")}\"") { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = System.IO.Path.GetTempPath() };
            psi.Environment["EMBER_DIRS"] = string.Join("|", targets);
            psi.Environment["EMBER_KEEP"] = keep;
            Process.Start(psi);
            Done("Ember is uninstalled",
                all ? "Ember, its builds, saves and caches are being removed." + (old ? " So are the builds' old AppData folders." : "")
                    : "Ember is removed. Your builds, saves and settings are still in its forks folder, ready for a reinstall.", null);
        }
    }
}
