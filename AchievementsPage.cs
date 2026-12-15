using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using IOPath = System.IO.Path;

namespace Ember
{
    /// The achievements Local Achievements keeps (one progress for every build): names from its built-in lists
    /// (bundled from its source, GPL-3.0-or-later), progress from its file, pictures the player adds.
    public static class AchievementBook
    {
        public sealed class Entry
        {
            public int Id; public string Name, Detail; public int Points; public int? Goal; public bool Secret;
            public int Percent; public DateTime? When;
            public bool Unlocked => Percent >= 100;
        }

        static readonly string[] Langs = { "en", "pl", "de", "fr", "it", "es", "pt", "ru", "ja" };

        /// Pictures the player adds: <number>.png or .jpg in this folder, used in every build.
        public static string ImagesDir => IOPath.Combine(AppContext.BaseDirectory, "achievements", "images");
        static string ProgressFile => IOPath.Combine(Achievements.SharedHome, "local_achievements.txt");

        /// The list in the language the mod shows (its setting; auto and windows: Windows' language), English otherwise.
        static string Lang()
        {
            var set = Achievements.ReadSettings().GetValueOrDefault("language", "auto").ToLowerInvariant();
            var l = set is "auto" or "game" or "windows" or "" ? CultureInfo.CurrentUICulture.TwoLetterISOLanguageName : set;
            return Langs.Contains(l) ? l : "en";
        }

        static string Resource(string name)
        {
            using var s = typeof(AchievementBook).Assembly.GetManifestResourceStream(name);
            if (s == null) return null;
            using var r = new StreamReader(s);
            return r.ReadToEnd();
        }

        /// "<number>=<name> | <description> | <points> | /<goal> | secret", as the mod's lists have them.
        static void ParseNames(string text, Dictionary<int, Entry> into)
        {
            foreach (var line in (text ?? "").TrimStart('﻿').Split('\n'))
            {
                var t = line.Trim();
                if (t.Length == 0 || t[0] is '#' or ';') continue;
                int eq = t.IndexOf('=');
                if (eq <= 0 || !int.TryParse(t.Substring(0, eq).Trim(), out int id)) continue;
                var f = t.Substring(eq + 1).Split('|').Select(x => x.Trim()).ToList();
                var e = new Entry { Id = id, Name = f.ElementAtOrDefault(0) ?? "", Detail = f.ElementAtOrDefault(1) ?? "" };
                foreach (var x in f.Skip(2))
                {
                    if (x.StartsWith("/") && int.TryParse(x.Substring(1), out int g) && g > 0) e.Goal = g;
                    else if (int.TryParse(x, out int p)) e.Points = p;
                    else if (x.ToLowerInvariant() is "secret" or "hidden" or "ukryte" or "ukryty" or "tajne") e.Secret = true;
                }
                if (into.TryGetValue(id, out var had))
                {   // The player's own names replace the built-in ones, keeping what they leave out.
                    if (e.Name.Length > 0) had.Name = e.Name;
                    if (e.Detail.Length > 0) had.Detail = e.Detail;
                    if (e.Points > 0) had.Points = e.Points;
                    if (e.Goal != null) had.Goal = e.Goal;
                }
                else into[id] = e;
            }
        }

        /// The parts of the mod's one file: [[name]] → text.
        static Dictionary<string, string> Parts()
        {
            var parts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                if (!File.Exists(ProgressFile)) return parts;
                string name = null; var sb = new System.Text.StringBuilder();
                foreach (var line in File.ReadAllLines(ProgressFile))
                {
                    var t = line.Trim();
                    if (t.StartsWith("[[") && t.EndsWith("]]")) { if (name != null) parts[name] = sb.ToString(); name = t.Substring(2, t.Length - 4).Trim(); sb.Clear(); continue; }
                    if (name != null) sb.AppendLine(line);
                }
                if (name != null) parts[name] = sb.ToString();
            }
            catch { }
            return parts;
        }

