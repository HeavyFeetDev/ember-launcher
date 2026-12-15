using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Ember
{
    /// Local Achievements by Kindeeer (github.com/Kindeeer/local-achievements, GPL-3.0-or-later; bundled with the
    /// author's permission): unlock notices, the list on F7 or the pad's Xbox/PS button, a 100% checklist and a map,
    /// kept on this PC. Ember treats it as part of itself, not as one of your mods:
    /// - one copy is downloaded (about 650 MB: the map's photos are inside the DLL) and kept updated, checked against
    ///   the release's SHA-256;
    /// - at Play it is linked into the build's mods folder (a hard link: no extra disk space), on every build on
    ///   larp's engine, also for "Play without mods";
    /// - each build's mods\Local-interactives\ (the mod's progress, settings and log) is a junction to one shared
    ///   folder, so achievements follow you from build to build.
    public static class Achievements
    {
        public const string Repo = "Kindeeer/local-achievements";
        public const string Author = "Kindeeer";
        public const string Support = "https://ko-fi.com/kindeeer";
        public const string Source = "https://github.com/Kindeeer/local-achievements";
        public const string LicenseUrl = "https://github.com/Kindeeer/local-achievements/blob/main/LICENSE";
        /// His LICENSE as downloaded with the newest version, or null.
        public static string LicenseFile => Installed() is { } h && File.Exists(Path.Combine(Path.GetDirectoryName(h.dll), "LICENSE")) ? Path.Combine(Path.GetDirectoryName(h.dll), "LICENSE") : null;
        public const string DllName = "local_achievements.dll";
        const string Home = "Local-interactives";

        /// Where Ember keeps the downloaded mod: components\local-achievements\<tag>\local_achievements.dll.
        public static string Root => Path.Combine(AppContext.BaseDirectory, "components", "local-achievements");
        /// The one folder every build's mods\Local-interactives points at.
        public static string SharedHome => Path.Combine(AppContext.BaseDirectory, "achievements", Home);

        /// The newest downloaded version (its tag) and its DLL, or null.
        public static (string tag, string dll)? Installed()
        {
            if (!Directory.Exists(Root)) return null;
            var best = Directory.GetDirectories(Root)
                .Select(d => (tag: Path.GetFileName(d), dll: Path.Combine(d, DllName)))
                .Where(x => File.Exists(x.dll))
                .OrderByDescending(x => VersionOf(x.tag)).FirstOrDefault();
            return best.dll == null ? null : best;
        }

        static Version VersionOf(string tag)
        {
            var m = Regex.Match(tag ?? "", @"(\d+)\.(\d+)(?:\.(\d+))?");
            return m.Success ? new Version(int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value), m.Groups[3].Success ? int.Parse(m.Groups[3].Value) : 0) : new Version(0, 0);
        }

        /// Whether a build can load it: builds on larp's engine (LarpCity, larp-amd, VODKA, MiniXS...). VIctory-style
        /// builds are left out: the mod is made and tested for larp's engine.
        public static bool Supports(Profile p) => p != null && (p.Kind == "larp" || ExeEngine.Of(p) == "larp");

        // ---------------- download / update ----------------

        public static string Status { get; private set; }
        public static bool Busy { get; private set; }

        /// The photos of places (3.1.0 and later: a separate download, about 650 MB), kept once in components\
        /// local-achievements\pak\ across updates until the release's pack changes. The mod works without it.
        public const string PakName = "local_achievements.pak";
        static string PakDir => Path.Combine(Root, "pak");
        public static string Pak => File.Exists(Path.Combine(PakDir, PakName)) ? Path.Combine(PakDir, PakName) : null;
        static string PakShaFile => Path.Combine(PakDir, "sha256.txt");

        /// Brings both parts up to the newest release, each only when it changed: the mod's zip (about 20 MB, the DLL
        /// and its licences) by the release's tag, the photo pack by its SHA-256. Every download is checked against
        /// the release's SHA-256 and can resume where it stopped. Returns what happened, or null when nothing was to do.
        public static async Task<string> EnsureLatest(IProgress<string> progress, CancellationToken ct = default)
        {
            if (Busy) return null;
            Busy = true;
            var done = new List<string>();
            try
            {
                var rels = await GitHub.Releases(Repo);
                var rel = rels.FirstOrDefault(r => !r.Pre && r.Assets.Any(IsPackage));
                if (rel == null) return null;
                await GitHub.FillSums(rel);
                Directory.CreateDirectory(Root);
                var work = Path.Combine(Root, ".download");
                Directory.CreateDirectory(work);

                // 1. The mod itself.
                var have = Installed();
                if (have == null || VersionOf(have.Value.tag) < VersionOf(rel.Tag))
                {
                    var asset = rel.Assets.First(IsPackage);
                    var zip = Path.Combine(work, Store.Safe(asset.Name));
                    await Fetch(asset, zip, rel.Tag, progress, ct);
                    Status = "Unpacking"; progress?.Report(Status);
                    var dir = Path.Combine(Root, Store.Safe(rel.Tag));
                    Directory.CreateDirectory(dir);
                    using (var z = ZipFile.OpenRead(zip))
                    {
                        var entry = z.Entries.FirstOrDefault(e => e.Name.Equals(DllName, StringComparison.OrdinalIgnoreCase))
                            ?? throw new InvalidOperationException($"The download has no {DllName}.");
                        entry.ExtractToFile(Path.Combine(dir, DllName), true);
                        // Its licences travel with it (GPL-3.0-or-later; libopus BSD).
                        foreach (var lic in z.Entries.Where(e => Regex.IsMatch(e.Name, @"^(LICENSE.*|README\.md)$", RegexOptions.IgnoreCase)))
                            lic.ExtractToFile(Path.Combine(dir, lic.Name), true);
                        // A pack inside the zip (a release that bundles it) is kept as the pack.
                        var inZip = z.Entries.FirstOrDefault(e => e.Name.Equals(PakName, StringComparison.OrdinalIgnoreCase));
                        if (inZip != null && !rel.Assets.Any(IsPak))
                        {
                            Directory.CreateDirectory(PakDir);
                            inZip.ExtractToFile(Path.Combine(PakDir, PakName), true);
                            File.WriteAllText(PakShaFile, Installer.FullSha(Path.Combine(PakDir, PakName)));
                        }
                    }
                    File.Delete(zip);
                    foreach (var old in Directory.GetDirectories(Root).Where(d => !string.Equals(d, dir, StringComparison.OrdinalIgnoreCase)
                                                                                && !string.Equals(d, PakDir, StringComparison.OrdinalIgnoreCase)
                                                                                && !Path.GetFileName(d).StartsWith(".")))
                        try { Directory.Delete(old, true); } catch { }   // in use by a running game: removed next time
                    done.Add(have == null ? $"Achievements {rel.Tag} installed" : $"Achievements updated to {rel.Tag}");
                }

                // 2. The photo pack, only when the release's differs from ours.
                var pakAsset = rel.Assets.FirstOrDefault(IsPak);
                if (pakAsset?.Sha256 != null)
                {
                    var ours = File.Exists(PakShaFile) && Pak != null ? File.ReadAllText(PakShaFile).Trim() : null;
                    if (!string.Equals(ours, pakAsset.Sha256, StringComparison.OrdinalIgnoreCase))
                    {
                        var part = Path.Combine(work, PakName);
                        await Fetch(pakAsset, part, "the map photos", progress, ct);
                        Directory.CreateDirectory(PakDir);
                        var target = Path.Combine(PakDir, PakName);
                        // A build that is running holds the old pack: it is replaced at the next check then.
                        if (File.Exists(target)) File.Delete(target);
                        File.Move(part, target);
                        File.WriteAllText(PakShaFile, pakAsset.Sha256);
                        done.Add(ours == null ? "map photos added" : "map photos updated");
                    }
                }
                Status = null;
                return done.Count == 0 ? null : string.Join(", ", done);
            }
            catch (Exception ex) { Status = null; throw new InvalidOperationException("Achievements: " + ex.Message, ex); }
            finally { Busy = false; }
        }

        static bool IsPackage(Asset a) => Regex.IsMatch(a.Name ?? "", @"^local-achievements.*\.zip$", RegexOptions.IgnoreCase);
        static bool IsPak(Asset a) => string.Equals(a.Name, PakName, StringComparison.OrdinalIgnoreCase);

        /// Downloads `asset` to `file`, resuming a partial file left by an earlier try (HTTP Range), then checks the
        /// release's SHA-256: a file that does not match is deleted and nothing is installed.
        static async Task Fetch(Asset asset, string file, string label, IProgress<string> progress, CancellationToken ct)
        {
            if (asset.Sha256 == null) throw new InvalidOperationException($"The release gives no SHA-256 for {asset.Name}; nothing was installed.");
            var part = file + ".part";
            if (File.Exists(file) && string.Equals(Installer.FullSha(file), asset.Sha256, StringComparison.OrdinalIgnoreCase)) return;
            long from = File.Exists(part) ? new FileInfo(part).Length : 0;
            if (asset.Size > 0 && from >= asset.Size) { File.Delete(part); from = 0; }
            var req = new HttpRequestMessage(HttpMethod.Get, asset.Url);
            if (from > 0) req.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(from, null);
            using (var resp = await Net.Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct))
            {
                resp.EnsureSuccessStatusCode();
                bool resumed = from > 0 && resp.StatusCode == System.Net.HttpStatusCode.PartialContent;
                if (!resumed) from = 0;
                var total = asset.Size > 0 ? asset.Size : from + (resp.Content.Headers.ContentLength ?? 0);
                using var src = await resp.Content.ReadAsStreamAsync(ct);
                using var dst = new FileStream(part, resumed ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16);
                var buf = new byte[1 << 16]; long got = from; int n; var last = DateTime.MinValue;
                while ((n = await src.ReadAsync(buf, ct)) > 0)
                {
                    await dst.WriteAsync(buf.AsMemory(0, n), ct);
                    got += n;
                    if (DateTime.Now - last > TimeSpan.FromMilliseconds(500))
                    {
                        last = DateTime.Now;
                        Status = $"Downloading {label}  ·  {got / 1048576.0:0} / {total / 1048576.0:0} MB" + (resumed ? " (resumed)" : "");
                        progress?.Report(Status);
                    }
                }
            }
            Status = "Checking the download's SHA-256"; progress?.Report(Status);
            if (!string.Equals(Installer.FullSha(part), asset.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                File.Delete(part);
                throw new InvalidOperationException($"{asset.Name} does not match the release's SHA-256; nothing was installed.");
            }
            if (File.Exists(file)) File.Delete(file);
            File.Move(part, file);
        }

        // ---------------- placing it in a build ----------------

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool CreateHardLink(string lpFileName, string lpExistingFileName, IntPtr lpSecurityAttributes);

        /// Before Play: links the mod into the build's mods folder and its Local-interactives to the shared one, or,
        /// with achievements off, takes Ember's copy out again. Never touches a local_achievements.dll the user put
        /// there themselves (one that is not a link to Ember's). Returns a note for the play log, or null.
        public static string Prepare(Profile p, bool on)
        {
            if (!Supports(p)) return null;
            var dir = Mods.DirFor(p);
            var target = Path.Combine(dir, DllName);
            var have = Installed();
            try
            {
                if (!on || have == null)
                {
                    if (File.Exists(target) && have != null && SameFile(target, have.Value.dll)) { File.Delete(target); if (File.Exists(target + ".ember")) File.Delete(target + ".ember"); }
                    else if (File.Exists(target) && File.Exists(target + ".ember")) { File.Delete(target); File.Delete(target + ".ember"); }
                    var oldPak = Path.Combine(dir, PakName);
                    if (!on && File.Exists(oldPak) && Pak != null && SameFile(oldPak, Pak)) File.Delete(oldPak);
                    var oldLic = Path.Combine(dir, "local_achievements.LICENSE.txt");
                    if (!on && File.Exists(oldLic) && !File.Exists(target)) File.Delete(oldLic);
                    return on ? "Achievements: still downloading, so this run starts without them." : null;
                }
                Directory.CreateDirectory(dir);
                if (File.Exists(target) && !File.Exists(target + ".ember") && !SameFile(target, have.Value.dll))
                    return "Achievements: this build has its own local_achievements.dll in its mods folder; Ember leaves it as it is.";
                if (!File.Exists(target) || !SameFile(target, have.Value.dll))
                {
                    if (File.Exists(target)) File.Delete(target);
                    if (!CreateHardLink(target, have.Value.dll, IntPtr.Zero)) File.Copy(have.Value.dll, target, true);
                    File.WriteAllText(target + ".ember", "Placed by Ember: Local Achievements by Kindeeer. Settings > Achievements turns it off.");
                }
                // Its licence travels with it (GPL-3.0-or-later; the author asks for it to be shipped with the mod).
                var lic = Path.Combine(Path.GetDirectoryName(have.Value.dll), "LICENSE");
                var licTarget = Path.Combine(dir, "local_achievements.LICENSE.txt");
                if (File.Exists(lic) && (!File.Exists(licTarget) || new FileInfo(licTarget).Length != new FileInfo(lic).Length)) File.Copy(lic, licTarget, true);
                // The map photos beside it, when downloaded (the mod works without them).
                var pak = Pak; var pakTarget = Path.Combine(dir, PakName);
                if (pak != null && (!File.Exists(pakTarget) || !SameFile(pakTarget, pak)))
                {
                    if (File.Exists(pakTarget)) File.Delete(pakTarget);
                    if (!CreateHardLink(pakTarget, pak, IntPtr.Zero)) File.Copy(pak, pakTarget, true);
                }
                LinkHome(dir);
                return null;
            }
            catch (Exception ex) { return "Achievements: could not be set up for this build (" + ex.Message + ")."; }
        }

        /// mods\Local-interactives → the shared folder. A real folder there (progress from before) is merged in
        /// first: files the shared folder lacks move over; the rest is kept aside as Local-interactives.before-ember.
        static void LinkHome(string modsDir)
        {
            Directory.CreateDirectory(SharedHome);
            var link = Path.Combine(modsDir, Home);
            var info = new DirectoryInfo(link);
            if (info.Exists && info.Attributes.HasFlag(FileAttributes.ReparsePoint)) return;
            if (info.Exists)
            {
                foreach (var f in Directory.GetFiles(link))
                {
                    var to = Path.Combine(SharedHome, Path.GetFileName(f));
                    if (!File.Exists(to)) File.Move(f, to);
                }
                if (Directory.EnumerateFileSystemEntries(link).Any())
                {
                    var aside = link + ".before-ember";
                    if (Directory.Exists(aside)) aside += "-" + DateTime.Now.ToString("yyyyMMddHHmmss");
                    Directory.Move(link, aside);
                }
                else Directory.Delete(link);
            }
            var psi = new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{SharedHome}\"") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            using var pr = System.Diagnostics.Process.Start(psi);
            pr.WaitForExit(10000);
        }

        /// Same file on disk (a hard link of it), else same size and SHA-256.
        static bool SameFile(string a, string b)
        {
            try
            {
                var fa = new FileInfo(a); var fb = new FileInfo(b);
                if (!fa.Exists || !fb.Exists || fa.Length != fb.Length) return false;
                if (FileId(a) is ulong ia && FileId(b) is ulong ib && ia == ib) return true;
                return string.Equals(Installer.FullSha(a), Installer.FullSha(b), StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        [StructLayout(LayoutKind.Sequential)]
        struct ByHandleInfo { public uint Attr; public long C, A, W; public uint Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow; }
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GetFileInformationByHandle(Microsoft.Win32.SafeHandles.SafeFileHandle h, out ByHandleInfo info);

        static ulong? FileId(string path)
        {
            try
            {
                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                return GetFileInformationByHandle(fs.SafeFileHandle, out var i) ? ((ulong)i.Volume << 48) ^ ((ulong)i.IndexHigh << 32 | i.IndexLow) : null;
            }
            catch { return null; }
        }

        // ---------------- "Play without mods" ----------------

        /// For a run without mods while achievements stay on: the build's own mods (and larp's shared mods folder)
        /// are set aside as .ember-off for this run instead of LARP_NO_MODS, which would stop achievements too.
        /// Put back by ResumeMods after the game closes, or at Ember's next start.
        public static List<string> PauseMods(Profile p)
        {
            var paused = new List<string>();
            foreach (var dir in new[] { Mods.DirFor(p), Mods.GlobalLarpDir }.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (!Directory.Exists(dir)) continue;
                foreach (var f in Directory.GetFiles(dir).Where(f => Regex.IsMatch(Path.GetFileName(f), @"\.(dll|asi)$", RegexOptions.IgnoreCase)
                                                                      && !Path.GetFileName(f).Equals(DllName, StringComparison.OrdinalIgnoreCase)))
                    try { File.Move(f, f + ".ember-off"); paused.Add(f); } catch { }
            }
            return paused;
        }

        public static void ResumeMods(IEnumerable<string> dirs)
        {
            foreach (var dir in dirs.Where(Directory.Exists).Distinct(StringComparer.OrdinalIgnoreCase))
                foreach (var off in Directory.GetFiles(dir, "*.ember-off"))
                {
                    var orig = off.Substring(0, off.Length - ".ember-off".Length);
                    try { if (!File.Exists(orig)) File.Move(off, orig); } catch { }
                }
        }
    }
}
