using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace Ember
{
    /// Which graphics vendor's builds Ember shows and installs (Settings > Graphics card): "auto" follows the
    /// card in the PC at every start, "amd" or "nvidia" is the user's own choice. Everything that once assumed
    /// AMD asks here: PortWatch's list, the download picked from a release, the wording, and the options only
    /// one vendor's cards have.
    public static class Gpu
    {
        /// What the user chose: auto | amd | nvidia.
        public static string Choice { get; private set; } = "auto";
        /// What is in effect: amd | nvidia (auto resolved).
        public static string Mode { get; private set; } = "amd";
        public static bool Nvidia => Mode == "nvidia";
        public static bool Amd => !Nvidia;
        /// "AMD" or "NVIDIA", for text.
        public static string Label => Nvidia ? "NVIDIA" : "AMD";
        /// PortWatch's byVendor key for the mode.
        public static string PwKey => Nvidia ? "NVIDIA" : "AMD";

        /// Applies a choice: auto | amd | nvidia (anything else is auto). Auto takes the detected vendor, AMD when
        /// none is found (both cards, or neither).
        public static void Set(string choice)
        {
            var c = (choice ?? "").Trim().ToLowerInvariant();
            Choice = c == "amd" || c == "nvidia" ? c : "auto";
            Mode = Choice == "auto" ? Detect() ?? "amd" : Choice;
        }

        /// The card Auto goes by, for Settings: its name, or null.
        public static string DetectedCard()
        {
            var cards = Cards();
            var v = Detect();
            return v == "nvidia" ? cards.FirstOrDefault(IsNvidiaName)
                 : v == "amd" ? cards.Where(IsAmdName).OrderBy(c => Regex.IsMatch(c, @"\bgraphics\b$", RegexOptions.IgnoreCase)).FirstOrDefault()
                 : cards.FirstOrDefault();
        }

        // ---------------- accent colours ----------------

        /// The accent pair of the mode: Ember's pink to orange on AMD, NVIDIA's green to teal on NVIDIA.
        public static (Color a, Color b) Accents => Nvidia ? (C("#76B900"), C("#1FC9A8")) : (C("#FF2E63"), C("#FF8A2B"));
        static (Color a, Color b) TextAccents => Nvidia ? (C("#8FD12A"), C("#45D9B8")) : (C("#FF4D7A"), C("#FFA24D"));
        /// A soft tint of the accent, for small text on dark ground.
        public static Color Soft => Nvidia ? C("#A6E05A") : C("#FF6FA8");
        public static Color C(string hex) => (Color)ColorConverter.ConvertFromString(hex);

        /// Recolours the app's accent resources (Accent, AccentGrad, AccentGradText, AccentA/B) for the mode. The
        /// brushes are changed in place where they can be, so what already shows them changes with them.
        public static void ApplyTheme()
        {
            var r = Application.Current?.Resources;
            if (r == null) return;
            var (a, b) = Accents;
            var (ta, tb) = TextAccents;
            r["AccentA"] = a; r["AccentB"] = b;
            if (r["Accent"] is SolidColorBrush s && !s.IsFrozen) s.Color = a; else r["Accent"] = new SolidColorBrush(a);
            Grad(r, "AccentGrad", a, b);
            Grad(r, "AccentGradText", ta, tb);
        }

        static void Grad(ResourceDictionary r, string key, Color a, Color b)
        {
            if (r[key] is LinearGradientBrush g && !g.IsFrozen && g.GradientStops.Count >= 2 && !g.GradientStops.IsFrozen)
            {
                g.GradientStops[0].Color = a;
                g.GradientStops[g.GradientStops.Count - 1].Color = b;
                return;
            }
            var old = r[key] as LinearGradientBrush;
            var n = new LinearGradientBrush(a, b, 0) { StartPoint = old?.StartPoint ?? new Point(0, 0), EndPoint = old?.EndPoint ?? new Point(1, 1) };
            r[key] = n;
        }

        /// Builds made for NVIDIA cards only (crash-rules.json's nvidiaOnly, which updates from GitHub), with the fork
        /// made for AMD cards. On AMD they lose the graphics card (device removed, 0x887A0005) once the world draws.
        public static bool NvidiaOnly(string repo) => repo != null && (CrashRules.NvidiaOnly(repo) || IsNvidiaName(repo) && !IsAmdName(repo));
        public static string AmdForkOf(string repo) => CrashRules.AmdForkOf(repo);

        public static bool IsAmdName(string n) => Regex.IsMatch(n ?? "", @"amd|rdna|radeon", RegexOptions.IgnoreCase);
        public static bool IsNvidiaName(string n) => Regex.IsMatch(n ?? "", @"nvidia|geforce|\brtx\b|cuda|\bnv(?=[-_ ]|ictory)", RegexOptions.IgnoreCase);
        public static bool IsIntelName(string n) => Regex.IsMatch(n ?? "", @"intel|-arc\b|_arc\b", RegexOptions.IgnoreCase);
        /// Named for this mode's vendor.
        public static bool IsMine(string n) => Nvidia ? IsNvidiaName(n) : IsAmdName(n);
        /// Named for another vendor than this mode's.
        public static bool IsOther(string n) => IsIntelName(n) || (Nvidia ? IsAmdName(n) : IsNvidiaName(n));

        /// The installed graphics cards' names, from the display adapters' driver entries (no WMI needed).
        public static List<string> Cards()
        {
            var names = new List<string>();
            try
            {
                using var cls = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}");
                if (cls == null) return names;
                foreach (var sub in cls.GetSubKeyNames().Where(s => Regex.IsMatch(s, @"^\d{4}$")))
                {
                    using var k = cls.OpenSubKey(sub);
                    if (k?.GetValue("DriverDesc") is string d && !string.IsNullOrWhiteSpace(d) && !names.Contains(d)) names.Add(d);
                }
            }
            catch { }
            return names;
        }

        /// "nvidia" or "amd" by the cards in the PC (a discrete NVIDIA or Radeon card wins over integrated
        /// graphics), or null when neither is found.
        public static string Detect()
        {
            var cards = Cards();
            if (cards.Any(IsNvidiaName)) return cards.Any(c => IsAmdName(c) && !Regex.IsMatch(c, @"\bgraphics\b$", RegexOptions.IgnoreCase)) ? null : "nvidia";
            if (cards.Any(IsAmdName)) return "amd";
            return null;
        }
    }
}