        /// Every achievement with its progress, read fresh (the file is small and the game may be writing it).
        public static List<Entry> Load()
        {
            var all = new Dictionary<int, Entry>();
            var lang = Lang();
            ParseNames(Resource($"achievement-names.7952987A-{lang}.txt") ?? Resource("achievement-names.7952987A-en.txt"), all);
            var parts = Parts();
            if (parts.TryGetValue($"achievements-names-{lang}.txt", out var own) || parts.TryGetValue("achievements-names.txt", out own)) ParseNames(own, all);
            // Progress: "<id> <percent> [<unlocked at, Unix seconds>]".
            if (parts.TryGetValue("achievements.txt", out var progress))
                foreach (var line in progress.Split('\n'))
                {
                    var f = line.Trim().Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
                    if (f.Length < 2 || f[0].StartsWith("#") || !int.TryParse(f[0], out int id) || !int.TryParse(f[1], out int pct)) continue;
                    if (!all.TryGetValue(id, out var e)) all[id] = e = new Entry { Id = id, Name = $"Achievement {id}", Detail = "" };
                    if (pct >= e.Percent)
                    {
                        e.Percent = Math.Min(100, pct);
                        e.When = f.Length > 2 && long.TryParse(f[2], out long s) && s > 0 && e.Percent >= 100 ? DateTimeOffset.FromUnixTimeSeconds(s).LocalDateTime : null;
                    }
                }
            return all.Values.OrderBy(e => e.Id).ToList();
        }

