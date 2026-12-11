using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using IOPath = System.IO.Path;

namespace Ember
{
    /// One mod listed on PortWatch (portwatch-vi.xyz/mods), with players' works / doesn't-work votes per port.
    public class PwMod
    {
        public string Id, Name, Repo, Category, Desc, Image, Avatar, Licence, ReleaseTag;
        public DateTime? ReleaseAt, ListedAt;
        public int Likes, Stars, Trending, Today;
        public bool Stale, Archived;
        public List<(string name, int yes, int n)> Works = new List<(string, int, int)>();
    }

    /// PortWatch's mod list (data/mods.json), refreshed at most every 10 minutes; the last copy is kept for offline.
    public static class PortWatchMods
    {
        const string Url = "https://portwatch-vi.xyz/data/mods.json";
        static List<PwMod> cached;
        static DateTime loadedAt;
        static string CacheFile => IOPath.Combine(AppContext.BaseDirectory, "pw-mods-cache.json");

        public static List<PwMod> Current => cached;

        public static async Task<List<PwMod>> Load(bool force = false)
        {
            if (!force && cached != null && DateTime.Now - loadedAt < TimeSpan.FromMinutes(10)) return cached;
            string json = null;
            try { json = await Net.Http.GetStringAsync(Url); File.WriteAllText(CacheFile, json); }
            catch { try { if (File.Exists(CacheFile)) json = File.ReadAllText(CacheFile); } catch { } }
            if (json == null) return cached;
            cached = Parse(json);
            loadedAt = DateTime.Now;
            return cached;
        }

