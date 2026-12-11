using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Threading;
using IOPath = System.IO.Path;

namespace Ember
{
    /// Right-click menus on builds, illustrated empty states, and stacked notifications with actions.
    public partial class MainWindow
    {
        // ================= right-click menus =================

        static Style menuStyle, itemStyle, sepStyle;

        static void MenuStyles()
        {
            if (menuStyle != null) return;
            const string ns = "xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'";
            menuStyle = (Style)XamlReader.Parse($@"<Style {ns} TargetType='ContextMenu'>
  <Setter Property='OverridesDefaultStyle' Value='True'/>
  <Setter Property='HasDropShadow' Value='False'/>
  <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='ContextMenu'>
    <Border Margin='10' Padding='6' CornerRadius='12' BorderThickness='1' MinWidth='230'>
      <Border.Background><LinearGradientBrush StartPoint='0,0' EndPoint='0,1'><GradientStop Color='#F2262632' Offset='0'/><GradientStop Color='#F0141419' Offset='1'/></LinearGradientBrush></Border.Background>
      <Border.BorderBrush><LinearGradientBrush StartPoint='0,0' EndPoint='0,1'><GradientStop Color='#50FFFFFF' Offset='0'/><GradientStop Color='#14FFFFFF' Offset='1'/></LinearGradientBrush></Border.BorderBrush>
      <Border.Effect><DropShadowEffect Color='Black' BlurRadius='22' ShadowDepth='5' Opacity='0.55'/></Border.Effect>
      <StackPanel IsItemsHost='True'/>
    </Border>
  </ControlTemplate></Setter.Value></Setter>
</Style>");
            itemStyle = (Style)XamlReader.Parse($@"<Style {ns} TargetType='MenuItem'>
  <Setter Property='OverridesDefaultStyle' Value='True'/>
  <Setter Property='Foreground' Value='#F2F2F7'/>
  <Setter Property='FontSize' Value='13'/>
  <Setter Property='Cursor' Value='Hand'/>
  <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='MenuItem'>
    <Border x:Name='bd' CornerRadius='8' Padding='10,8,16,8' Background='Transparent'>
      <StackPanel Orientation='Horizontal'>
        <TextBlock Text='{{TemplateBinding Tag}}' Width='24' Foreground='#9A9AB0' FontFamily='Segoe UI Symbol'/>
        <ContentPresenter ContentSource='Header' RecognizesAccessKey='False'/>
      </StackPanel>
    </Border>
    <ControlTemplate.Triggers>
      <Trigger Property='IsHighlighted' Value='True'><Setter TargetName='bd' Property='Background' Value='#22FFFFFF'/></Trigger>
      <Trigger Property='IsEnabled' Value='False'><Setter Property='Opacity' Value='0.4'/></Trigger>
    </ControlTemplate.Triggers>
  </ControlTemplate></Setter.Value></Setter>
</Style>");
            sepStyle = (Style)XamlReader.Parse($@"<Style {ns} TargetType='Separator'>
  <Setter Property='OverridesDefaultStyle' Value='True'/>
  <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='Separator'><Border Height='1' Margin='8,5' Background='#1FFFFFFF'/></ControlTemplate></Setter.Value></Setter>
</Style>");
        }

        ContextMenu GlassMenu(IEnumerable<(string icon, string text, Action run, bool enabled, bool danger)> items)
        {
            MenuStyles();
            var m = new ContextMenu { Style = menuStyle };
            foreach (var (icon, text, run, enabled, danger) in items)
            {
                if (text == null) { m.Items.Add(new Separator { Style = sepStyle }); continue; }
                var mi = new MenuItem { Style = itemStyle, Header = text, Tag = icon, IsEnabled = enabled };
                if (danger) mi.Header = new TextBlock { Text = text, Foreground = new SolidColorBrush(Color.FromRgb(0xFF, 0x6B, 0x8E)) };
                mi.Click += (s, e) => run();
                m.Items.Add(mi);
            }
            return m;
        }

        /// A build's right-click menu in the sidebar.
        void AttachBuildMenu(FrameworkElement el, Profile p)
        {
            el.ContextMenuOpening += (s, e) => el.ContextMenu = BuildMenu(p);
            el.ContextMenu = GlassMenu(new[] { ("", "", (Action)(() => { }), true, false) });   // replaced as it opens
        }

        ContextMenu BuildMenu(Profile p)
        {
            {
                bool idle = !Busy;
                var dir = p.Kind == "custom" ? IOPath.GetDirectoryName(p.Exe ?? "") : p.RunnerDir;
                var items = new List<(string, string, Action, bool, bool)>
                {
                    ("▶", $"Play {Label(p)}", (Action)(() => { LeaveDiscover(); Select(p); StartPlay(false); }), idle, false),
                };
                if (p.Kind == "larp") items.Add(("▷", "Play without mods", () => { LeaveDiscover(); Select(p); StartPlay(clean: true); }, idle, false));
                if (p == running && Busy) items.Add(("■", "Stop game", () => { Select(p); Play_Click(null, null); }, true, true));
                items.Add((null, null, null, true, false));
                if (p.Kind != "custom") items.Add(("⚙", "Graphics settings", () => { LeaveDiscover(); Select(p); GoTab("Graphics"); }, true, false));
                if (p.Kind != "custom") items.Add(("✦", "Mods", () => { LeaveDiscover(); Select(p); GoTab("Mods"); }, true, false));
                items.Add(("📁", "Open folder", () => OpenFolder(dir), Directory.Exists(dir), false));
                items.Add(("⧉", "Create desktop shortcut", () => CreateDesktopShortcut(p), true, false));
                if (p.Kind != "custom" && InstallRecord.Load(p.RunnerDir ?? "") != null)
                {
                    items.Add((null, null, null, true, false));
                    items.Add(("✕", "Uninstall…", () => { LeaveDiscover(); Select(p); Uninstall(p); }, idle, true));
                }
                return GlassMenu(items);
            }
        }

        /// --menu-demo f.png: opens the first build's menu and saves it as a picture; --toast-demo: three stacked toasts.
        void PolishDemos(string[] a)
        {
            if (a.Contains("--toast-demo"))
            {
                ShowToast("Kerosene v0.10.2 installed (14 files)", true, "Play now", () => { });
                ShowToast("Saved", true);
                ShowToast("Close the game first: mods load when it starts.", false);
            }
            int i = Array.IndexOf(a, "--menu-demo");
            if (i < 0 || i + 1 >= a.Length || cur == null) return;
            var m = BuildMenu(cur);
            m.PlacementTarget = PlayBtn; m.IsOpen = true;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                m.UpdateLayout();
                var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap((int)m.ActualWidth, (int)m.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                rtb.Render(m);
                var enc = new System.Windows.Media.Imaging.PngBitmapEncoder(); enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(rtb));
                using (var fs = File.Create(a[i + 1])) enc.Save(fs);
                m.IsOpen = false;
            }), DispatcherPriority.ApplicationIdle);
        }