        /// The picture for one: the player's own (<number>.png, .jpg or .webp), else Kindeeer's icon.
        public static string Image(int id)
        {
            foreach (var ext in new[] { ".png", ".jpg", ".jpeg", ".webp" })
            {
                var f = IOPath.Combine(ImagesDir, id + ext);
                if (File.Exists(f)) return f;
            }
            var icon = IOPath.Combine(Achievements.IconsDir, id + ".png");
            return File.Exists(icon) ? icon : null;
        }
    }

    public partial class MainWindow
    {
        string achFilter = "All";
        bool achShowHidden;

        void RenderAchievements()
        {
            PhotosQuestion();
            var list = AchievementBook.Load();
            int got = list.Count(e => e.Unlocked), pts = list.Where(e => e.Unlocked).Sum(e => e.Points), allPts = list.Sum(e => e.Points);
            var accent = (Brush)FindResource("AccentGrad");

            // Summary: one progress for every build.
            var sum = new StackPanel();
            var top = new Grid();
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var big = new TextBlock { FontFamily = (FontFamily)FindResource("TitleFont"), VerticalAlignment = VerticalAlignment.Center };
            big.Inlines.Add(new System.Windows.Documents.Run($"{got}") { FontSize = 52 });
            big.Inlines.Add(new System.Windows.Documents.Run($" / {list.Count}") { FontSize = 26, Foreground = (Brush)FindResource("Muted") });
            top.Children.Add(big);
            var right = new StackPanel { Margin = new Thickness(24, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            right.Children.Add(new TextBlock { Text = $"{(list.Count == 0 ? 0 : got * 100 / list.Count)}% complete  ·  {pts} / {allPts} points" + (got == list.Count && got > 0 ? "  ·  Platinum" : ""), FontSize = 14, FontWeight = FontWeights.SemiBold });
            var (bar, _) = Bar(list.Count == 0 ? 0 : got / (double)list.Count, accent, 8);
            bar.Margin = new Thickness(0, 10, 0, 6);
            right.Children.Add(bar);
            var last = list.Where(e => e.When != null).OrderByDescending(e => e.When).FirstOrDefault();
            right.Children.Add(new TextBlock { Text = last != null ? $"Last unlocked: {last.Name}, {last.When:MMM d, HH:mm}" : got > 0 ? "Unlocked before dates were kept" : "Nothing unlocked yet: play a build on larp's engine with achievements on.", FontSize = 12, Foreground = (Brush)FindResource("Muted") });
            Grid.SetColumn(right, 1); top.Children.Add(right);
            sum.Children.Add(top);

            string note = !config.AchievementsOn ? "Achievements are off (Settings > Achievements): this is the progress kept from before."
                : !Achievements.Supports(cur) ? "This build isn't on larp's engine, so achievements don't run in it. Your progress from the other builds is here all the same."
                : "One progress for every build and version: what you unlock in any of them shows here.";
            sum.Children.Add(new TextBlock { Text = note, FontSize = 12, Foreground = (Brush)FindResource("Faint"), Margin = new Thickness(0, 12, 0, 0), TextWrapping = TextWrapping.Wrap });
            var acts = new StackPanel { Orientation = Orientation.Horizontal };
            acts.Children.Add(Btn("Achievement images", () =>
            {
                Directory.CreateDirectory(AchievementBook.ImagesDir);
                var readme = IOPath.Combine(AchievementBook.ImagesDir, "README.txt");
                if (!File.Exists(readme))
                    File.WriteAllText(readme, "Pictures for Ember's Achievements tab, used in every build.\r\n\r\nName each after the achievement's number: 1.png, 2.jpg, ... (png, jpg or webp; square works best).\r\nThe numbers are on the tab (#1, #2, ...). Without a picture, Ember shows a placeholder.\r\n");
                OpenFolder(AchievementBook.ImagesDir);
            }, margin: new Thickness(0)));
            acts.Children.Add(Btn("Settings", () => Settings_Click(null, null)));
            Page.Children.Add(Card("Achievements", "Local Achievements by Kindeeer, built in. Kept on this PC only.", sum, acts));

            // Filters.
            var bar2 = new WrapPanel { Margin = new Thickness(0, 0, 0, 12) };
            foreach (var f in new[] { "All", "Unlocked", "In progress", "Locked" })
            {
                int n = f switch { "Unlocked" => got, "In progress" => list.Count(e => !e.Unlocked && e.Percent > 0), "Locked" => list.Count(e => !e.Unlocked), _ => list.Count };
                var name = f;
                bar2.Children.Add(Btn($"{f}  {n}", () => { achFilter = name; RenderPage(); }, accent: achFilter == f, margin: new Thickness(0, 0, 6, 6)));
            }
            int hiddenLocked = list.Count(e => e.Secret && !e.Unlocked);
            if (hiddenLocked > 0)
                bar2.Children.Add(Btn(achShowHidden ? "Hide spoilers" : $"Show hidden ({hiddenLocked})", () => { achShowHidden = !achShowHidden; RenderPage(); }, margin: new Thickness(12, 0, 6, 6)));
            Page.Children.Add(bar2);

            var shown = (achFilter switch
            {
                "Unlocked" => list.Where(e => e.Unlocked),
                "In progress" => list.Where(e => !e.Unlocked && e.Percent > 0),
                "Locked" => list.Where(e => !e.Unlocked),
                _ => list,
            }).OrderByDescending(e => e.Unlocked).ThenByDescending(e => e.When ?? DateTime.MinValue).ThenByDescending(e => e.Percent).ThenBy(e => e.Id).ToList();
            if (shown.Count == 0) { Page.Children.Add(EmptyArt(achFilter == "Unlocked" ? "None unlocked yet" : "Nothing here", "Play a build on larp's engine with achievements on: unlocks show here, in every build.")); return; }

            var grid = new UniformGrid { Columns = 2 };
            foreach (var e in shown) grid.Children.Add(AchievementTile(e));
            Page.Children.Add(grid);
        }

        FrameworkElement AchievementTile(AchievementBook.Entry e)
        {
            bool spoil = e.Secret && !e.Unlocked && !achShowHidden;
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            // The picture: the player's own, else a placeholder badge.
            FrameworkElement pic;
            var file = spoil ? null : AchievementBook.Image(e.Id);
            if (file != null)
            {
                BitmapImage bmp = null;
                try { bmp = new BitmapImage(); bmp.BeginInit(); bmp.UriSource = new Uri(file); bmp.DecodePixelWidth = 128; bmp.CacheOption = BitmapCacheOption.OnLoad; bmp.CreateOptions = BitmapCreateOptions.IgnoreImageCache; bmp.EndInit(); bmp.Freeze(); }
                catch { bmp = null; }
                pic = bmp == null ? Placeholder(e) : new Border { Width = 64, Height = 64, CornerRadius = new CornerRadius(12), Background = new ImageBrush(bmp) { Stretch = Stretch.UniformToFill }, Opacity = e.Unlocked ? 1 : 0.35 };
            }
            else pic = Placeholder(e);
            g.Children.Add(pic);

            var t = new StackPanel { Margin = new Thickness(14, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            var name = new TextBlock { FontSize = 14, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
            name.Inlines.Add(new System.Windows.Documents.Run(spoil ? "Hidden achievement" : e.Name));
            name.Inlines.Add(new System.Windows.Documents.Run($"   #{e.Id}") { FontSize = 11, FontWeight = FontWeights.Normal, Foreground = (Brush)FindResource("Faint") });
            t.Children.Add(name);
            t.Children.Add(new TextBlock { Text = spoil ? "Keep playing to find out." : e.Detail, FontSize = 12, Foreground = (Brush)FindResource("Muted"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0), MaxHeight = 34 });
            var info = new TextBlock { FontSize = 11.5, Margin = new Thickness(0, 5, 0, 0), Foreground = (Brush)FindResource(e.Unlocked ? "Text" : "Faint") };
            info.Text = (e.Points > 0 ? $"{e.Points} pts" : "") + (e.Unlocked ? (e.When != null ? $"  ·  Unlocked {e.When:MMM d, yyyy}" : "  ·  Unlocked") : e.Percent > 0 ? $"  ·  {(e.Goal is int goal ? $"{(e.Percent * goal + 50) / 100}/{goal}" : $"{e.Percent}%")}" : "  ·  Locked");
            t.Children.Add(info);
            if (!e.Unlocked && e.Percent > 0) { var (b, _) = Bar(e.Percent / 100.0, (Brush)FindResource("AccentGrad"), 4); b.Margin = new Thickness(0, 5, 0, 0); t.Children.Add(b); }
            Grid.SetColumn(t, 1); g.Children.Add(t);

            return new Border
            {
                Child = g, CornerRadius = new CornerRadius(14), Padding = new Thickness(14), Margin = new Thickness(0, 0, 10, 10), BorderThickness = new Thickness(1),
                Background = new SolidColorBrush(e.Unlocked ? Color.FromArgb(0x2A, 0xFF, 0x8A, 0x2B) : Color.FromArgb(0x16, 0xFF, 0xFF, 0xFF)),
                BorderBrush = new SolidColorBrush(e.Unlocked ? Color.FromArgb(0x70, 0xFF, 0x8A, 0x2B) : Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF)),
            };
        }

        /// A badge for an achievement without a picture: a trophy, lit when unlocked.
        FrameworkElement Placeholder(AchievementBook.Entry e)
        {
            var b = new Border
            {
                Width = 64, Height = 64, CornerRadius = new CornerRadius(12),
                Background = e.Unlocked ? (Brush)FindResource("AccentGrad") : new SolidColorBrush(Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF)),
                Child = new TextBlock { Text = e.Secret && !e.Unlocked && !achShowHidden ? "?" : "🏆", FontSize = 28, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Opacity = e.Unlocked ? 1 : 0.4,
                    FontFamily = new FontFamily("Segoe UI Emoji") },
            };
            return b;
        }
    }
}
