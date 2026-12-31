using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Ember
{
    /// A public multiplayer server. All but the id is written by whoever runs it and is only ever shown as text.
    public class MpServer
    {
        public string Id, Name, Desc;
        public List<string> Tags = new List<string>();
        public int Players, Max;
        public bool Whitelist;
        public bool Full => Max > 0 && Players >= Max;
    }

    /// AmericasM (https://americasm.tech), a multiplayer with a program of its own. Ember contains and downloads nothing
    /// of it: it reads the public server list, and hands the server picked to the program AmericasM's installer
    /// registered for americasm:// links. That program starts the game with its own settings.
    public static class AmericasM
    {
        public const string Site = "https://americasm.tech/", DownloadPage = "https://americasm.tech/download";
        const string ListUrl = "https://americasm.tech/v1/directory";
        const int MaxList = 4 * 1024 * 1024;   // the list is well under 100 KB

        public static async Task<List<MpServer>> Fetch()
        {
            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            using var resp = await Net.Http.GetAsync(ListUrl, System.Net.Http.HttpCompletionOption.ResponseHeadersRead, stop.Token);
            resp.EnsureSuccessStatusCode();
            using var s = await resp.Content.ReadAsStreamAsync(stop.Token);
            using var m = new MemoryStream();
            var buf = new byte[16384];
            int n;
            while ((n = await s.ReadAsync(buf, stop.Token)) > 0)
            {
                m.Write(buf, 0, n);
                if (m.Length > MaxList) throw new InvalidDataException("the server list is too large");
            }
            return Parse(Encoding.UTF8.GetString(m.ToArray()));
        }

        /// Most players first. A server without a name or a proper id cannot be joined and is left out.
        public static List<MpServer> Parse(string json)
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) throw new InvalidDataException("not a server list");
            var list = new List<MpServer>();
            foreach (var e in doc.RootElement.EnumerateArray())
            {
                if (e.ValueKind != JsonValueKind.Object) continue;
                string S(string k) => e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
                int I(string k) => e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i) ? Math.Max(0, i) : 0;
                var s = new MpServer { Id = S("server_id"), Name = Clean(S("name"), 80), Desc = Clean(S("description"), 220), Players = I("players"), Max = I("max_players"), Whitelist = e.TryGetProperty("whitelisted", out var w) && w.ValueKind == JsonValueKind.True };
                if (e.TryGetProperty("tags", out var tags) && tags.ValueKind == JsonValueKind.Array)
                    s.Tags = tags.EnumerateArray().Where(t => t.ValueKind == JsonValueKind.String).Select(t => Clean(t.GetString(), 24)).Where(t => t.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).Take(5).ToList();
                if (ValidId(s.Id) && s.Name.Length > 0) list.Add(s);
            }
            return list.OrderByDescending(s => s.Players).ThenBy(s => s.Name, StringComparer.OrdinalIgnoreCase).ToList();
        }

        /// One line, cut to length, without control characters or ones that change the writing direction.
        static string Clean(string s, int max)
        {
            var sb = new StringBuilder();
            foreach (var c in s ?? "")
                if (char.IsControl(c) || char.IsWhiteSpace(c)) sb.Append(' ');
                else if (char.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.Format || c == '\u200D') sb.Append(c);
            s = Regex.Replace(sb.ToString(), " +", " ").Trim();
            return s.Length <= max ? s : s.Substring(0, char.IsHighSurrogate(s[max - 1]) ? max - 1 : max).TrimEnd() + "…";
        }

        static bool ValidId(string id) => id != null && Regex.IsMatch(id, @"\Acta:[0-9a-f]{32}\z");

        public static string JoinLink(string id) => ValidId(id) ? "americasm://connect/" + id : throw new ArgumentException("not a server id");

        /// The program registered for americasm:// links ("C:\...\AmericasM.exe" --connect-uri "%1") is on this PC.
        public static bool Installed()
        {
            try
            {
                using var k = Microsoft.Win32.Registry.ClassesRoot.OpenSubKey(@"americasm\shell\open\command");
                var m = Regex.Match(k?.GetValue(null) as string ?? "", "^\"([^\"]+)\"");
                return m.Success && File.Exists(m.Groups[1].Value);
            }
            catch { return false; }
        }
    }

    public partial class MainWindow
    {
        // ================= Servers: multiplayer through AmericasM =================

        List<MpServer> servers;
        string serversError;
        bool serversLoading, americasm;
        DateTime serversAt = DateTime.MinValue;

        void Servers_Click(object s, System.Windows.Input.MouseButtonEventArgs e) => ShowServers();

        void ShowServers()
        {
            page = "Servers";
            SearchBox.Text = "";
            // Read when the page opens, at most once a minute; Refresh reads it again.
            if (DateTime.Now - serversAt > TimeSpan.FromMinutes(1)) _ = LoadServers();
            RenderSide();
            Render();
            PageScroll.ScrollToTop();
        }

        async Task LoadServers()
        {
            if (serversLoading) return;
            serversLoading = true;
            if (page == "Servers") RenderPage();
            // Test switches: --servers-file <json> shows that list, --servers-missing plays a PC without AmericasM.
            var a = Environment.GetCommandLineArgs();
            var f = Array.IndexOf(a, "--servers-file");
            americasm = !a.Contains("--servers-missing") && AmericasM.Installed();
            try { servers = f > 0 && f + 1 < a.Length ? AmericasM.Parse(File.ReadAllText(a[f + 1])) : await AmericasM.Fetch(); serversError = null; serversAt = DateTime.Now; }
            catch (OperationCanceledException) { serversError = "no answer in time"; }
            catch (JsonException) { serversError = "the answer was not a server list"; }
            catch (Exception ex) { serversError = ex.Message; }
            serversLoading = false;
            RenderSide();
            if (page != "Servers") return;
            RenderHero();
            var off = PageScroll.VerticalOffset;
            RenderPage();
            PageScroll.UpdateLayout();
            PageScroll.ScrollToVerticalOffset(off);
        }

        static string Count(int n, string what) => $"{n:N0} {what}{(n == 1 ? "" : "s")}";

        void RenderServersHero()
        {
            HeroTitle.Text = "Servers";
            HeroSub.Text = "Play together: the public servers of AmericasM, a multiplayer with its own program.";
            StatusText.Text = "MULTIPLAYER";
            StatusDot.Fill = (Brush)FindResource("Accent");
            if (servers == null) return;
            AddChip("Servers", servers.Count.ToString("N0"));
            AddChip("Players", servers.Sum(s => s.Players).ToString("N0"));
            AddChip("AmericasM", americasm ? "installed" : "not installed", americasm);
        }

        void RenderServers()
        {
            var actions = new StackPanel { Orientation = Orientation.Horizontal };
            var refresh = Btn(serversLoading ? "Loading…" : "Refresh", () => _ = LoadServers());
            refresh.IsEnabled = !serversLoading;
            actions.Children.Add(refresh);
            actions.Children.Add(Btn("Open AmericasM's site", () => OpenUrl(AmericasM.Site)));
            var sub = "Join opens AmericasM on that server. It starts the game with its own build and settings, so the ones chosen in Ember don't apply there."
                + (servers == null ? serversError == null ? "\nLoading the list…" : "" : $"\n{Count(servers.Count, "server")}  ·  {Count(servers.Sum(s => s.Players), "player")} online  ·  read {Ago(serversAt)}");
            Page.Children.Add(Card("Public servers", sub, null, actions));
            if (serversError != null)
                Page.Children.Add(Banner($"Could not read the list from americasm.tech: {serversError}" + (servers != null ? "\nThis is the last one read." : "")));
            if ((servers != null || serversError != null) && !americasm)
                Page.Children.Add(Card("AmericasM is not installed", "It's a separate program that Ember doesn't include or download: the button opens its page in your browser. Press Refresh once it's installed.", null, Btn("Get AmericasM", () => OpenUrl(AmericasM.DownloadPage), accent: true)));
            if (servers == null)
            {
                if (serversError == null) for (int k = 0; k < 4; k++) Page.Children.Add(ShimmerCard());
                return;
            }
            var words = SearchBox.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var shown = servers.Where(s => { var t = s.Name + " " + string.Join(" ", s.Tags) + " " + s.Desc; return words.All(w => t.Contains(w, StringComparison.OrdinalIgnoreCase)); }).ToList();
            foreach (var s in shown) Page.Children.Add(ServerCard(s));
            if (shown.Count == 0) Page.Children.Add(words.Length > 0 ? EmptyArt("No match", "No server fits this search. Try a language or a tag, like rp or freeroam.") : EmptyArt("Nobody home", "No public server is open right now."));
        }

        Border ServerCard(MpServer s)
        {
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(74) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var count = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            count.Children.Add(new TextBlock { Text = s.Players.ToString("N0"), FontSize = 34, FontFamily = (FontFamily)FindResource("TitleFont"), Foreground = s.Players > 0 ? (Brush)FindResource("AccentGradText") : (Brush)FindResource("Faint") });
            if (s.Max > 0) count.Children.Add(new TextBlock { Text = $"of {s.Max:N0}", FontSize = 11, Foreground = (Brush)FindResource("Faint"), Margin = new Thickness(0, -4, 0, 0) });
            g.Children.Add(count);

            var mid = new StackPanel { Margin = new Thickness(0, 0, 20, 0), VerticalAlignment = VerticalAlignment.Center };
            mid.Children.Add(new TextBlock { Text = s.Name, FontSize = 15, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
            var chips = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
            if (s.Full) chips.Children.Add(ServerPill("FULL", "#FF8A2B"));
            if (s.Whitelist) chips.Children.Add(ServerPill("WHITELIST", "#FFC15C", "This server picks its players: you need to be accepted first"));
            foreach (var t in s.Tags.Where(t => !s.Whitelist || !t.StartsWith("whitelist", StringComparison.OrdinalIgnoreCase))) chips.Children.Add(ServerPill(t.ToUpperInvariant(), "#C9C9D6"));
            if (chips.Children.Count > 0) mid.Children.Add(chips);
            if (s.Desc.Length > 0) mid.Children.Add(new TextBlock { Text = s.Desc, FontSize = 12, Foreground = (Brush)FindResource("Muted"), Margin = new Thickness(0, 5, 0, 0), TextWrapping = TextWrapping.Wrap });
            Grid.SetColumn(mid, 1);
            g.Children.Add(mid);

            var join = Btn("Join", () => JoinServer(s), accent: true, margin: new Thickness(0));
            join.IsEnabled = americasm && !s.Full;
            join.VerticalAlignment = VerticalAlignment.Center;
            System.Windows.Automation.AutomationProperties.SetName(join, "Join " + s.Name);
            Grid.SetColumn(join, 2);
            g.Children.Add(join);

            var card = Glass(new Border
            {
                CornerRadius = new CornerRadius(16), Padding = new Thickness(22, 14, 22, 14), Margin = new Thickness(0, 0, 0, 10),
                BorderThickness = new Thickness(1), Child = g,
            });
            HoverGlow(card);
            return card;
        }

        Border ServerPill(string text, string hex, string tip = null)
        {
            var p = Pill(text, hex, tip);
            p.Margin = new Thickness(0, 0, 6, 4);   // they may wrap to a second line
            return p;
        }

        void JoinServer(MpServer s)
        {
            if (Busy) { ToastMsg("Close the running game first", false); return; }
            try { using var p = Process.Start(new ProcessStartInfo(AmericasM.JoinLink(s.Id)) { UseShellExecute = true }); ToastMsg($"Opening AmericasM: {s.Name}"); }
            catch (Exception ex) { ToastMsg("AmericasM could not be opened: " + ex.Message, false); }
        }
    }
}