        void GoTab(string name)
        {
            if (FindName("Nav" + name) is RadioButton rb) { if (rb.IsChecked == true) { page = name; Render(); } else rb.IsChecked = true; return; }
            page = name; Render();
        }

        // ================= illustrated empty states =================

        /// A line-art flame in Ember's colours.
        static FrameworkElement LineFlame(double size)
        {
            var grad = new LinearGradientBrush(Color.FromRgb(0xFF, 0xB3, 0x47), Color.FromRgb(0x9B, 0x4D, 0xFF), 90);
            var g = new Canvas { Width = 100, Height = 110 };
            g.Children.Add(new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse("M 50,6 C 58,30 84,44 84,72 C 84,92 68,104 50,104 C 32,104 16,92 16,72 C 16,54 28,44 34,30 C 38,42 42,48 48,52 C 54,38 54,22 50,6 Z"),
                Stroke = grad, StrokeThickness = 3.2, StrokeLineJoin = PenLineJoin.Round, Fill = new SolidColorBrush(Color.FromArgb(0x14, 0xFF, 0x2E, 0x88)),
            });
            g.Children.Add(new System.Windows.Shapes.Path { Data = Geometry.Parse("M 50,62 C 56,72 64,76 64,86 C 64,94 58,98 50,98 C 42,98 36,94 36,86 C 36,78 44,74 50,62 Z"), Stroke = grad, StrokeThickness = 2.4, Opacity = 0.7 });
            foreach (var (x, y, r) in new[] { (88.0, 20.0, 3.0), (12.0, 34.0, 2.2), (94.0, 48.0, 1.8) })
            {
                var e = new Ellipse { Width = r * 2, Height = r * 2, Fill = grad, Opacity = 0.75 };
                Canvas.SetLeft(e, x - r); Canvas.SetTop(e, y - r); g.Children.Add(e);
            }
            return new Viewbox { Width = size, Height = size * 1.1, Child = g };
        }