        static List<PwMod> Parse(string json)
        {
            var list = new List<PwMod>();
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("mods", out var mods)) return list;
            foreach (var m in mods.EnumerateArray())
            {
                string S(JsonElement e, string k) => e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
                int I(JsonElement e, string k) => e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : 0;
                DateTime? D(JsonElement e, string k) => DateTime.TryParse(S(e, k), out var d) ? d.ToLocalTime() : null;
                var p = new PwMod
                {
                    Id = S(m, "id"), Name = S(m, "name"), Repo = S(m, "repo"), Category = S(m, "category") ?? "other",
                    Likes = I(m, "likes"), Trending = I(m, "trending"), Today = I(m, "today"),
                    Stale = m.TryGetProperty("stale", out var st) && st.ValueKind == JsonValueKind.True, ListedAt = D(m, "listedAt"),
                };
                if (m.TryGetProperty("gh", out var gh) && gh.ValueKind == JsonValueKind.Object)
                {
                    p.Desc = S(gh, "lead") ?? S(gh, "description");
                    p.Image = S(gh, "image"); p.Avatar = S(gh, "avatar"); p.Licence = S(gh, "licence");
                    p.Stars = I(gh, "stars");
                    p.Archived = gh.TryGetProperty("archived", out var ar) && ar.ValueKind == JsonValueKind.True;
                    if (gh.TryGetProperty("release", out var rel) && rel.ValueKind == JsonValueKind.Object) { p.ReleaseTag = S(rel, "tag"); p.ReleaseAt = D(rel, "at"); }
                }
                if (m.TryGetProperty("works", out var works) && works.ValueKind == JsonValueKind.Array)
                    foreach (var w in works.EnumerateArray()) p.Works.Add((S(w, "name") ?? S(w, "build"), I(w, "yes"), I(w, "n")));
                if (p.Id != null && p.Repo != null) list.Add(p);
            }
            return list;
        }
    }

    public partial class MainWindow
    {
        string modCat = "all", modSort = "Trending";
        int modShown = 24;
        readonly HashSet<string> pwBusy = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        static readonly string[] ModCats = { "all", "menus", "fun", "graphics", "multiplayer", "hooks", "other" };   // PortWatch's, launchers left out

        /// This build's name on PortWatch (what players' "works on" votes name).
        string PwName(Profile p) => pw?.Builds.FirstOrDefault(b => string.Equals(b.Repo, p.ForkId, StringComparison.OrdinalIgnoreCase))?.Name ?? (p.ForkId != null ? ForkName(p.ForkId) : null);

        static string ModKey(PwMod m) => "pw-" + m.Id;

        /// Where an installed copy of this PortWatch mod is recorded: Ember's own catalog entry for the same repo, or the PortWatch id.
        (string key, InstalledCatalogMod inst) InstalledFor(PwMod m, Dictionary<string, InstalledCatalogMod> installed)
        {
            var cat = Catalog.Current.Mods.FirstOrDefault(c => string.Equals(c.Repo, m.Repo, StringComparison.OrdinalIgnoreCase));
            if (cat != null && installed.TryGetValue(cat.Id, out var a)) return (cat.Id, a);
            return installed.TryGetValue(ModKey(m), out var b) ? (ModKey(m), b) : (null, null);
        }

        // ---------------- the browser ----------------

        void ModsHubCards()
        {
            var mods = PortWatchMods.Current;
            if (mods == null)
            {
                Page.Children.Add(ShimmerCard(3));
                _ = PortWatchMods.Load().ContinueWith(t => { if (page == "Mods") RenderPage(); }, TaskScheduler.FromCurrentSynchronizationContext());
                return;
            }
            var installed = Catalog.Installed(cur.RunnerDir);
            UpdatesCard(installed, mods);

            var here = PwName(cur);
            IEnumerable<PwMod> list = mods.Where(m => !string.Equals(m.Category, "launchers", StringComparison.OrdinalIgnoreCase) && !m.Archived)
                                          .Where(m => modCat == "all" || string.Equals(m.Category, modCat, StringComparison.OrdinalIgnoreCase))
                                          .Where(m => Matches(m.Name, m.Repo, m.Desc ?? "", m.Category));
            (int yes, int n) WorksHere(PwMod m) { var w = m.Works.FirstOrDefault(x => string.Equals(x.name, here, StringComparison.OrdinalIgnoreCase)); return (w.yes, w.n); }
            list = modSort switch
            {
                "Most liked" => list.OrderByDescending(m => m.Likes).ThenByDescending(m => m.Stars),
                "Newest" => list.OrderByDescending(m => m.ListedAt ?? DateTime.MinValue),
                "Works here" => list.OrderByDescending(m => WorksHere(m).yes).ThenByDescending(m => m.Likes),
                _ => list.OrderByDescending(m => m.Trending).ThenByDescending(m => m.Today).ThenByDescending(m => m.Likes),
            };
            var all = list.ToList();

            var bar = new StackPanel { Orientation = Orientation.Horizontal };
            bar.Children.Add(Combo(ModCats.Select(c => c == "all" ? "All categories" : char.ToUpperInvariant(c[0]) + c.Substring(1)), modCat == "all" ? "All categories" : char.ToUpperInvariant(modCat[0]) + modCat.Substring(1), false,
                v => { modCat = v == "All categories" ? "all" : v.ToLowerInvariant(); modShown = 24; RenderPage(); }, 160));
            bar.Children.Add(Combo(new[] { "Trending", "Most liked", "Newest", "Works here" }, modSort, false, v => { modSort = v; RenderPage(); }, 130));
            bar.Children.Add(Btn("PortWatch", () => OpenUrl("https://portwatch-vi.xyz/mods/")));
            Page.Children.Add(Card($"Browse mods  ·  {all.Count}",
                $"Live from PortWatch's mod list (other launchers left out). \"Works on {here}\" counts players' reports for this build. Mods that install themselves into larp's mods folder install here in one click; for others, Get it, then drop the download onto Ember.",
                null, bar));

            foreach (var m in all.Take(modShown)) Page.Children.Add(ModRow(m, installed, WorksHere(m), here));
            if (all.Count > modShown) Page.Children.Add(Btn($"Show more ({all.Count - modShown})", () => { modShown += 24; RenderPage(); }));
        }

        Border ModRow(PwMod m, Dictionary<string, InstalledCatalogMod> installed, (int yes, int n) works, string here)
        {
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var thumb = new Border { Width = 150, Height = 84, CornerRadius = new CornerRadius(10), ClipToBounds = true, Background = new SolidColorBrush(Color.FromArgb(0x30, 255, 255, 255)), Margin = new Thickness(0, 0, 16, 0), VerticalAlignment = VerticalAlignment.Top };
            if (!string.IsNullOrEmpty(m.Image) && Uri.TryCreate(m.Image, UriKind.Absolute, out var img) && img.Scheme == "https")
                try { var b = new BitmapImage(); b.BeginInit(); b.UriSource = img; b.DecodePixelWidth = 300; b.CacheOption = BitmapCacheOption.OnLoad; b.EndInit(); thumb.Background = new ImageBrush(b) { Stretch = Stretch.UniformToFill }; } catch { }
            g.Children.Add(thumb);

            var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var title = new WrapPanel();
            title.Children.Add(new TextBlock { Text = m.Name, FontSize = 15.5, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 8, 2) });
            title.Children.Add(Pill(m.Category.ToUpperInvariant(), "#8E8EA3"));
            if (works.n > 0) title.Children.Add(Pill(works.yes * 2 >= works.n ? $"WORKS ON {here?.ToUpperInvariant()} · {works.yes}/{works.n}" : $"ISSUES ON {here?.ToUpperInvariant()} · {works.yes}/{works.n}", works.yes * 2 >= works.n ? "#3DDC97" : "#FF8A2B", "Players' reports for this build on PortWatch"));
            else if (m.Works.Count > 0) title.Children.Add(Pill("TESTED ON " + string.Join(", ", m.Works.Select(w => w.name).Take(2)).ToUpperInvariant(), "#5C9CFF"));
            if (m.Trending > 0) title.Children.Add(Pill("TRENDING", "#FF2E88"));
            info.Children.Add(title);
            if (!string.IsNullOrEmpty(m.Desc)) info.Children.Add(new TextBlock { Text = m.Desc, FontSize = 12.5, Foreground = (Brush)FindResource("Muted"), TextWrapping = TextWrapping.Wrap, MaxHeight = 36, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 3, 0, 0) });
            var meta = new List<string> { m.Repo };
            if (m.Stars > 0) meta.Add($"★ {m.Stars}");
            if (m.Likes > 0) meta.Add($"♥ {m.Likes}");
            if (m.ReleaseTag != null) meta.Add($"{m.ReleaseTag} · {Ago(m.ReleaseAt ?? DateTime.Now)}");
            if (m.Licence != null) meta.Add(m.Licence);
            info.Children.Add(new TextBlock { Text = string.Join("   ·   ", meta), FontSize = 11.5, Foreground = (Brush)FindResource("Faint"), Margin = new Thickness(0, 5, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis });
            Grid.SetColumn(info, 1); g.Children.Add(info);

            var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
            var (key, inst) = InstalledFor(m, installed);
            if (inst != null)
            {
                bool on = Catalog.IsEnabled(cur.RunnerDir, inst);
                actions.Children.Add(Pill($"INSTALLED · {inst.Tag}", "#3DDC97"));
                if (m.ReleaseTag != null && m.ReleaseTag != inst.Tag) actions.Children.Add(Btn(pwBusy.Contains(m.Id) ? "Updating…" : "Update", async () => await InstallPwMod(m), accent: true));
                var prof = cur;
                actions.Children.Add(Btn(on ? "Turn off" : "Turn on", () => { if (Busy) { ToastMsg("Close the game first", false); return; } Catalog.SetEnabled(key, prof.RunnerDir, !on); RenderPage(); }));
                actions.Children.Add(Btn("Remove", () => { if (Busy) { ToastMsg("Close the game first", false); return; } Catalog.Remove(key, prof.RunnerDir); ToastMsg($"{m.Name} removed"); RenderPage(); }));
            }
            else
            {
                // "Get it" when Ember can't place it: no release yet, or Ember's catalog says it needs its own installer.
                var cb = Catalog.Current.Mods.FirstOrDefault(c => string.Equals(c.Repo, m.Repo, StringComparison.OrdinalIgnoreCase))?.Builds.FirstOrDefault(b => b.Runtime == Catalog.RuntimeOf(cur));
                bool manual = m.ReleaseTag == null || (cb != null && cb.Install != "auto");
                if (manual) actions.Children.Add(Btn("Get it", () => OpenUrl(m.ReleaseTag != null ? $"https://github.com/{m.Repo}/releases/latest" : $"https://github.com/{m.Repo}")));
                else actions.Children.Add(Btn(pwBusy.Contains(m.Id) ? "Installing…" : "Install", async () => await InstallPwMod(m), accent: true));
            }
            actions.Children.Add(Btn("Page", () => OpenUrl($"https://github.com/{m.Repo}")));
            Grid.SetColumn(actions, 2); g.Children.Add(actions);

            var card = Glass(new Border { CornerRadius = new CornerRadius(16), BorderThickness = new Thickness(1), Padding = new Thickness(14), Margin = new Thickness(0, 0, 0, 10), Child = g });
            HoverGlow(card);
            return card;
        }

        // ---------------- installing ----------------

        /// Ember's own rules when its catalog knows the mod; otherwise only layouts that clearly belong in larp's mods
        /// folder: a release that is just a .dll/.asi, or a zip with a mods/ folder. Anything else: its release page.
        async Task InstallPwMod(PwMod m)
        {
            if (Busy) { ToastMsg("Close the game first: mods load when it starts.", false); return; }
            if (!pwBusy.Add(m.Id)) return;
            RenderPage();
            var prof = cur;
            try
            {
                var rels = await GitHub.Releases(m.Repo);
                var rt = Catalog.RuntimeOf(prof);
                var cat = Catalog.Current.Mods.FirstOrDefault(c => string.Equals(c.Repo, m.Repo, StringComparison.OrdinalIgnoreCase));
                var cb = cat?.Builds.FirstOrDefault(b => b.Runtime == rt);
                if (cat != null && cb != null)
                {
                    if (cb.Install != "auto") { ToastMsg($"{m.Name} needs its own installer: {cb.Note ?? "see its release"}", false); OpenUrl($"https://github.com/{m.Repo}/releases/latest"); return; }
                    var (crel, casset) = Catalog.Match(rels, cb);
                    if (casset == null) { ToastMsg($"{m.Name} has no download for this build yet", false); return; }
                    var n0 = await Catalog.Install(cat, cb, crel, casset, prof.RunnerDir);
                    ToastAct($"{m.Name} {crel.Tag} installed ({n0} files)", "Play now", () => { if (!Busy && cur == prof) StartPlay(false); }); PlaySound("chime");
                    return;
                }
                var rel = rels.FirstOrDefault(r => !r.Pre && r.Assets.Count > 0);
                if (rel == null) { ToastMsg($"{m.Name} has no release to download; opening its page", false); OpenUrl($"https://github.com/{m.Repo}"); return; }
                var plain = rel.Assets.Where(a => Regex.IsMatch(a.Name ?? "", @"\.(dll|asi)$", RegexOptions.IgnoreCase)).ToList();
                var zips = rel.Assets.Where(a => (a.Name ?? "").EndsWith(".zip", StringComparison.OrdinalIgnoreCase) && !Regex.IsMatch(a.Name, "linux|nvidia|source", RegexOptions.IgnoreCase))
                                     .OrderByDescending(a => Regex.IsMatch(a.Name, "larp|amd", RegexOptions.IgnoreCase)).ToList();
                var mod = new CatalogMod { Id = ModKey(m), Name = m.Name, Repo = m.Repo };
                CatalogBuild build = null; Asset asset = null;
                if (plain.Count == 1)
                {
                    asset = plain[0];
                    build = new CatalogBuild { Runtime = rt, Install = "auto", Asset = "^" + Regex.Escape(asset.Name) + "$", Rules = { new CatalogRule { From = @"^([^/\\]+\.(?:dll|asi))$", To = "mods" } } };
                }
                else if (zips.Count > 0)
                {
                    asset = zips[0];
                    build = new CatalogBuild { Runtime = rt, Install = "auto", Asset = "^" + Regex.Escape(asset.Name) + "$", Rules = { new CatalogRule { From = "^(?:[^/]+/)?mods/(.+)$", To = "mods" } } };
                }
                if (build == null) { ToastMsg($"{m.Name} has its own installer; opening its release. Drop its files onto Ember to install them.", false); OpenUrl($"https://github.com/{m.Repo}/releases/latest"); return; }
                try
                {
                    var n = await Catalog.Install(mod, build, rel, asset, prof.RunnerDir);
                    ToastAct($"{m.Name} {rel.Tag} installed ({n} files)", "Play now", () => { if (!Busy && cur == prof) StartPlay(false); }); PlaySound("chime");
                }
                catch (InvalidOperationException ex) when (ex.Message.Contains("laid out differently"))
                {
                    ToastMsg($"{m.Name} isn't laid out for larp's mods folder; opening its release. Follow its instructions, or drop its files onto Ember.", false);
                    OpenUrl($"https://github.com/{m.Repo}/releases/latest");
                }
            }
            catch (Exception ex) { ToastMsg($"{m.Name}: {ex.Message}", false); }
            finally { pwBusy.Remove(m.Id); if (page == "Mods") RenderPage(); }
        }

        // ---------------- updates ----------------

        List<(string name, Func<Task> run, string from, string to)> pendingUpdates;

        /// Installed mods (Ember's catalog and PortWatch's) with a newer release, and Update all.
        void UpdatesCard(Dictionary<string, InstalledCatalogMod> installed, List<PwMod> mods)
        {
            var ups = new List<(string, Func<Task>, string, string)>();
            foreach (var (key, inst) in installed)
            {
                var pm = key.StartsWith("pw-") ? mods.FirstOrDefault(x => ModKey(x) == key) : null;
                var cat = pm == null ? Catalog.Current.Mods.FirstOrDefault(c => c.Id == key) : null;
                var repo = pm?.Repo ?? cat?.Repo;
                if (repo == null) continue;
                var latest = pm?.ReleaseTag ?? mods.FirstOrDefault(x => string.Equals(x.Repo, repo, StringComparison.OrdinalIgnoreCase))?.ReleaseTag ?? GitHub.Cached(repo)?.FirstOrDefault(r => !r.Pre)?.Tag;
                if (latest == null || latest == inst.Tag) continue;
                var target = pm ?? mods.FirstOrDefault(x => string.Equals(x.Repo, repo, StringComparison.OrdinalIgnoreCase)) ?? new PwMod { Id = key, Name = cat.Name, Repo = repo };
                ups.Add((target.Name, () => InstallPwMod(target), inst.Tag, latest));
            }
            pendingUpdates = ups;
            if (ups.Count == 0) return;
            var sp = new StackPanel();
            foreach (var (name, _, from, to) in ups) sp.Children.Add(new TextBlock { Text = $"{name}   {from}  →  {to}", FontSize = 13, Margin = new Thickness(0, 2, 0, 2) });
            Page.Children.Add(Card($"Updates  ·  {ups.Count}", "Newer releases of mods you installed. The old files are replaced; your other mods aren't touched.", sp,
                Btn("Update all", async () =>
                {
                    if (Busy) { ToastMsg("Close the game first", false); return; }
                    foreach (var u in ups) await u.Item2();
                    ToastMsg("Mods updated");
                }, accent: true)));
        }

        // ---------------- drag and drop ----------------

        void InitModDrop()
        {
            AllowDrop = true;
            DragOver += (s, e) =>
            {
                bool ok = page == "Mods" && cur != null && cur.Kind != "custom" && e.Data.GetDataPresent(DataFormats.FileDrop)
                          && ((string[])e.Data.GetData(DataFormats.FileDrop)).All(f => Regex.IsMatch(f, @"\.(zip|dll|asi)$", RegexOptions.IgnoreCase));
                e.Effects = ok ? DragDropEffects.Copy : DragDropEffects.None;
                e.Handled = true;
            };
            Drop += (s, e) =>
            {
                if (page != "Mods" || cur == null || cur.Kind == "custom" || !e.Data.GetDataPresent(DataFormats.FileDrop)) return;
                if (Busy) { ToastMsg("Close the game first", false); return; }
                var dir = Mods.DirFor(cur);
                Directory.CreateDirectory(dir);
                var added = new List<string>();
                try
                {
                    foreach (var f in (string[])e.Data.GetData(DataFormats.FileDrop))
                    {
                        if (Regex.IsMatch(f, @"\.(dll|asi)$", RegexOptions.IgnoreCase)) { File.Copy(f, IOPath.Combine(dir, IOPath.GetFileName(f)), true); added.Add(IOPath.GetFileName(f)); continue; }
                        using var zip = ZipFile.OpenRead(f);
                        // A zip laid out with a mods/ folder keeps its layout; otherwise its .dll/.asi files (and same-named
                        // .ini settings) go straight into the mods folder.
                        var withMods = zip.Entries.Where(x => Regex.IsMatch(x.FullName.Replace('\\', '/'), "^(?:[^/]+/)?mods/.+[^/]$", RegexOptions.IgnoreCase)).ToList();
                        var pick = withMods.Count > 0 ? withMods : zip.Entries.Where(x => Regex.IsMatch(x.Name, @"\.(dll|asi|ini)$", RegexOptions.IgnoreCase)).ToList();
                        foreach (var x in pick)
                        {
                            var rel = withMods.Count > 0 ? Regex.Replace(x.FullName.Replace('\\', '/'), "^(?:[^/]+/)?mods/", "", RegexOptions.IgnoreCase) : x.Name;
                            // Zip Slip guard: the entry's path must resolve inside the mods folder.
                            var dest = SafePath.Inside(dir, rel);
                            if (dest == null) continue;
                            Directory.CreateDirectory(IOPath.GetDirectoryName(dest));
                            x.ExtractToFile(dest, true);
                            added.Add(rel);
                        }
                    }
                }
                catch (Exception ex) { ToastMsg("Could not add that: " + ex.Message, false); return; }
                ToastMsg(added.Count == 0 ? "No .dll or .asi files in that." : $"Added {added.Count} file(s) to this build's mods: {string.Join(", ", added.Take(3))}{(added.Count > 3 ? "…" : "")}", added.Count > 0);
                if (added.Count > 0) PlaySound("chime");
                RenderPage();
            };
        }
    }
}
