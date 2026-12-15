using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace Ember
{
    // ---------------- Saves ----------------

    public class SaveBackup
    {
        public string Path, Name;
        public DateTime When;
        public long Size;
        public bool Auto;
    }

    public class SavePack
    {
        public string Name, Url;
        public long Size;
    }

    /// The game keeps its saves in <data>\<title id>\saves. Ember backs them up as zips with a "saves/" top folder
    /// (the layout community save packs use too), restores them, and installs save packs — always backing up the
    /// current saves first, and always unpacking beside the saves folder before swapping it in.
    public static class Saves
    {
        /// Community save packs: the saves\ folder of the AmericasLauncher repository (data, credited in the UI).
        public const string PacksRepo = "isaac-btw/AmericasLauncher";
        const string PacksApi = "https://api.github.com/repos/" + PacksRepo + "/contents/saves";
        public const int KeepAuto = 15;

        public static string VictoryHome => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "victory");

        /// Where a version's game data lives: the fork's shared data\ for larp packages, %LOCALAPPDATA%\victory\data
        /// for VIctory-style programs.
        public static string DataDir(Profile p) =>
            p.Kind == "larp" ? RunnerPaths.For(p.RunnerDir).DataDir
            : ExeEngine.Of(p) != null ? ExeEngine.Paths(p).DataDir
            : Path.Combine(VictoryHome, "data");

        public static string BackupDir(Profile p) => Path.Combine(Store.ForkDir(p.ForkId ?? "programs"), "save-backups");

        /// The saves folder in use: among data\*\saves, one with files wins over an empty one, then the newest.
        public static string Find(string dataDir)
        {
            try
            {
                if (!Directory.Exists(dataDir)) return null;
                return Directory.GetDirectories(dataDir)
                    .Select(d => Path.Combine(d, "saves"))
                    .Where(Directory.Exists)
                    .OrderByDescending(d => Directory.EnumerateFileSystemEntries(d).Any())
                    .ThenByDescending(Directory.GetLastWriteTimeUtc)
                    .FirstOrDefault();
            }
            catch { return null; }
        }

        public static (int files, long bytes, DateTime newest) Stats(string saves)
        {
            if (saves == null || !Directory.Exists(saves)) return (0, 0, default);
            var files = new DirectoryInfo(saves).GetFiles("*", SearchOption.AllDirectories);
            return (files.Length, files.Sum(f => f.Length), files.Length == 0 ? default : files.Max(f => f.LastWriteTime));
        }

        /// Zips the saves folder into the backup folder. Returns null when there is nothing to back up.
        public static string Backup(string saves, string backupDir, string label, bool auto)
        {
            if (saves == null || !Directory.Exists(saves) || !Directory.EnumerateFiles(saves, "*", SearchOption.AllDirectories).Any()) return null;
            Directory.CreateDirectory(backupDir);
            var stem = (auto ? "auto-" : "") + DateTime.Now.ToString("yyyy-MM-dd_HHmmss") + (string.IsNullOrWhiteSpace(label) ? "" : "-" + Clean(label));
            var zip = Path.Combine(backupDir, stem + ".zip");
            for (int n = 2; File.Exists(zip); n++) zip = Path.Combine(backupDir, $"{stem}-{n}.zip");
            var temp = zip + ".tmp";
            using (var z = ZipFile.Open(temp, ZipArchiveMode.Create))
                foreach (var f in Directory.EnumerateFiles(saves, "*", SearchOption.AllDirectories))
                    z.CreateEntryFromFile(f, "saves/" + Path.GetRelativePath(saves, f).Replace('\\', '/'), CompressionLevel.Optimal);
            File.Move(temp, zip);
            if (auto) Prune(backupDir);
            return zip;
        }

        static void Prune(string backupDir)
        {
            foreach (var old in List(backupDir).Where(b => b.Auto).OrderByDescending(b => b.When).Skip(KeepAuto))
                try { File.Delete(old.Path); } catch { }
        }

        public static List<SaveBackup> List(string backupDir)
        {
            if (!Directory.Exists(backupDir)) return new List<SaveBackup>();
            return new DirectoryInfo(backupDir).GetFiles("*.zip")
                .Select(f => new SaveBackup
                {
                    Path = f.FullName, Size = f.Length, When = f.LastWriteTime, Auto = f.Name.StartsWith("auto-"),
                    Name = Path.GetFileNameWithoutExtension(f.Name),
                })
                .OrderByDescending(b => b.When).ToList();
        }

        /// Puts a save zip in place of the saves folder. The zip may have a saves/ top folder or the files at its
        /// root. Unpacked beside the folder first, so a bad zip leaves the current saves as they are.
        public static int Restore(string zip, string saves)
        {
            var staging = saves + ".ember-new";
            if (Directory.Exists(staging)) Directory.Delete(staging, true);
            Directory.CreateDirectory(staging);
            int files = 0;
            try
            {
                var root = Path.GetFullPath(staging) + Path.DirectorySeparatorChar;
                using var z = ZipFile.OpenRead(zip);
                var names = z.Entries.Select(e => e.FullName.Replace('\\', '/')).ToList();
                // The prefix to strip: "saves/" (anywhere in the path), else nothing.
                string Prefix(string n)
                {
                    var i = n.IndexOf("saves/", StringComparison.OrdinalIgnoreCase);
                    return i >= 0 && (i == 0 || n[i - 1] == '/') ? n.Substring(0, i + 6) : null;
                }
                bool hasSaves = names.Any(n => Prefix(n) != null);
                foreach (var e in z.Entries)
                {
                    var n = e.FullName.Replace('\\', '/');
                    string rel;
                    if (hasSaves) { var p = Prefix(n); if (p == null) continue; rel = n.Substring(p.Length); }
                    else rel = n;
                    if (rel.Length == 0) continue;
                    var target = Path.GetFullPath(Path.Combine(staging, rel.Replace('/', Path.DirectorySeparatorChar)));
                    if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Unsafe path in the save zip: " + e.FullName);
                    if (n.EndsWith("/")) { Directory.CreateDirectory(target); continue; }
                    Directory.CreateDirectory(Path.GetDirectoryName(target));
                    e.ExtractToFile(target, true);
                    files++;
                }
                if (files == 0) throw new InvalidDataException("The zip has no save files in it.");
            }
            catch
            {
                try { Directory.Delete(staging, true); } catch { }
                throw;
            }
            if (Directory.Exists(saves)) Directory.Delete(saves, true);
            Directory.Move(staging, saves);
            return files;
        }

        /// Copies a saves folder picked on disk into a zip, so it goes through the same safe Restore.
        public static string ZipFolder(string folder)
        {
            var zip = Path.Combine(Path.GetTempPath(), "ember-import-" + Guid.NewGuid().ToString("N") + ".zip");
            using var z = ZipFile.Open(zip, ZipArchiveMode.Create);
            foreach (var f in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
                z.CreateEntryFromFile(f, "saves/" + Path.GetRelativePath(folder, f).Replace('\\', '/'));
            return zip;
        }

        public static async Task<List<SavePack>> Packs()
        {
            var req = new HttpRequestMessage(HttpMethod.Get, PacksApi);
            req.Headers.Accept.ParseAdd("application/vnd.github+json");
            using var resp = await Net.Http.SendAsync(req);
            resp.EnsureSuccessStatusCode();
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            var list = new List<SavePack>();
            foreach (var e in doc.RootElement.EnumerateArray())
            {
                var name = e.TryGetProperty("name", out var n) ? n.GetString() : null;
                if (name == null || !name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) continue;
                if (!e.TryGetProperty("type", out var t) || t.GetString() != "file") continue;
                // Build the raw URL ourselves: GitHub's download_url leaves a literal '%' in names like "%50 Story".
                var url = $"https://raw.githubusercontent.com/{PacksRepo}/HEAD/saves/{Uri.EscapeDataString(name)}";
                list.Add(new SavePack { Name = Path.GetFileNameWithoutExtension(name), Url = url, Size = e.TryGetProperty("size", out var s) ? s.GetInt64() : 0 });
            }
            return list.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToList();
        }

        public static async Task<string> Download(SavePack pack)
        {
            var file = Path.Combine(Path.GetTempPath(), "ember-savepack-" + Guid.NewGuid().ToString("N") + ".zip");
            using var resp = await Net.Http.GetAsync(pack.Url, HttpCompletionOption.ResponseHeadersRead);
            resp.EnsureSuccessStatusCode();
            await using (var f = File.Create(file)) await resp.Content.CopyToAsync(f);
            return file;
        }

        static string Clean(string s) => Regex.Replace(s, @"[^A-Za-z0-9 \-_%\.]", "").Trim().Replace(' ', '_');
    }

    // ---------------- Mods ----------------

    public class ModFile
    {
        public string Path, Name;
        public bool Enabled;
        public long Size;
        public DateTime Modified;
    }

    public class FeaturedMod
    {
        public string Name, Repo, File, About;
    }

    /// larp loads every .dll/.asi in <version>\mods (and bin\mods, %LOCALAPPDATA%\larp\mods). VIctory-style forks use
    /// %LOCALAPPDATA%\victory\mods. A mod is switched off by renaming it to .disabled, which the loaders skip.
    public static class Mods
    {
        public static readonly FeaturedMod[] Featured =
        {
            new FeaturedMod { Name = "World Smith Trainer VI", Repo = "worldsmithh/WorldSmithTrainerVI", File = "worldsmith.dll", About = "An in-game trainer menu. Installed from its GitHub releases." },
        };

        const string Manifest = "ember-mods.json";

        /// The mods folder the build loads: larp packages' and one-program builds Ember knows have their own
        /// (beside the program); other VIctory-style programs share %LOCALAPPDATA%\victory\mods.
        public static string DirFor(Profile p) => p.Kind == "larp" || ExeEngine.Of(p) != null ? Path.Combine(p.RunnerDir, "mods") : Path.Combine(Saves.VictoryHome, "mods");
        public static string GlobalLarpDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "larp", "mods");

        public static List<ModFile> List(string dir)
        {
            if (!Directory.Exists(dir)) return new List<ModFile>();
            return new DirectoryInfo(dir).GetFiles()
                .Where(f => Regex.IsMatch(f.Name, @"\.(dll|asi)(\.disabled)?$", RegexOptions.IgnoreCase))
                .Where(f => !f.Name.StartsWith(Achievements.DllName, StringComparison.OrdinalIgnoreCase))   // built in: Settings > Achievements
                .Select(f => new ModFile
                {
                    Path = f.FullName, Size = f.Length, Modified = f.LastWriteTime,
                    Enabled = !f.Name.EndsWith(".disabled", StringComparison.OrdinalIgnoreCase),
                    Name = Regex.Replace(f.Name, @"\.disabled$", "", RegexOptions.IgnoreCase),
                })
                .OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase).ToList();
        }

        public static void SetEnabled(ModFile m, bool on)
        {
            if (m.Enabled == on) return;
            var target = on ? Regex.Replace(m.Path, @"\.disabled$", "", RegexOptions.IgnoreCase) : m.Path + ".disabled";
            if (File.Exists(target)) File.Delete(target);
            File.Move(m.Path, target);
        }

        public static string Add(string dir, string source)
        {
            Directory.CreateDirectory(dir);
            var dest = Path.Combine(dir, Path.GetFileName(source));
            File.Copy(source, dest, true);
            return dest;
        }

        public static Dictionary<string, string> Tags(string dir)
        {
            try
            {
                var f = Path.Combine(dir, Manifest);
                return File.Exists(f) ? JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(f)) ?? new Dictionary<string, string>() : new Dictionary<string, string>();
            }
            catch { return new Dictionary<string, string>(); }
        }

        static void SetTag(string dir, string file, string tag)
        {
            var t = Tags(dir);
            if (tag == null) t.Remove(file.ToLowerInvariant()); else t[file.ToLowerInvariant()] = tag;
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, Manifest), JsonSerializer.Serialize(t, new JsonSerializerOptions { WriteIndented = true }));
        }

        /// The newest release of a featured mod that has its file.
        public static async Task<(ReleaseInfo rel, Asset asset)> Latest(FeaturedMod mod, bool force = false)
        {
            var rels = await GitHub.Releases(mod.Repo, force);
            foreach (var r in rels.Where(r => !r.Pre))
            {
                var a = r.Assets.FirstOrDefault(x => string.Equals(x.Name, mod.File, StringComparison.OrdinalIgnoreCase));
                if (a != null) return (r, a);
            }
            return (null, null);
        }

        public static async Task Install(FeaturedMod mod, ReleaseInfo rel, Asset asset, string dir)
        {
            var temp = Path.Combine(Path.GetTempPath(), "ember-mod-" + Guid.NewGuid().ToString("N"));
            using (var resp = await Net.Http.GetAsync(asset.Url, HttpCompletionOption.ResponseHeadersRead))
            {
                resp.EnsureSuccessStatusCode();
                await using var f = File.Create(temp);
                await resp.Content.CopyToAsync(f);
            }
            try
            {
                if (asset.Sha256 != null && Installer.FullSha(temp) != asset.Sha256) throw new InvalidOperationException("The download does not match GitHub's checksum.");
                Directory.CreateDirectory(dir);
                foreach (var old in new[] { mod.File, mod.File + ".disabled" }.Select(n => Path.Combine(dir, n)).Where(File.Exists)) File.Delete(old);
                File.Copy(temp, Path.Combine(dir, mod.File), true);
                SetTag(dir, mod.File, rel.Tag);
            }
            finally { try { File.Delete(temp); } catch { } }
        }

        public static void Remove(FeaturedMod mod, string dir)
        {
            foreach (var f in new[] { mod.File, mod.File + ".disabled" }.Select(n => Path.Combine(dir, n)).Where(File.Exists)) File.Delete(f);
            SetTag(dir, mod.File, null);
        }

        /// A new version of a fork starts with the mods of the version it replaces.
        public static void CarryOver(string fromVersionDir, string toVersionDir)
        {
            var from = Path.Combine(fromVersionDir, "mods");
            if (!Directory.Exists(from)) return;
            var to = Path.Combine(toVersionDir, "mods");
            Directory.CreateDirectory(to);
            foreach (var f in Directory.GetFiles(from))
            {
                var dest = Path.Combine(to, Path.GetFileName(f));
                if (!File.Exists(dest)) File.Copy(f, dest);
            }
        }
    }
}
