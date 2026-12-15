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
        /// Its 55 achievement icons (64×64 PNGs, about 6 KB each). They are built into its DLL, not a release file,
        /// so Ember fetches the same files from his repository at the installed version, for its Achievements tab.
        public static string IconsDir => Path.Combine(Root, "icons");
        static string IconsTagFile => Path.Combine(IconsDir, "version.txt");

        /// Brings the icons to the installed version (only when that changed or some are missing). Quiet on failure:
        /// the tab shows its badges then, and the next start tries again. Returns how many were fetched.
        public static async Task<int> EnsureIcons(IEnumerable<int> ids, CancellationToken ct = default)
        {
            var have = Installed();
            if (have == null) return 0;
            var tag = have.Value.tag;
            var want = ids.Distinct().Where(i => i > 0 && i < 10000).ToList();
            bool current = File.Exists(IconsTagFile) && File.ReadAllText(IconsTagFile).Trim() == tag;
            if (current && want.All(i => File.Exists(Path.Combine(IconsDir, i + ".png")))) return 0;
            var work = Path.Combine(Root, ".download", "icons");
            try
            {
                if (Directory.Exists(work)) Directory.Delete(work, true);
                Directory.CreateDirectory(work);
                int got = 0;
                foreach (var id in want)
                {
                    var url = $"https://raw.githubusercontent.com/{Repo}/{Uri.EscapeDataString(tag)}/bundle/achievements-icons/{id}.png";
                    using var resp = await Net.Http.GetAsync(url, ct);
                    if (resp.StatusCode == System.Net.HttpStatusCode.NotFound) continue;   // that one has no icon
                    resp.EnsureSuccessStatusCode();
                    var bytes = await resp.Content.ReadAsByteArrayAsync(ct);
                    // A PNG, and small: anything else is not used.
                    if (bytes.Length < 8 || bytes.Length > 1 << 20 || bytes[0] != 0x89 || bytes[1] != (byte)'P' || bytes[2] != (byte)'N' || bytes[3] != (byte)'G') continue;
                    await File.WriteAllBytesAsync(Path.Combine(work, id + ".png"), bytes, ct);
                    got++;
                }
                if (got == 0) return 0;   // none at this version (moved, or none yet): keep what was there
                if (Directory.Exists(IconsDir)) Directory.Delete(IconsDir, true);
                Directory.Move(work, IconsDir);
                File.WriteAllText(IconsTagFile, tag);
                return got;
            }
            catch { try { if (Directory.Exists(work)) Directory.Delete(work, true); } catch { } return 0; }
        }

        /// Map photos turned off: the pack goes from Ember (each build's copy at its next Play).
        public static void RemovePhotos()
        {
            try { if (File.Exists(Path.Combine(PakDir, PakName))) File.Delete(Path.Combine(PakDir, PakName)); if (File.Exists(PakShaFile)) File.Delete(PakShaFile); } catch { }
        }

        public static string Pak => File.Exists(Path.Combine(PakDir, PakName)) ? Path.Combine(PakDir, PakName) : null;
        static string PakShaFile => Path.Combine(PakDir, "sha256.txt");

        /// Brings both parts up to the newest release, each only when it changed: the mod's zip (about 20 MB, the DLL
        /// and its licences) by the release's tag, the photo pack by its SHA-256. Every download is checked against
        /// the release's SHA-256 and can resume where it stopped. Returns what happened, or null when nothing was to do.
        /// The photo pack on the newest release when Ember didn't fetch it (map photos not wanted, or not decided yet):
        /// its size in bytes, for the question. Null when there is none, or when it is here.
        public static long? PhotosOffered { get; private set; }
        static string PhotosSizeFile => Path.Combine(Root, "photos-size.txt");

        public static async Task<string> EnsureLatest(IProgress<string> progress, CancellationToken ct = default, bool photos = true)
        {
            if (Busy) return null;
            Busy = true;
            var done = new List<string>();
            try
            {
                List<ReleaseInfo> rels;
                try { rels = await GitHub.Releases(Repo); }
                catch
                {   // GitHub refused (its hourly limit, offline): the question about the photos still shows, from the size kept last time.
                    if (!photos && Pak == null && File.Exists(PhotosSizeFile) && long.TryParse(File.ReadAllText(PhotosSizeFile).Trim(), out long kept)) PhotosOffered = kept;
                    throw;
                }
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

                // 2. The photo pack (map photos, about 650 MB), only when wanted, and only when the release's differs from ours.
                var pakAsset = rel.Assets.FirstOrDefault(IsPak);
                PhotosOffered = pakAsset != null && !photos && Pak == null ? pakAsset.Size : null;
                if (pakAsset != null) try { File.WriteAllText(PhotosSizeFile, pakAsset.Size.ToString()); } catch { }
                if (pakAsset?.Sha256 != null && photos)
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
                    if (!on && File.Exists(oldPak) && (Pak != null && SameFile(oldPak, Pak) || File.Exists(oldPak + ".ember"))) { File.Delete(oldPak); if (File.Exists(oldPak + ".ember")) File.Delete(oldPak + ".ember"); }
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
                if (pak != null && File.Exists(pakTarget) && !File.Exists(pakTarget + ".ember") && SameFile(pakTarget, pak))
                    File.WriteAllText(pakTarget + ".ember", "Placed by Ember: Local Achievements' map photos. Settings > Achievements > Map photos turns them off.");
                else if (pak == null && File.Exists(pakTarget) && File.Exists(pakTarget + ".ember"))
                {   // Map photos turned off: Ember's copy goes (one the player put there has no marker and stays).
                    File.Delete(pakTarget); File.Delete(pakTarget + ".ember");
                }
                LinkHome(dir);
                return null;
            }
            catch (Exception ex) { return "Achievements: could not be set up for this build (" + ex.Message + ")."; }
        }

        const string SettingsFile = "local_achievements.txt", SettingsPart = "[[achievements.ini]]";
        static string SettingsPath => Path.Combine(SharedHome, SettingsFile);

        /// The key that opens the list, as its settings say it ("F7", the mod's default, when they don't).
        public static string OpenKey()
        {
            try
            {
                if (!File.Exists(SettingsPath)) return "F7";
                var v = KeyLine(File.ReadAllLines(SettingsPath)).value;
                return string.IsNullOrWhiteSpace(v) ? "F7" : v.Equals("none", StringComparison.OrdinalIgnoreCase) || v.Equals("off", StringComparison.OrdinalIgnoreCase) ? "off" : v.ToUpperInvariant() == "0X76" ? "F7" : v.ToUpperInvariant() == "0X24" ? "HOME" : v;
            }
            catch { return "F7"; }
        }

        /// Its settings (the [[achievements.ini]] part of local_achievements.txt), name → value; empty before its first start.
        public static Dictionary<string, string> ReadSettings()
        {
            var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                if (!File.Exists(SettingsPath)) return d;
                bool inPart = false;
                foreach (var line in File.ReadAllLines(SettingsPath))
                {
                    var t = line.Trim();
                    if (t.StartsWith("[[")) { if (inPart) break; inPart = t.Equals(SettingsPart, StringComparison.OrdinalIgnoreCase); continue; }
                    if (!inPart || t.Length == 0 || t.StartsWith(";") || t.StartsWith("#")) continue;
                    int eq = t.IndexOf('=');
                    if (eq > 0) d[t.Substring(0, eq).Trim()] = t.Substring(eq + 1).Split(';')[0].Trim();
                }
            }
            catch { }
            return d;
        }

        /// Sets one of its settings, changing only that line (added at the end of the part when it isn't there; the
        /// file made when it doesn't exist yet). The mod reads its settings when the game starts. Null when done.
        public static string WriteSetting(string name, string value)
        {
            try
            {
                Directory.CreateDirectory(SharedHome);
                if (!File.Exists(SettingsPath))
                    File.WriteAllText(SettingsPath, "; Local Achievements: your progress, settings and ticks, kept on this PC only.\r\n; Delete this file to start anew.\r\n\r\n" + SettingsPart + "\r\n", new System.Text.UTF8Encoding(false));
                var text = File.ReadAllText(SettingsPath);
                var nl = text.Contains("\r\n") ? "\r\n" : "\n";
                var lines = text.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None).ToList();
                int part = -1, end = lines.Count, at = -1;
                for (int i = 0; i < lines.Count; i++)
                {
                    var t = lines[i].Trim();
                    if (t.StartsWith("[[")) { if (part >= 0) { end = i; break; } if (t.Equals(SettingsPart, StringComparison.OrdinalIgnoreCase)) part = i; continue; }
                    if (part < 0 || t.StartsWith(";") || t.StartsWith("#")) continue;
                    int eq = t.IndexOf('=');
                    if (eq > 0 && t.Substring(0, eq).Trim().Equals(name, StringComparison.OrdinalIgnoreCase)) at = i;
                }
                var newLine = $"{name} = {value}";
                if (at >= 0) lines[at] = newLine;
                else if (part >= 0) { int ins = end; while (ins > part + 1 && lines[ins - 1].Trim().Length == 0) ins--; lines.Insert(ins, newLine); }
                else { if (lines.Count > 0 && lines[^1].Length > 0) lines.Add(""); lines.Add(SettingsPart); lines.Add(newLine); }
                File.WriteAllText(SettingsPath + ".part", string.Join(nl, lines), new System.Text.UTF8Encoding(false));
                File.Move(SettingsPath + ".part", SettingsPath, true);
                return null;
            }
            catch (Exception ex) { return ex.Message; }
        }

        static readonly HashSet<string> KeyNames = new(StringComparer.OrdinalIgnoreCase)
        {
            "BACKSPACE", "BACK", "TAB", "ENTER", "RETURN", "SHIFT", "LSHIFT", "RSHIFT", "CTRL", "CONTROL", "LCTRL", "RCTRL", "ALT", "MENU", "LALT", "RALT",
            "CAPSLOCK", "CAPS", "ESC", "ESCAPE", "SPACE", "SPACEBAR", "PAGEUP", "PGUP", "PAGEDOWN", "PGDN", "END", "HOME", "LEFT", "UP", "RIGHT", "DOWN",
            "INSERT", "INS", "DELETE", "DEL", "NUM0", "NUM1", "NUM2", "NUM3", "NUM4", "NUM5", "NUM6", "NUM7", "NUM8", "NUM9",
            "F1", "F2", "F3", "F4", "F5", "F6", "F7", "F8", "F9", "F10", "F11", "F12",
            "SEMICOLON", "EQUALS", "PLUS", "COMMA", "MINUS", "PERIOD", "DOT", "SLASH", "GRAVE", "TILDE", "LBRACKET", "BACKSLASH", "RBRACKET", "QUOTE",
        };

        /// Whether the mod understands a key setting: off, or Ctrl/Shift/Alt+ a key it knows by name, a letter or digit,
        /// or a key code from 0x08 up (below that: mouse buttons or nothing).
        public static bool ValidKey(string v, bool allowOff = true)
        {
            v = (v ?? "").Trim();
            if (v.Length == 0) return false;
            if (v.Equals("off", StringComparison.OrdinalIgnoreCase) || v.Equals("none", StringComparison.OrdinalIgnoreCase)) return allowOff;
            var parts = v.Split('+').Select(p => p.Trim()).ToList();
            var key = parts[^1];
            if (parts.Take(parts.Count - 1).Any(m => !new[] { "ctrl", "control", "shift", "alt" }.Contains(m.ToLowerInvariant()))) return false;
            if (key.Length == 1) return char.IsAsciiLetterOrDigit(key[0]);
            if (key.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
                return int.TryParse(key.Substring(2), System.Globalization.NumberStyles.HexNumber, null, out int vk) && vk >= 8 && vk < 255;
            return KeyNames.Contains(key);
        }

        static readonly string[] PadNames = { "LB", "L1", "RB", "R1", "LT", "L2", "RT", "R2", "A", "Cross", "B", "Circle", "X", "Square", "Y", "Triangle",
            "Up", "DpadUp", "Down", "DpadDown", "Left", "DpadLeft", "Right", "DpadRight", "LS", "L3", "RS", "R3", "Start", "Menu", "Options", "Back", "View", "Share", "Create" };

        /// Whether the mod understands a pad_button setting: on, off, or 2-3 buttons it knows held together.
        public static bool ValidPad(string v)
        {
            v = (v ?? "").Trim();
            if (v.Equals("on", StringComparison.OrdinalIgnoreCase) || v.Equals("off", StringComparison.OrdinalIgnoreCase)) return true;
            var parts = v.Split('+').Select(p => p.Trim()).ToList();
            return parts.Count is 2 or 3 && parts.All(p => PadNames.Contains(p, StringComparer.OrdinalIgnoreCase));
        }

        /// A key as the settings spell it, for people: HOME → Home, CTRL+F7 → Ctrl+F7, F7 stays.
        public static string KeyLabel(string k) => string.Join("+", (k ?? "").Split('+').Select(s => s.Trim()).Select(s =>
            s.Length > 1 && !(s[0] == 'F' || s[0] == 'f') || s.Length > 3 ? char.ToUpperInvariant(s[0]) + s.Substring(1).ToLowerInvariant() : s.ToUpperInvariant()));

        /// The key = line of the settings part: its index (-1: none), the part's header (-1: no part), and its value.
        static (int line, int part, string value) KeyLine(string[] lines)
        {
            int part = -1;
            for (int i = 0; i < lines.Length; i++)
            {
                var t = lines[i].Trim();
                if (t.StartsWith("[[")) { if (part >= 0) break; if (t.Equals(SettingsPart, StringComparison.OrdinalIgnoreCase)) part = i; continue; }
                if (part < 0 || t.StartsWith(";") || t.StartsWith("#")) continue;
                int eq = t.IndexOf('=');
                if (eq > 0 && t.Substring(0, eq).Trim().Equals("key", StringComparison.OrdinalIgnoreCase))
                    return (i, part, t.Substring(eq + 1).Split(';')[0].Trim());
            }
            return (-1, part, null);
        }

        /// F7, the mod's default, is first-person view in larp-amd (and frame capture in some builds), so the list
        /// opens and the game takes the key back: it flashes and goes. Ember moves the key to Home once (firstTime);
        /// a key that is no key (0x00-0x07: mouse buttons or nothing) or can't be read is moved every time. A key the
        /// player chose after that, F7 too, stays. Returns a note for the play log, or null.
        public static string FixKey(bool firstTime)
        {
            try
            {
                Directory.CreateDirectory(SharedHome);
                if (!File.Exists(SettingsPath))
                {
                    // Before its first start: the mod fills in every other setting with its defaults.
                    File.WriteAllText(SettingsPath, "; Local Achievements: your progress, settings and ticks, kept on this PC only.\r\n; Delete this file to start anew.\r\n\r\n"
                        + SettingsPart + "\r\n; Set by Ember: F7 is first-person view in some builds. Change it here or on the page's gear.\r\nkey = HOME\r\n", new System.Text.UTF8Encoding(false));
                    return "Achievements: the list opens with Home.";
                }
                var text = File.ReadAllText(SettingsPath);
                var nl = text.Contains("\r\n") ? "\r\n" : "\n";
                var lines = text.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None).ToList();
                var (at, part, v) = KeyLine(lines.ToArray());
                bool f7 = v == null || v.Equals("F7", StringComparison.OrdinalIgnoreCase) || v.Equals("0x76", StringComparison.OrdinalIgnoreCase);
                bool noKey = v != null && (v.Length == 0 || v.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
                    && (!int.TryParse(v.Substring(2), System.Globalization.NumberStyles.HexNumber, null, out int vk) || vk < 8 || vk > 254));
                if (!(noKey || firstTime && f7)) return null;
                if (at >= 0) lines[at] = "key = HOME";
                else if (part >= 0) lines.Insert(part + 1, "key = HOME");
                else { if (lines.Count > 0 && lines[^1].Length > 0) lines.Add(""); lines.Add(SettingsPart); lines.Add("key = HOME"); }
                File.Copy(SettingsPath, SettingsPath + ".before-ember", true);
                File.WriteAllText(SettingsPath, string.Join(nl, lines), new System.Text.UTF8Encoding(false));
                return noKey ? $"Achievements: the open key ({v}) was no key; it is Home now." : "Achievements: the list opens with Home now (F7 is first-person view in some builds).";
            }
            catch (Exception ex) { return "Achievements: the open key was not changed (" + ex.Message + ")."; }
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
