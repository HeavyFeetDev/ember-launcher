using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Ember
{
    /// Xbox (XInput) controller support. D-pad or left stick moves the focus (a glowing ring shows where), A presses,
    /// B goes back, LB/RB switch tabs, LT/RT switch builds, Start plays or stops, Y opens the palette, View opens
    /// Discover. Light: nothing runs unless Ember is the focused window; an unplugged controller is looked for every
    /// 2 s, a connected one read 60 times a second.
    public partial class MainWindow
    {
        [StructLayout(LayoutKind.Sequential)] struct XGamepad { public ushort Buttons; public byte LT, RT; public short LX, LY, RX, RY; }
        [StructLayout(LayoutKind.Sequential)] struct XState { public uint Packet; public XGamepad Pad; }
        [StructLayout(LayoutKind.Sequential)] struct XVibration { public ushort Left, Right; }
        [DllImport("xinput1_4.dll")] static extern int XInputGetState(int user, out XState state);
        [DllImport("xinput1_4.dll")] static extern int XInputSetState(int user, ref XVibration vib);

        const ushort DUp = 0x1, DDown = 0x2, DLeft = 0x4, DRight = 0x8, BStart = 0x10, BView = 0x20, LB = 0x100, RB = 0x200, BA = 0x1000, BB = 0x2000, BX = 0x4000, BY = 0x8000;

        readonly DispatcherTimer padTimer = new DispatcherTimer();
        int padSlot = -1;
        ushort padPrev;
        bool ltPrev, rtPrev;
        string heldDir;
        DateTime nextRepeat;
        DateTime lastSearch = DateTime.MinValue;
        FocusRing ring;

        void InitGamepad()
        {
            if (snapshot) return;
            padTimer.Tick += (s, e) => PadTick();
            Activated += (s, e) => UpdatePadTimer();
            Deactivated += (s, e) => UpdatePadTimer();
            PreviewMouseMove += (s, e) => HideRing();
            UpdatePadTimer();
        }

        void UpdatePadTimer()
        {
            bool on = config.Gamepad && IsActive && !snapshot;
            if (!on) { padTimer.Stop(); return; }
            padTimer.Interval = padSlot >= 0 ? TimeSpan.FromMilliseconds(16) : TimeSpan.FromSeconds(2);
            padTimer.Start();
        }

        void PadTick()
        {
            try
            {
                if (padSlot < 0)
                {
                    if (DateTime.Now - lastSearch < TimeSpan.FromSeconds(1.5)) return;
                    lastSearch = DateTime.Now;
                    for (int i = 0; i < 4; i++)
                        if (XInputGetState(i, out _) == 0) { padSlot = i; padPrev = 0xFFFF; ToastMsg("Controller connected: LB/RB tabs, LT/RT builds, Start plays, Y searches"); UpdatePadTimer(); return; }
                    return;
                }
                if (XInputGetState(padSlot, out var st) != 0) { padSlot = -1; HideRing(); ToastMsg("Controller disconnected", false); UpdatePadTimer(); return; }
                var b = st.Pad.Buttons;
                if (padPrev == 0xFFFF) { padPrev = b; return; }      // ignore whatever was held when it connected
                ushort pressed = (ushort)(b & ~padPrev);
                padPrev = b;
                bool lt = st.Pad.LT > 120, rt = st.Pad.RT > 120;
                bool ltDown = lt && !ltPrev, rtDown = rt && !rtPrev;
                ltPrev = lt; rtPrev = rt;

                // Direction: D-pad or left stick, repeating while held.
                string dir = (b & DUp) != 0 || st.Pad.LY > 16000 ? "up" : (b & DDown) != 0 || st.Pad.LY < -16000 ? "down"
                           : (b & DLeft) != 0 || st.Pad.LX < -16000 ? "left" : (b & DRight) != 0 || st.Pad.LX > 16000 ? "right" : null;
                if (dir == null) heldDir = null;
                else if (dir != heldDir) { heldDir = dir; nextRepeat = DateTime.Now.AddMilliseconds(380); PadMove(dir); }
                else if (DateTime.Now >= nextRepeat) { nextRepeat = DateTime.Now.AddMilliseconds(110); PadMove(dir); }

                // Right stick scrolls the page.
                if (Math.Abs((int)st.Pad.RY) > 9000 && PageScroll.Visibility == Visibility.Visible)
                    PageScroll.ScrollToVerticalOffset(PageScroll.VerticalOffset - st.Pad.RY / 32768.0 * 22);

                if ((pressed & BA) != 0) PadPress();
                if ((pressed & BB) != 0) PadBack();
                if ((pressed & BStart) != 0) { Rumble(0.35, 140); Play_Click(null, null); }
                if ((pressed & BY) != 0) { if (paletteLayer?.Visibility == Visibility.Visible) ClosePalette(); else OpenPalette(); }
                if ((pressed & BView) != 0) ShowDiscover();
                if ((pressed & LB) != 0) StepTab(-1);
                if ((pressed & RB) != 0) StepTab(1);
                if (ltDown) StepBuild(-1);
                if (rtDown) StepBuild(1);
            }
            catch (DllNotFoundException) { padTimer.Stop(); }
            catch { }
        }

        void PadMove(string dir)
        {
            if (paletteLayer?.Visibility == Visibility.Visible)
            {
                if (dir == "up") { paletteSel = Math.Max(paletteSel - 1, 0); DrawPaletteList(); }
                if (dir == "down") { paletteSel = Math.Min(paletteSel + 1, paletteShown.Count - 1); DrawPaletteList(); }
                return;
            }
            if (viewer?.Visibility == Visibility.Visible) { if (dir == "left") viewerStep?.Invoke(-1); if (dir == "right") viewerStep?.Invoke(1); return; }
            // The controls the controller moves between: the Play button and everything on the page, by screen position.
            var items = new System.Collections.Generic.List<(Control c, Rect r)>();
            void Collect(DependencyObject root)
            {
                for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
                {
                    var ch = VisualTreeHelper.GetChild(root, i);
                    if (ch is Control ctl && ctl.Focusable && ctl.IsVisible && ctl.IsEnabled && ctl is not ScrollViewer && ctl is not ComboBoxItem && ctl.ActualWidth > 0)
                    {
                        try { var pt = ctl.TranslatePoint(new Point(0, 0), this); items.Add((ctl, new Rect(pt, ctl.RenderSize))); } catch { }
                        if (ctl is ComboBox || ctl is TextBox || ctl is ButtonBase) continue;   // their insides aren't stops
                    }
                    Collect(ch);
                }
            }
            if (PlayArea.Visibility == Visibility.Visible) Collect(PlayArea);
            Collect(Page);
            if (items.Count == 0) return;
            // The focus may sit inside a stop (an editable dropdown's text box): use the stop that holds it.
            var cur0 = (Keyboard.FocusedElement ?? FocusManager.GetFocusedElement(this)) as Control;
            for (DependencyObject d = cur0; d != null && !items.Any(x => x.c == d); d = VisualTreeHelper.GetParent(d) ?? LogicalTreeHelper.GetParent(d))
                if (VisualTreeHelper.GetParent(d) == null && LogicalTreeHelper.GetParent(d) == null) { d = null; break; }
                else if (items.Any(x => x.c == (VisualTreeHelper.GetParent(d) ?? LogicalTreeHelper.GetParent(d)))) { cur0 = (Control)(VisualTreeHelper.GetParent(d) ?? LogicalTreeHelper.GetParent(d)); break; }
            int at = items.FindIndex(x => x.c == cur0);
            Control target;
            if (at < 0) target = items.OrderBy(x => x.r.Top).ThenBy(x => x.r.Left).First().c;
            else
            {
                var here = items[at].r;
                double cy = here.Top + here.Height / 2, cx = here.Left + here.Width / 2;
                bool SameRow((Control c, Rect r) x) => Math.Abs((x.r.Top + x.r.Height / 2) - cy) < Math.Max(14, here.Height / 2);
                var pool = dir switch
                {
                    "down" => items.Where(x => x.r.Top + x.r.Height / 2 > cy + 6 && !SameRow(x)),
                    "up" => items.Where(x => x.r.Top + x.r.Height / 2 < cy - 6 && !SameRow(x)),
                    "right" => items.Where(x => x.c != cur0 && SameRow(x) && x.r.Left > here.Left),
                    _ => items.Where(x => x.c != cur0 && SameRow(x) && x.r.Left < here.Left),
                };
                // Nearest row first, then nearest across.
                target = pool.OrderBy(x => dir == "up" || dir == "down" ? Math.Abs((x.r.Top + x.r.Height / 2) - cy) : Math.Abs((x.r.Left + x.r.Width / 2) - cx))
                             .ThenBy(x => Math.Abs((x.r.Left + x.r.Width / 2) - cx))
                             .Select(x => x.c).FirstOrDefault() ?? cur0;
            }
            if (target == null) return;
            target.Focus();
            target.BringIntoView();
            ShowRing(target);
        }

        bool IsDescendantOf(UIElement e) { try { return e is DependencyObject d && (d == this || IsAncestorOf(d)); } catch { return false; } }

        static UIElement FirstFocusable(DependencyObject root)
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            {
                var c = VisualTreeHelper.GetChild(root, i);
                if (c is Control ctl && ctl.Focusable && ctl.IsVisible && ctl.IsEnabled && ctl is not ScrollViewer) return ctl;
                var deep = FirstFocusable(c);
                if (deep != null) return deep;
            }
            return null;
        }

        /// A: press what has the focus (button, switch, dropdown, dropdown choice), or Enter in the palette.
        void PadPress()
        {
            if (paletteLayer?.Visibility == Visibility.Visible) { RunPalette(paletteSel); return; }
            var f = Keyboard.FocusedElement ?? FocusManager.GetFocusedElement(this);
            switch (f)
            {
                case ComboBoxItem item:
                    item.IsSelected = true;
                    if (ItemsControl.ItemsControlFromItemContainer(item) is ComboBox owner) { owner.IsDropDownOpen = false; owner.Focus(); }
                    break;
                case ComboBox box: box.IsDropDownOpen = !box.IsDropDownOpen; break;
                case ToggleButton tog when tog is CheckBox || tog is RadioButton:
                    if (new ToggleButtonAutomationPeer(tog).GetPattern(PatternInterface.Toggle) is IToggleProvider tp) tp.Toggle();
                    else tog.IsChecked = !(tog.IsChecked == true);
                    break;
                case Button btn:
                    if (new ButtonAutomationPeer(btn).GetPattern(PatternInterface.Invoke) is IInvokeProvider ip) ip.Invoke();
                    break;
                case ButtonBase other:
                    other.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    break;
                default:
                    PadMove("down");
                    break;
            }
        }

        /// B: close what is open (viewer, palette, dropdown, dialog), else leave Discover/Settings for the library.
        void PadBack()
        {
            if (viewer?.Visibility == Visibility.Visible) { CloseViewer(); return; }
            if (paletteLayer?.Visibility == Visibility.Visible) { ClosePalette(); return; }
            if (downloadsLayer?.Visibility == Visibility.Visible) { downloadsLayer.Visibility = Visibility.Collapsed; return; }
            if (Keyboard.FocusedElement is ComboBoxItem item && ItemsControl.ItemsControlFromItemContainer(item) is ComboBox owner) { owner.IsDropDownOpen = false; owner.Focus(); return; }
            if (Modal.Visibility == Visibility.Visible) { Modal.Visibility = Visibility.Collapsed; return; }
            if (page == "Discover" || page == "Settings") { LeaveDiscover(); return; }
            HideRing();
            PlayBtn.Focus();
        }

        void StepTab(int d)
        {
            var tabs = NavPills.Children.OfType<RadioButton>().Where(r => r.IsVisible).ToList();
            if (tabs.Count == 0 || NavPills.Visibility != Visibility.Visible) { LeaveDiscover(); return; }
            int i = tabs.FindIndex(r => r.IsChecked == true);
            var next = tabs[((i < 0 ? 0 : i) + d + tabs.Count) % tabs.Count];
            next.IsChecked = true;
            HideRing();
        }

        void StepBuild(int d)
        {
            var list = config.Profiles;
            if (list.Count == 0) return;
            int i = Math.Max(0, list.IndexOf(cur));
            LeaveDiscover();
            Select(list[(i + d + list.Count) % list.Count]);
            HideRing();
        }

        void Rumble(double strength, int ms)
        {
            if (padSlot < 0) return;
            try
            {
                var v = new XVibration { Left = (ushort)(65535 * strength), Right = (ushort)(65535 * strength * 0.6) };
                XInputSetState(padSlot, ref v);
                var stop = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) };
                stop.Tick += (s, e) => { stop.Stop(); var z = new XVibration(); try { XInputSetState(padSlot < 0 ? 0 : padSlot, ref z); } catch { } };
                stop.Start();
            }
            catch { }
        }

        void ShowRing(UIElement target)
        {
            HideRing();
            var layer = AdornerLayer.GetAdornerLayer(target);
            if (layer == null) return;
            ring = new FocusRing(target);
            layer.Add(ring);
        }

        void HideRing()
        {
            if (ring == null) return;
            try { AdornerLayer.GetAdornerLayer(ring.AdornedElement)?.Remove(ring); } catch { }
            ring = null;
        }

        /// The glowing outline around what the controller has focused.
        sealed class FocusRing : Adorner
        {
            static readonly Pen Outer = MakePen(Color.FromArgb(0x60, 0xFF, 0x2E, 0x88), 6);
            static readonly Pen Inner = MakePen(Color.FromArgb(0xF0, 0xFF, 0xB0, 0x8A), 2);
            public FocusRing(UIElement e) : base(e) { IsHitTestVisible = false; }
            static Pen MakePen(Color c, double w) { var p = new Pen(new SolidColorBrush(c), w); p.Freeze(); return p; }
            protected override void OnRender(DrawingContext dc)
            {
                var r = new Rect(AdornedElement.RenderSize);
                r.Inflate(4, 4);
                dc.DrawRoundedRectangle(null, Outer, r, 12, 12);
                dc.DrawRoundedRectangle(null, Inner, r, 12, 12);
            }
        }
    }
}