        /// An empty state: a line-art flame, a friendly line, and (when there is one) the next thing to do.
        Border EmptyArt(string title, string text, string action = null, Action run = null)
        {
            var sp = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 16, 0, 16) };
            var f = LineFlame(64); f.HorizontalAlignment = HorizontalAlignment.Center; f.Margin = new Thickness(0, 0, 0, 14);
            sp.Children.Add(f);
            sp.Children.Add(new TextBlock { Text = title, FontSize = 18, FontWeight = FontWeights.SemiBold, FontFamily = (FontFamily)FindResource("DisplayFont"), HorizontalAlignment = HorizontalAlignment.Center });
            sp.Children.Add(new TextBlock { Text = text, FontSize = 13, Foreground = (Brush)FindResource("Muted"), TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, MaxWidth = 460, Margin = new Thickness(0, 6, 0, 0), HorizontalAlignment = HorizontalAlignment.Center });
            if (action != null && run != null)
            {
                var b = Btn(action, run, accent: true); b.HorizontalAlignment = HorizontalAlignment.Center; b.Margin = new Thickness(0, 16, 0, 0);
                sp.Children.Add(b);
            }
            var card = Glass(new Border { CornerRadius = new CornerRadius(16), BorderThickness = new Thickness(1), Padding = new Thickness(24), Margin = new Thickness(0, 0, 0, 14), Child = sp });
            HoverGlow(card);
            return card;
        }

        // ================= stacked notifications =================

        StackPanel toastStack;

        void InitToasts()
        {
            Toast.Visibility = Visibility.Collapsed;
            toastStack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 28, 24), Width = 400 };
            Grid.SetRow(toastStack, Grid.GetRow(Toast));
            Grid.SetColumn(toastStack, Grid.GetColumn(Toast));
            Grid.SetColumnSpan(toastStack, Grid.GetColumnSpan(Toast));
            Panel.SetZIndex(toastStack, 50);
            ((Panel)Toast.Parent).Children.Add(toastStack);
        }

        /// A notification with a button (e.g. "Play now"); it stays a little longer.
        void ToastAct(string text, string action, Action run, bool ok = true) => ShowToast(text, ok, action, run);

        void ShowToast(string text, bool ok, string action = null, Action run = null)
        {
            if (toastStack == null) { ToastText.Text = text; return; }
            // The same message again just restarts its timer.
            var same = toastStack.Children.OfType<Border>().FirstOrDefault(b => (b.Tag as string) == text);
            if (same != null) toastStack.Children.Remove(same);
            while (toastStack.Children.Count >= 4) toastStack.Children.RemoveAt(0);

            var accent = ok ? Color.FromRgb(0x3D, 0xDC, 0x97) : Color.FromRgb(0xFF, 0x8A, 0x2B);
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var icon = new Border { Width = 24, Height = 24, CornerRadius = new CornerRadius(12), VerticalAlignment = VerticalAlignment.Top, Background = new SolidColorBrush(Color.FromArgb(0x2A, accent.R, accent.G, accent.B)), Child = new TextBlock { Text = ok ? "✓" : "!", FontSize = 12, FontWeight = FontWeights.Bold, Foreground = new SolidColorBrush(accent), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } };
            g.Children.Add(icon);
            var body = new StackPanel { Margin = new Thickness(12, 2, 8, 0) };
            body.Children.Add(new TextBlock { Text = text, FontSize = 13, TextWrapping = TextWrapping.Wrap });
            Border card = null;
            void Close()
            {
                if (card == null || !toastStack.Children.Contains(card)) return;
                if (ReducedMotion) { toastStack.Children.Remove(card); return; }
                var a = new DoubleAnimation(0, TimeSpan.FromMilliseconds(220));
                a.Completed += (s, e) => toastStack.Children.Remove(card);
                card.BeginAnimation(OpacityProperty, a);
            }
            if (action != null && run != null)
            {
                var b = Btn(action, () => { Close(); run(); }, accent: true);
                b.HorizontalAlignment = HorizontalAlignment.Left; b.Margin = new Thickness(0, 9, 0, 1); b.Padding = new Thickness(14, 5, 14, 5);
                body.Children.Add(b);
            }
            Grid.SetColumn(body, 1); g.Children.Add(body);
            var x = new TextBlock { Text = "✕", FontSize = 11, Foreground = (Brush)FindResource("Faint"), Cursor = Cursors.Hand, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 4, 0, 0) };
            x.MouseLeftButtonUp += (s, e) => Close();
            Grid.SetColumn(x, 2); g.Children.Add(x);

            card = new Border
            {
                Tag = text, CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(1), Padding = new Thickness(12, 10, 12, 10), Margin = new Thickness(0, 8, 0, 0), Child = g,
                Background = new LinearGradientBrush(Color.FromArgb(0xEC, 0x26, 0x26, 0x32), Color.FromArgb(0xE6, 0x16, 0x16, 0x1E), 90),
                BorderBrush = new LinearGradientBrush(Color.FromArgb(0x50, 255, 255, 255), Color.FromArgb(0x14, 255, 255, 255), 90),
                Effect = new DropShadowEffect { Color = Colors.Black, BlurRadius = 24, ShadowDepth = 4, Opacity = 0.5 },
            };
            toastStack.Children.Add(card);

            if (!snapshot && !ReducedMotion)
            {
                var tt = new TranslateTransform(40, 0); card.RenderTransform = tt;
                tt.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(40, 0, TimeSpan.FromMilliseconds(260)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
                card.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(200)));
            }
            var life = TimeSpan.FromMilliseconds(action != null ? 9000 : ok ? 3600 : 7000);
            var timer = new DispatcherTimer { Interval = life };
            timer.Tick += (s, e) => { timer.Stop(); Close(); };
            card.MouseEnter += (s, e) => timer.Stop();             // reading it: it waits
            card.MouseLeave += (s, e) => { timer.Interval = TimeSpan.FromSeconds(2.5); timer.Start(); };
            if (!snapshot) timer.Start();
        }
    }
}
