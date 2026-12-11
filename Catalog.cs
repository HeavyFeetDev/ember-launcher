using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using IOPath = System.IO.Path;

namespace Ember
{
    public class CatalogRule { public string From { get; set; } public string To { get; set; } }

    public class CatalogBuild
    {
        public string Runtime { get; set; }
        public string Asset { get; set; }
        public string Install { get; set; }      // auto | manual
        public string Note { get; set; }
        public List<CatalogRule> Rules { get; set; } = new();
    }

    public class CatalogMod
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string Repo { get; set; }
        public string Kind { get; set; }
        public string License { get; set; }
        public string About { get; set; }
        public List<string> Conflicts { get; set; } = new();
        public List<string> Requires { get; set; } = new();
        public List<string> Forks { get; set; } = new();
        public List<CatalogBuild> Builds { get; set; } = new();
    }

    public class ModCatalog
    {
        public int Schema { get; set; }
        public string Updated { get; set; }
        public List<CatalogMod> Mods { get; set; } = new();
    }

    public class InstalledCatalogMod
    {
        public string Tag { get; set; }
        public List<string> Files { get; set; } = new();   // relative to the version folder
    }

    /// The mod catalog: catalog/mods.json in Ember's repository (so it can change without a new Ember), a
    /// cached copy for offline starts, and the copy built into Ember. Automatic installs copy a release's
    /// files by the entry's rules, the way the mod's own installer does, and remember every file placed.
    public static class Catalog
    {
        const string Url = "https://raw.githubusercontent.com/" + SelfUpdate.Repo + "/HEAD/catalog/mods.json";
        static readonly JsonSerializerOptions Json = new JsonSerializerOptions { PropertyNameCaseInsensitive = true, WriteIndented = true };
        static string CacheFile => IOPath.Combine(AppContext.BaseDirectory, "catalog-cache.json");
        public static ModCatalog Current { get; private set; } = Builtin();
        public static string Source { get; private set; } = "built in";

        static ModCatalog Builtin()
        {
            try
            {
                using var s = typeof(Catalog).Assembly.GetManifestResourceStream("catalog.mods.json");
                return s == null ? new ModCatalog() : JsonSerializer.Deserialize<ModCatalog>(s, Json) ?? new ModCatalog();
            }
            catch { return new ModCatalog(); }
        }

        public static async Task Refresh()
        {
            try
            {
                using var cts = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(10));
                var text = await Net.Http.GetStringAsync(Url + "?t=" + DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 600, cts.Token);
                var c = JsonSerializer.Deserialize<ModCatalog>(text, Json);
                if (c?.Mods?.Count > 0 && c.Schema == 1) { Current = c; Source = "online"; File.WriteAllText(CacheFile, text); return; }
            }
            catch { }
            try
            {
                if (File.Exists(CacheFile))
                {
                    var c = JsonSerializer.Deserialize<ModCatalog>(File.ReadAllText(CacheFile), Json);
                    if (c?.Mods?.Count > 0) { Current = c; Source = "saved copy"; return; }
                }
            }
            catch { }
            Current = Builtin(); Source = "built in";
        }

        public static string RuntimeOf(Profile p) => p.Kind == "larp" ? "larp" : p.Kind == "exe" ? "victory" : null;

        /// The catalog entries for this build: its runtime, and its fork when an entry names forks.
        public static List<(CatalogMod mod, CatalogBuild build)> For(Profile p)
        {
            var rt = RuntimeOf(p);
            if (rt == null) return new();
            return Current.Mods
                .Where(m => m.Forks == null || m.Forks.Count == 0 || m.Forks.Any(f => string.Equals(f, p.ForkId, StringComparison.OrdinalIgnoreCase)))
                .Select(m => (m, m.Builds.FirstOrDefault(b => b.Runtime == rt)))
                .Where(x => x.Item2 != null).ToList();
        }

        /// The newest full release with this build's download.
        public static (ReleaseInfo rel, Asset asset) Match(List<ReleaseInfo> rels, CatalogBuild b)
        {
            foreach (var r in rels.Where(r => !r.Pre))
            {
                var a = r.Assets.FirstOrDefault(x => Regex.IsMatch(x.Name ?? "", b.Asset, RegexOptions.IgnoreCase));
                if (a != null) return (r, a);
            }
            return (null, null);
        }

        // ---------------- installed state (per version folder) ----------------

        const string ManifestName = "ember-catalog.json";

        public static Dictionary<string, InstalledCatalogMod> Installed(string versionDir)
        {
            try
            {
                var f = IOPath.Combine(versionDir, ManifestName);
                return File.Exists(f) ? JsonSerializer.Deserialize<Dictionary<string, InstalledCatalogMod>>(File.ReadAllText(f), Json) ?? new() : new();
            }
            catch { return new(); }
        }

        static void Save(string versionDir, Dictionary<string, InstalledCatalogMod> m) =>
            File.WriteAllText(IOPath.Combine(versionDir, ManifestName), JsonSerializer.Serialize(m, Json));

        static string Sha(byte[] b) => Convert.ToHexString(SHA256.HashData(b));
        static string ShaFile(string f) { using var s = File.OpenRead(f); return Convert.ToHexString(SHA256.HashData(s)); }

        public static bool IsEnabled(string versionDir, InstalledCatalogMod m) =>
            m.Files.Where(f => Regex.IsMatch(f, @"\.(dll|asi)$", RegexOptions.IgnoreCase)).Any(f => File.Exists(IOPath.Combine(versionDir, f)));

        /// Downloads a release and places its files by the rules. Refuses (and changes nothing) when a file would
        /// replace larp's own file, your own mod, or a different file another catalog mod placed.
        public static async Task<int> Install(CatalogMod mod, CatalogBuild b, ReleaseInfo rel, Asset asset, string versionDir)
        {
            byte[] data;
            using (var resp = await Net.Http.GetAsync(asset.Url))
            {
                resp.EnsureSuccessStatusCode();
                data = await resp.Content.ReadAsByteArrayAsync();
            }
            if (asset.Sha256 != null && Sha(data) != asset.Sha256) throw new InvalidOperationException("The download does not match GitHub's checksum.");

            var entries = new List<(string name, Func<byte[]> read)>();
            if (asset.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                var zip = new ZipArchive(new MemoryStream(data));
                foreach (var e in zip.Entries.Where(e => !e.FullName.EndsWith("/")))
                {
                    var entry = e;
                    entries.Add((e.FullName.Replace('\\', '/'), () => { using var s = entry.Open(); using var ms = new MemoryStream(); s.CopyTo(ms); return ms.ToArray(); }));
                }
            }
            else entries.Add((asset.Name, () => data));

            var plan = new List<(string dest, byte[] bytes)>();
            foreach (var (name, read) in entries)
                foreach (var rule in b.Rules)
                {
                    var m = Regex.Match(name, rule.From, RegexOptions.IgnoreCase);
                    if (!m.Success) continue;
                    var rel2 = m.Groups[1].Value.Replace('/', IOPath.DirectorySeparatorChar);
                    var root = rule.To == "bin" ? "bin" : "mods";
                    // Zip Slip guard: the entry's path must resolve inside the version's bin or mods folder.
                    if (rel2.Length == 0 || SafePath.Inside(IOPath.Combine(versionDir, root), rel2) == null) throw new InvalidDataException("Unsafe path in the download: " + name);
                    plan.Add((IOPath.Combine(root, rel2), read()));
                    break;
                }
            if (plan.Count == 0) throw new InvalidOperationException("This release's files are laid out differently from what the catalog expects; nothing was installed.");

            var installed = Installed(versionDir);
            installed.TryGetValue(mod.Id, out var mine);
            foreach (var (dest, bytes) in plan)
            {
                var full = IOPath.Combine(versionDir, dest);
                var existing = File.Exists(full) ? full : File.Exists(full + ".disabled") ? full + ".disabled" : null;
                if (existing == null) continue;
                if (mine != null && mine.Files.Contains(dest, StringComparer.OrdinalIgnoreCase)) continue;
                if (ShaFile(existing) == Sha(bytes)) continue;   // the same file (e.g. a loader two mods share)
                var owner = installed.FirstOrDefault(kv => kv.Key != mod.Id && kv.Value.Files.Contains(dest, StringComparer.OrdinalIgnoreCase));
                var who = owner.Key != null ? Current.Mods.FirstOrDefault(x => x.Id == owner.Key)?.Name ?? owner.Key : dest.StartsWith("bin") ? "larp itself" : "a mod you added yourself";
                throw new InvalidOperationException($"{mod.Name} would replace {dest} from {who} with a different file. Remove that first; nothing was installed.");
            }

            // Update: the old version's files go first (shared files stay).
            if (mine != null) Remove(mod.Id, versionDir);
            foreach (var (dest, bytes) in plan)
            {
                var full = IOPath.Combine(versionDir, dest);
                Directory.CreateDirectory(IOPath.GetDirectoryName(full));
                if (File.Exists(full + ".disabled")) File.Delete(full + ".disabled");
                File.WriteAllBytes(full, bytes);
            }
            installed = Installed(versionDir);
            installed[mod.Id] = new InstalledCatalogMod { Tag = rel.Tag, Files = plan.Select(p => p.dest).Distinct(StringComparer.OrdinalIgnoreCase).ToList() };
            Save(versionDir, installed);
            return plan.Count;
        }

        /// Deletes the files a catalog mod placed, except those another installed catalog mod also uses.
        public static void Remove(string id, string versionDir)
        {
            var installed = Installed(versionDir);
            if (!installed.TryGetValue(id, out var mine)) return;
            var shared = new HashSet<string>(installed.Where(kv => kv.Key != id).SelectMany(kv => kv.Value.Files), StringComparer.OrdinalIgnoreCase);
            foreach (var f in mine.Files.Where(f => !shared.Contains(f)))
                foreach (var variant in new[] { f, f + ".disabled", f + ".ember-off" })
                {
                    var full = IOPath.Combine(versionDir, variant);
                    if (File.Exists(full)) File.Delete(full);
                }
            // Folders the mod made under mods\ that are empty now.
            foreach (var dir in mine.Files.Select(f => IOPath.GetDirectoryName(IOPath.Combine(versionDir, f))).Distinct().OrderByDescending(d => d.Length))
            {
                var modsRoot = IOPath.Combine(versionDir, "mods");
                for (var d = dir; d != null && d.Length > modsRoot.Length && d.StartsWith(modsRoot, StringComparison.OrdinalIgnoreCase); d = IOPath.GetDirectoryName(d))
                    if (Directory.Exists(d) && !Directory.EnumerateFileSystemEntries(d).Any()) Directory.Delete(d); else break;
            }
            installed.Remove(id);
            Save(versionDir, installed);
        }

        /// Switches a catalog mod's .dll/.asi files (its loader in bin included) on or off by renaming them.
        public static void SetEnabled(string id, string versionDir, bool on)
        {
            var installed = Installed(versionDir);
            if (!installed.TryGetValue(id, out var mine)) return;
            var sharedOn = new HashSet<string>(installed.Where(kv => kv.Key != id && IsEnabled(versionDir, kv.Value)).SelectMany(kv => kv.Value.Files), StringComparer.OrdinalIgnoreCase);
            foreach (var f in mine.Files.Where(f => Regex.IsMatch(f, @"\.(dll|asi)$", RegexOptions.IgnoreCase)))
            {
                if (!on && sharedOn.Contains(f)) continue;   // another enabled mod still needs it
                var full = IOPath.Combine(versionDir, f);
                if (on && File.Exists(full + ".disabled")) { if (File.Exists(full)) File.Delete(full); File.Move(full + ".disabled", full); }
                if (!on && File.Exists(full)) { if (File.Exists(full + ".disabled")) File.Delete(full + ".disabled"); File.Move(full, full + ".disabled"); }
            }
        }

        // ---------------- loaders paused for a run without mods ----------------

        /// Loaders a catalog mod put next to larp.exe start mods by themselves, so LARP_NO_MODS does not stop
        /// them: for a run without mods they are renamed to .ember-off until the game closes.
        public static List<string> PauseLoaders(string versionDir)
        {
            var paused = new List<string>();
            foreach (var f in Installed(versionDir).Values.SelectMany(v => v.Files).Distinct(StringComparer.OrdinalIgnoreCase)
                         .Where(f => f.StartsWith("bin" + IOPath.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) && f.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)))
            {
                var full = IOPath.Combine(versionDir, f);
                if (!File.Exists(full)) continue;
                try { File.Move(full, full + ".ember-off"); paused.Add(full); } catch { }
            }
            return paused;
        }

        /// Puts paused loaders back (after the run, or at the next start if Ember was closed during it).
        public static void ResumeLoaders(string versionDir)
        {
            var bin = IOPath.Combine(versionDir, "bin");
            if (!Directory.Exists(bin)) return;
            foreach (var off in Directory.GetFiles(bin, "*.ember-off"))
            {
                var orig = off.Substring(0, off.Length - ".ember-off".Length);
                try { if (!File.Exists(orig)) File.Move(off, orig); else File.Delete(off); } catch { }
            }
        }
    }

    public partial class MainWindow
    {
        readonly HashSet<string> catalogBusy = new HashSet<string>();
        readonly Dictionary<string, string> catalogErrors = new Dictionary<string, string>();
        bool catalogRefreshed;

        /// "Mods for this build": only catalog entries for this build's runtime (and fork), and for automatic
        /// installs only when the mod's latest release really has a download for it.
        void CatalogCard()
        {
            if (cur == null || cur.Kind == "custom") return;
            if (!catalogRefreshed) { catalogRefreshed = true; _ = Catalog.Refresh().ContinueWith(_ => Dispatcher.BeginInvoke(new Action(() => { if (page == "Mods") RenderPage(); }))); }
            var entries = Catalog.For(cur);
            var runtime = Catalog.RuntimeOf(cur);
            var installed = Catalog.Installed(cur.RunnerDir);
            var body = new StackPanel();
            int shown = 0;
            foreach (var (mod, b) in entries.OrderBy(x => x.Item2.Install == "auto" ? 0 : 1).ThenBy(x => x.Item1.Name))
            {
                var row = CatalogRow(mod, b, installed);
                if (row == null) continue;
                body.Children.Add(row);
                shown++;
            }
            if (shown == 0) body.Children.Add(new TextBlock { Text = $"No mods in the catalog for {runtime} builds yet.", FontSize = 12.5, Foreground = (Brush)FindResource("Muted") });
            var head = Btn("Catalog on GitHub", () => OpenUrl($"https://github.com/{SelfUpdate.Repo}/blob/HEAD/catalog/mods.json"), margin: new Thickness(0));
            Page.Children.Add(Card($"Mods for this build  ·  {shown}",
                $"Trainers and mods that work with {(runtime == "larp" ? "larp builds" : "VIctory-style programs")}. Installs come from each mod's own GitHub release (SHA-256 checked) and are placed the way the mod's installer places them. Catalog: {Catalog.Source}.", body, head));
        }

        FrameworkElement CatalogRow(CatalogMod mod, CatalogBuild b, Dictionary<string, InstalledCatalogMod> installed)
        {
            bool auto = b.Install == "auto" && cur.Kind == "larp";
            installed.TryGetValue(mod.Id, out var have);
            ReleaseInfo rel = null; Asset asset = null;
            if (auto || have != null)
            {
                var rels = GitHub.Cached(mod.Repo);
                if (rels == null && !catalogBusy.Contains("rel:" + mod.Repo) && !catalogErrors.ContainsKey(mod.Repo))
                {
                    catalogBusy.Add("rel:" + mod.Repo);
                    GitHub.Releases(mod.Repo).ContinueWith(t =>
                    {
                        catalogBusy.Remove("rel:" + mod.Repo);
                        if (t.IsFaulted) catalogErrors[mod.Repo] = t.Exception.GetBaseException().Message;
                        if (page == "Mods") RenderPage();
                    }, TaskScheduler.FromCurrentSynchronizationContext());
                }
                if (rels != null) (rel, asset) = Catalog.Match(rels, b);
                // Live check: an automatic entry whose latest release has no download for this build is hidden.
                if (auto && have == null && rels != null && asset == null) return null;
                if (auto && have == null && catalogErrors.ContainsKey(mod.Repo)) return null;
            }

            var g = new Grid { MinHeight = 60 };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var left = new StackPanel { Margin = new Thickness(0, 10, 14, 10), VerticalAlignment = VerticalAlignment.Center };
            var title = new StackPanel { Orientation = Orientation.Horizontal };
            title.Children.Add(new TextBlock { Text = mod.Name, FontSize = 14, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center });
            title.Children.Add(Pill((mod.Kind ?? "Mod").ToUpperInvariant(), mod.Kind == "Trainer" || mod.Kind == "Mod menu" ? "#FF6B8E" : mod.Kind == "Framework" ? "#2EC5FF" : mod.Kind == "Visual" ? "#B84DFF" : "#FFC15C"));
            if (have != null) title.Children.Add(Pill($"INSTALLED · {have.Tag}", "#3DDC97"));
            if (have != null && rel != null && rel.Tag != have.Tag) title.Children.Add(Pill($"UPDATE · {rel.Tag}", "#FF8A2B"));
            if (!auto) title.Children.Add(Pill("OWN INSTALLER", "#8E8EA3", b.Note));
            left.Children.Add(title);
            var sub = mod.About + (string.IsNullOrEmpty(mod.License) ? "" : $"  ·  {mod.License}") + (rel != null && have == null ? $"  ·  {rel.Tag}" : "");
            left.Children.Add(new TextBlock { Text = sub, FontSize = 12, Foreground = (Brush)FindResource("Muted"), Margin = new Thickness(0, 3, 0, 0), TextWrapping = TextWrapping.Wrap });

            // Conflicts and requirements.
            var conflict = mod.Conflicts?.FirstOrDefault(c => installed.ContainsKey(c));
            string warn = null;
            if (conflict != null && have == null) warn = $"Remove {Catalog.Current.Mods.FirstOrDefault(m => m.Id == conflict)?.Name ?? conflict} first: both run on the same script hook.";
            else if (mod.Requires?.Count > 0) warn = "Needs " + string.Join(", ", mod.Requires.Select(r => Catalog.Current.Mods.FirstOrDefault(m => m.Id == r)?.Name ?? r)) + ".";
            if (!auto && b.Note != null) warn = (warn == null ? "" : warn + " ") + b.Note;
            if (catalogErrors.TryGetValue("install:" + mod.Id, out var err)) warn = err;
            if (warn != null) left.Children.Add(new TextBlock { Text = warn, FontSize = 12, Foreground = new SolidColorBrush(Color.FromRgb(0xFF, 0xA2, 0x4D)), Margin = new Thickness(0, 4, 0, 0), TextWrapping = TextWrapping.Wrap });
            g.Children.Add(left);

            var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            bool busy = catalogBusy.Contains(mod.Id) || Busy;
            if (have != null && auto)
            {
                var on = new CheckBox { Style = (Style)FindResource("Switch"), IsChecked = Catalog.IsEnabled(cur.RunnerDir, have), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0), ToolTip = "On: loads at the next start" };
                on.Click += (s, e) => { try { Catalog.SetEnabled(mod.Id, cur.RunnerDir, on.IsChecked == true); ToastMsg($"{mod.Name} {(on.IsChecked == true ? "on" : "off")}"); } catch (Exception ex) { ToastMsg(ex.Message, false); } RenderPage(); };
                right.Children.Add(on);
            }
            right.Children.Add(Btn("GitHub", () => OpenUrl("https://github.com/" + mod.Repo), margin: new Thickness(0)));
            if (!auto) right.Children.Add(Btn("Release page", () => OpenUrl($"https://github.com/{mod.Repo}/releases/latest")));
            else if (have == null)
            {
                var install = Btn(catalogBusy.Contains(mod.Id) ? "Installing…" : asset == null ? "Checking…" : "Install", async () => await InstallCatalog(mod, b, rel, asset), accent: true);
                install.IsEnabled = !busy && asset != null && conflict == null;
                right.Children.Add(install);
            }
            else
            {
                if (rel != null && rel.Tag != have.Tag)
                {
                    var upd = Btn($"Update to {rel.Tag}", async () => await InstallCatalog(mod, b, rel, asset), accent: true);
                    upd.IsEnabled = !busy;
                    right.Children.Add(upd);
                }
                var rem = Btn("Remove", async () =>
                {
                    if (!await ShowModal($"Remove {mod.Name}?", $"Deletes the {have.Files.Count} file(s) it placed in this version (files another mod also uses stay).", null, "Remove", true)) return;
                    try { Catalog.Remove(mod.Id, cur.RunnerDir); ToastMsg($"{mod.Name} removed"); } catch (Exception ex) { ToastMsg(ex.Message, false); }
                    RenderPage();
                });
                Danger(rem);
                rem.IsEnabled = !busy;
                right.Children.Add(rem);
            }
            Grid.SetColumn(right, 1);
            g.Children.Add(right);
            return new Border { BorderBrush = (Brush)FindResource("StrokeSoft"), BorderThickness = new Thickness(0, 1, 0, 0), Child = g };
        }

        async Task InstallCatalog(CatalogMod mod, CatalogBuild b, ReleaseInfo rel, Asset asset)
        {
            if (Busy || LarpRunning()) { ToastMsg("Close the game first: mods load when it starts.", false); return; }
            catalogBusy.Add(mod.Id);
            catalogErrors.Remove("install:" + mod.Id);
            RenderPage();
            try
            {
                var n = await Catalog.Install(mod, b, rel, asset, cur.RunnerDir);
                ToastMsg($"{mod.Name} {rel.Tag} installed ({n} files). It loads at the next start; Play without mods skips it.");
            }
            catch (Exception ex) { catalogErrors["install:" + mod.Id] = ex.Message; ToastMsg(ex.Message, false); }
            finally { catalogBusy.Remove(mod.Id); RenderPage(); }
        }
    }
}
