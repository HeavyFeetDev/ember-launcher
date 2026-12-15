using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Ember
{
    /// One thing the launcher can start: a larp runner folder (bin\larp*.exe beside it) or any program.
    public class Profile
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string Name { get; set; } = "New profile";
        public string Kind { get; set; } = "larp";       // larp | custom
        public string RunnerDir { get; set; } = "";       // larp: the folder that holds bin\ and options.ini
        public string Exe { get; set; } = "";             // larp: which build in bin\; custom: the program
        public string Console { get; set; } = "x";        // x | s
        public bool Intro { get; set; }
        public string ExtraEnv { get; set; } = "";        // KEY=VALUE lines, applied last
        public string ExtraArgs { get; set; } = "";
        public string WorkDir { get; set; } = "";         // custom only
        public string Accent { get; set; } = "#FF2E63";
        public string ForkId { get; set; }                // the GitHub repo of an installed version
        public string Tag { get; set; }
        public Dictionary<string, string> ExeOptions { get; set; } = new Dictionary<string, string>();   // one-program builds: Runner tab

        public string Subtitle =>
            Kind == "larp"
                ? $"larp · Series {Console.ToUpperInvariant()} · {System.IO.Path.GetFileName(Exe)}"
                : $"program · {System.IO.Path.GetFileName(Exe)}";
    }

    public class AppConfig
    {
        public List<Profile> Profiles { get; set; } = new List<Profile>();
        public string SelectedId { get; set; }
        public string GameDir { get; set; } = "";
        public Dictionary<string, bool> ForkAuto { get; set; } = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        public int Schema { get; set; }
        public bool DiscordEnabled { get; set; } = true;
        public bool SelfAutoUpdate { get; set; } = true;
        public bool AutoBackupSaves { get; set; } = true;
        public string Backdrop { get; set; } = "acrylic";   // acrylic | mica | image | off
        public string BackdropImage { get; set; }             // with "image": the player's picture (null: Ember's smoke)
        public bool FireEffect { get; set; } = true;
        public List<SessionRec> Sessions { get; set; } = new List<SessionRec>();
        public bool TrayIcon { get; set; } = false;          // off: closing the window quits Ember
        public CrashRec LastCrash { get; set; }
        public Dictionary<string, List<GfxPreset>> Presets { get; set; } = new Dictionary<string, List<GfxPreset>>(StringComparer.OrdinalIgnoreCase);
        public List<string> SeenBuilds { get; set; } = new List<string>();   // PortWatch repos already shown (lower case)
        public List<string> SeenNotes { get; set; } = new List<string>();    // "owner/repo@tag" release notes already read
        public string ScreenshotKey { get; set; } = "F12";                   // F12 | Ctrl+F12 | F11 | off
        public string WhilePlaying { get; set; } = "keep";                   // keep | minimize | minibar
        public bool Sounds { get; set; } = false;
        public string Motion { get; set; } = "auto";                         // auto | full | reduced
        public string LastPlayedId { get; set; }
        public bool Gamepad { get; set; } = true;
        public bool Welcomed { get; set; }                                   // the first-start welcome was shown                            // Xbox controller navigation
        public bool Music { get; set; } = false;                             // launcher music (built-in loop)
        public int MusicVolume { get; set; } = 40;
        public string GpuMode { get; set; } = "auto";
        public bool AchievementsKeyMoved { get; set; }                                 // the open key moved from F7 to Home once (Achievements.FixKey)
        public string AchievementPhotos { get; set; } = "ask";                       // the map photo pack (~650 MB): ask, on or off
        public bool AchievementsOn { get; set; } = true;                      // Local Achievements by Kindeeer, built in (Settings > Achievements)                         // auto | amd | nvidia: whose builds Discover shows and installs                           // percent                             // the build Play was last pressed for

        /// Builds in the order they were last started (the one just started first, even before its session is recorded).
        public List<Profile> RecentProfiles() => Profiles
            .OrderByDescending(p => p.Id == LastPlayedId)
            .ThenByDescending(p => Sessions.Where(s => s.ProfileId == p.Id).Select(s => s.Start).DefaultIfEmpty(DateTime.MinValue).Max())
            .ToList();
        public string DiscordAppId { get; set; } = "";

        public bool AutoFor(string repo) => repo != null && (!ForkAuto.TryGetValue(repo, out var on) || on);

        /// One profile per installed version (made or dropped as installs come and go); program profiles stay.
        public void SyncInstalls()
        {
            if (Schema < 2)
            {
                // Ember 2 only runs what it installed itself: the old runner profiles go (their files stay).
                Profiles.RemoveAll(p => p.Kind == "larp" && !p.RunnerDir.StartsWith(Store.Root, StringComparison.OrdinalIgnoreCase));
                Schema = 2;
            }
            var installs = Store.Installed();
            Profiles.RemoveAll(p => (p.Kind == "larp" || p.Kind == "exe") && !installs.Any(r => string.Equals(r.Dir, p.RunnerDir, StringComparison.OrdinalIgnoreCase)));
            string[] accents = { "#FF2E63", "#FF8A2B", "#B84DFF", "#2EC5FF", "#3DDC97", "#FFD23F" };
            foreach (var r in installs)
            {
                var p = Profiles.FirstOrDefault(x => string.Equals(x.RunnerDir, r.Dir, StringComparison.OrdinalIgnoreCase));
                if (p != null) continue;
                var forkIndex = installs.Select(x => x.Repo.ToLowerInvariant()).Distinct().ToList().IndexOf(r.Repo.ToLowerInvariant());
                Profiles.Add(new Profile
                {
                    Kind = r.Kind, ForkId = r.Repo, Tag = r.Tag, RunnerDir = r.Dir, Exe = r.ExePath, Name = r.Tag,
                    ExtraArgs = r.Kind == "exe" ? r.LaunchArgs : "",
                    Accent = accents[Math.Max(0, forkIndex) % accents.Length],
                });
            }
        }

        static string FilePath => System.IO.Path.Combine(AppContext.BaseDirectory, "scarlet.json");
        static readonly JsonSerializerOptions Json = new JsonSerializerOptions { WriteIndented = true };

        public static AppConfig Load()
        {
            try
            {
                if (File.Exists(FilePath))
                    return JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(FilePath)) ?? new AppConfig();
            }
            catch { }
            return new AppConfig();
        }

        public void Save()
        {
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(this, Json));
            File.Move(tmp, FilePath, true);
        }
    }

    /// One play session, for "Continue playing" and the stats.
    public class SessionRec
    {
        public string ProfileId { get; set; }
        public string ForkId { get; set; }
        public string Tag { get; set; }
        public string Build { get; set; }
        public DateTime Start { get; set; }
        public double Seconds { get; set; }
        public int ExitCode { get; set; }
        public double AvgFps { get; set; }      // in the world, from the log (0: not recorded)
        public double LowFps { get; set; }      // 5th percentile of the 5-second readings
        public string Flags { get; set; }       // what the run was set to: upscaler mode, fast paths, HDR, Series S
        public double PrepMs { get; set; }      // median CPU time preparing a frame, in the world (0: not recorded)
        public double Draws { get; set; }       // median draws per frame, in the world
        public double OnePctFps { get; set; }   // 1% low: from the median of the 99th-percentile frame times
        public int Hitches { get; set; }        // 5-second windows whose longest frame took over 100 ms
    }

    public class IniEntry
    {
        public string Key, Value, Section, Title, Description;
        public List<string> Values = new List<string>();
        public bool FreeForm => Values.Count == 0;
    }

    /// An ini file edited in place: comments, order and line endings stay as they are.
    public class IniDoc
    {
        public string FilePath { get; private set; }
        List<string> lines = new List<string>();
        string nl = "\r\n";
        public List<IniEntry> Entries { get; } = new List<IniEntry>();

        static readonly Regex KeyLine = new Regex(@"^\s*([A-Za-z0-9_\.]+)\s*=\s*(.*?)\s*$");
        static readonly Regex ValuesRx = new Regex(@"Values:\s*(.*?)\.(\s|$)");

        public static IniDoc Load(string path)
        {
            var d = new IniDoc { FilePath = path };
            if (!File.Exists(path)) return d;
            var text = File.ReadAllText(path);
            d.nl = text.Contains("\r\n") ? "\r\n" : "\n";
            d.lines = text.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None).ToList();
            if (d.lines.Count > 0 && d.lines[^1] == "") d.lines.RemoveAt(d.lines.Count - 1);
            d.Parse();
            return d;
        }

        void Parse()
        {
            Entries.Clear();
            string section = "";
            var comments = new List<string>();
            foreach (var raw in lines)
            {
                var t = raw.Trim();
                if (t.Length == 0) { comments.Clear(); continue; }
                if (t.StartsWith("[") && t.EndsWith("]")) { section = t.Trim('[', ']'); comments.Clear(); continue; }
                if (t.StartsWith(";") || t.StartsWith("#")) { comments.Add(t.TrimStart(';', '#').Trim()); continue; }
                var m = KeyLine.Match(raw);
                if (!m.Success) { comments.Clear(); continue; }
                var e = new IniEntry { Key = m.Groups[1].Value, Value = StripComment(m.Groups[2].Value), Section = section };
                var desc = comments.Where(c => !c.StartsWith("Values:")).ToList();
                var values = comments.FirstOrDefault(c => c.StartsWith("Values:"));
                if (values != null)
                {
                    var vm = ValuesRx.Match(values + " ");
                    if (vm.Success)
                    {
                        var list = vm.Groups[1].Value.Split(',').Select(s => s.Trim()).Where(s => s.Length > 0).ToList();
                        if (list.All(s => s.Length <= 24)) e.Values = list;
                    }
                }
                var first = desc.FirstOrDefault() ?? "";
                var dot = first.IndexOf(". ", StringComparison.Ordinal);
                if (dot > 0 && dot < 48) { e.Title = first.Substring(0, dot); e.Description = first.Substring(dot + 2) + (desc.Count > 1 ? " " + string.Join(" ", desc.Skip(1)) : ""); }
                else { e.Title = Pretty(e.Key); e.Description = string.Join(" ", desc); }
                Entries.Add(e);
                comments.Clear();
            }
        }

        static string StripComment(string v)
        {
            var i = v.IndexOf(';');
            return (i >= 0 ? v.Substring(0, i) : v).Trim();
        }

        public static string Pretty(string key)
        {
            var upper = new HashSet<string> { "hdr", "fsr", "fg", "taa", "cpu", "gpu", "amd", "xess", "dlss", "fps", "ui", "hud", "lod", "ao", "ssr", "rt" };
            var words = key.Split('_', StringSplitOptions.RemoveEmptyEntries)
                .Select((w, i) => upper.Contains(w) ? w.ToUpperInvariant() : i == 0 ? char.ToUpperInvariant(w[0]) + w.Substring(1) : w);
            return string.Join(" ", words);
        }

        public string Get(string key, string def = null) =>
            Entries.FirstOrDefault(e => e.Key.Equals(key, StringComparison.OrdinalIgnoreCase))?.Value ?? def;

        public void Set(string key, string value)
        {
            for (int i = 0; i < lines.Count; i++)
            {
                var m = KeyLine.Match(lines[i]);
                if (m.Success && !lines[i].TrimStart().StartsWith(";") && m.Groups[1].Value.Equals(key, StringComparison.OrdinalIgnoreCase))
                {
                    var indent = lines[i].Substring(0, lines[i].Length - lines[i].TrimStart().Length);
                    lines[i] = $"{indent}{m.Groups[1].Value} = {value}";
                    Save();
                    return;
                }
            }
            lines.Add($"{key} = {value}");
            Save();
        }

        void Save()
        {
            if (File.Exists(FilePath))
            {
                var bak = FilePath + ".scarlet-bak";
                if (!File.Exists(bak)) File.Copy(FilePath, bak);
            }
            File.WriteAllText(FilePath, string.Join(nl, lines) + nl, new UTF8Encoding(false));
            Parse();
        }
    }

    /// Where a larp runner keeps its pieces. AmericasLauncher's copy keeps cache\ and data\ beside bin\;
    /// XSEmu's keeps them one folder up from app\.
    public class RunnerPaths
    {
        public string Here, Bin, OptionsIni, GameDirFile, Root, CacheDir, DataDir, Logs, LaunchPs1;

        public static RunnerPaths For(string here)
        {
            var p = new RunnerPaths { Here = here };
            p.Bin = System.IO.Path.Combine(here, "bin");
            p.OptionsIni = System.IO.Path.Combine(here, "options.ini");
            p.GameDirFile = System.IO.Path.Combine(here, "game-dir.txt");
            p.LaunchPs1 = System.IO.Path.Combine(p.Bin, "launch.ps1");
            var parent = Directory.GetParent(here)?.FullName ?? here;
            bool hereHas = Directory.Exists(System.IO.Path.Combine(here, "cache")) || Directory.Exists(System.IO.Path.Combine(here, "data"));
            bool parentHas = Directory.Exists(System.IO.Path.Combine(parent, "cache")) || Directory.Exists(System.IO.Path.Combine(parent, "data"));
            p.Root = !hereHas && parentHas ? parent : here;
            p.CacheDir = System.IO.Path.Combine(p.Root, "cache");
            p.DataDir = System.IO.Path.Combine(p.Root, "data");
            p.Logs = System.IO.Path.Combine(p.Root, "logs");
            return p;
        }

        public string SettingsIni
        {
            get
            {
                var preferred = System.IO.Path.Combine(DataDir, "7952987A", "settings.ini");
                if (File.Exists(preferred)) return preferred;
                if (!Directory.Exists(DataDir)) return preferred;
                return Directory.GetDirectories(DataDir).Select(d => System.IO.Path.Combine(d, "settings.ini")).FirstOrDefault(File.Exists) ?? preferred;
            }
        }

        public string GameDir
        {
            get
            {
                try { return File.Exists(GameDirFile) ? File.ReadLines(GameDirFile).FirstOrDefault()?.Trim().TrimStart('﻿') ?? "" : ""; }
                catch { return ""; }
            }
            set => File.WriteAllText(GameDirFile, value + "\r\n", new UTF8Encoding(false));
        }

        /// The options this runner's own launch.ps1 knows, with their defaults: only these may go in options.ini,
        /// or the runner's own launcher stops with "not an option".
        public Dictionary<string, string> OptionDefaults()
        {
            var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                var text = File.ReadAllText(LaunchPs1);
                var m = Regex.Match(text, @"\$opt\s*=\s*@\{(.*?)\}", RegexOptions.Singleline);
                if (m.Success)
                    foreach (Match kv in Regex.Matches(m.Groups[1].Value, @"(\w+)\s*=\s*'([^']*)'"))
                        d[kv.Groups[1].Value] = kv.Groups[2].Value;
            }
            catch { }
            return d;
        }

        public Dictionary<string, string> ReadOptions()
        {
            var opt = OptionDefaults();
            if (File.Exists(OptionsIni))
                foreach (var line in File.ReadAllLines(OptionsIni))
                {
                    var t = Regex.Replace(line, "[;#].*$", "").Trim();
                    var i = t.IndexOf('=');
                    if (i <= 0) continue;
                    opt[t.Substring(0, i).Trim().ToLowerInvariant()] = t.Substring(i + 1).Trim().ToLowerInvariant();
                }
            return opt;
        }
    }

    public class BuildInfo
    {
        public string Path, Name, Version, Hash;
        public long Size;
        public DateTime Modified;

        static readonly Dictionary<string, BuildInfo> cache = new Dictionary<string, BuildInfo>();
        static readonly Dictionary<string, bool> hdrOut = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

        /// Whether a larp build shows HDR correctly with frame generation: it makes the HDR10 plane the base and lays
        /// the generated frames over it. Builds without that (the official amd-4.6.1 larp.exe) show a black screen.
        public static bool HdrOutput(string exe)
        {
            try
            {
                var fi = new FileInfo(exe);
                var key = $"{exe}|{fi.Length}|{fi.LastWriteTimeUtc.Ticks}";
                lock (hdrOut) if (hdrOut.TryGetValue(key, out var hit)) return hit;
                var t = Encoding.Latin1.GetString(File.ReadAllBytes(exe));
                bool ok = t.Contains("the plane in the HDR10 colour space is the base");
                lock (hdrOut) hdrOut[key] = ok;
                return ok;
            }
            catch { return true; }
        }
        static readonly Regex VersionRx = new Regex(@"amd-\d+\.\d+(?:\.\d+)?(?:-[a-z0-9]+)*", RegexOptions.Compiled);

        /// What to call a build: the version string inside the exe when it has one ("amd-4.6.1"), else the tag the
        /// official build was installed from ("v1.3.1-amd-rc.4"), else a custom build's name from its file
        /// ("larp.cpu-pack.exe" is "cpu-pack").
        public static string Label(string exe, string runnerDir)
        {
            var v = Read(exe).Version;
            if (v != "unknown build") return v;
            var rec = string.IsNullOrEmpty(runnerDir) ? null : InstallRecord.Load(runnerDir);
            if (rec != null && !string.IsNullOrEmpty(rec.Tag) && string.Equals(rec.ExePath, exe, StringComparison.OrdinalIgnoreCase)) return rec.Tag;
            var n = System.IO.Path.GetFileNameWithoutExtension(exe) ?? "";
            if (n.StartsWith("larp.", StringComparison.OrdinalIgnoreCase)) n = n.Substring(5);
            return n.Length > 0 && !n.Equals("larp", StringComparison.OrdinalIgnoreCase) ? n : rec?.Tag ?? "custom build";
        }

        public static BuildInfo Read(string path)
        {
            var fi = new FileInfo(path);
            var key = $"{path}|{fi.Length}|{fi.LastWriteTimeUtc.Ticks}";
            lock (cache) if (cache.TryGetValue(key, out var hit)) return hit;
            var b = new BuildInfo { Path = path, Name = fi.Name, Size = fi.Length, Modified = fi.LastWriteTime, Version = "unknown build" };
            try
            {
                var bytes = File.ReadAllBytes(path);
                var text = Encoding.Latin1.GetString(bytes);
                // Rust packs strings with no separator, so one copy may run into the next string ("…-hdrperf");
                // the version itself is the spelling that occurs most often.
                var best = VersionRx.Matches(text).Select(m => m.Value).GroupBy(v => v)
                    .OrderByDescending(g => g.Count()).ThenByDescending(g => g.Key.Length).Select(g => g.Key).FirstOrDefault();
                if (best != null) b.Version = best;
                using var sha = System.Security.Cryptography.SHA256.Create();
                b.Hash = Convert.ToHexString(sha.ComputeHash(bytes)).Substring(0, 8);
            }
            catch { }
            lock (cache) cache[key] = b;
            return b;
        }
    }

    /// cache\builds\<build>\ per larp*.exe (its shaders and pipelines), with cache\dstorage and cache\images shared
    /// through directory junctions, since the game's streamed data does not depend on the build.
    public static class BuildCache
    {
        static readonly string[] Shared = { "dstorage", "images" };

        public static string Key(string exe) => (BuildInfo.Read(exe).Hash ?? "unknown").ToLowerInvariant();
        public static string DirFor(RunnerPaths p, string exe) => System.IO.Path.Combine(p.CacheDir, "builds", Key(exe));

        /// Whether this build has made its shaders and pipelines before (so it starts without a long build).
        public static bool Ready(RunnerPaths p, string exe)
        {
            var d = DirFor(p, exe);
            return Directory.Exists(System.IO.Path.Combine(d, "pipelines")) && Directory.EnumerateFileSystemEntries(System.IO.Path.Combine(d, "pipelines")).Any();
        }

        public static string Prepare(RunnerPaths p, string exe, List<string> notes)
        {
            var root = p.CacheDir;
            Directory.CreateDirectory(root);
            Migrate(p);
            var dir = DirFor(p, exe);
            if (!Ready(p, exe)) notes?.Add($"First start of {System.IO.Path.GetFileName(exe)}: it builds its own shaders and pipelines once (the screen can stay dark for a while).");
            Directory.CreateDirectory(dir);
            foreach (var name in Shared)
            {
                var target = System.IO.Path.Combine(root, name);
                Directory.CreateDirectory(target);
                var link = System.IO.Path.Combine(dir, name);
                if (!Directory.Exists(link) && !Junction(link, target)) Directory.CreateDirectory(link);
            }
            File.WriteAllText(System.IO.Path.Combine(dir, "build.txt"), $"{System.IO.Path.GetFileName(exe)} {BuildInfo.Read(exe).Version}");
            return dir;
        }

        /// The old layout kept one shader/pipeline cache for the whole fork: it belongs to the build that ran last
        /// (the first line of logs\play.log names it), so it moves to that build's folder.
        static void Migrate(RunnerPaths p)
        {
            var root = p.CacheDir;
            var legacy = Directory.GetFileSystemEntries(root)
                .Where(e => !Shared.Contains(System.IO.Path.GetFileName(e), StringComparer.OrdinalIgnoreCase)
                            && !System.IO.Path.GetFileName(e).Equals("builds", StringComparison.OrdinalIgnoreCase)
                            && !System.IO.Path.GetFileName(e).Contains("-bak", StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (legacy.Count == 0) return;
            string owner = null;
            try
            {
                var first = File.ReadLines(System.IO.Path.Combine(p.Logs, "play.log")).FirstOrDefault() ?? "";
                var m = Regex.Match(first, @"^scarlet: (.+?\.exe) run ");
                if (m.Success && File.Exists(m.Groups[1].Value)) owner = m.Groups[1].Value;
            }
            catch { }
            var dest = owner != null ? DirFor(p, owner) : System.IO.Path.Combine(root, "builds", "unknown");
            Directory.CreateDirectory(dest);
            foreach (var e in legacy)
            {
                var to = System.IO.Path.Combine(dest, System.IO.Path.GetFileName(e));
                if (Directory.Exists(to) || File.Exists(to)) continue;
                if (Directory.Exists(e)) Directory.Move(e, to); else File.Move(e, to);
            }
        }

        static bool Junction(string link, string target)
        {
            try
            {
                var psi = new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
                using var pr = Process.Start(psi);
                pr.WaitForExit(10000);
                return pr.ExitCode == 0 && Directory.Exists(link);
            }
            catch { return false; }
        }
    }

    public static class Launch
    {
        /// The environment and command line larp's launch.ps1 would give, from options.ini (same mapping),
        /// for any build in bin\, plus the profile's own extra variables.
        public static ProcessStartInfo ForLarp(Profile prof, RunnerPaths p, List<string> notes)
        {
            var o = p.ReadOptions();
            string Opt(string k, string def) => o.TryGetValue(k, out var v) ? v : def;
            var gameDir = p.GameDir;
            var title = System.IO.Path.Combine(gameDir, "game_scarlett_master.exe");
            if (!File.Exists(title)) throw new InvalidOperationException($"No game at {title}. Set the game folder in the Profile tab.");
            var exe = string.IsNullOrWhiteSpace(prof.Exe) ? System.IO.Path.Combine(p.Bin, "larp.exe") : prof.Exe;
            if (!File.Exists(exe)) throw new InvalidOperationException($"The build {exe} is missing.");

            var args = new StringBuilder($"run \"{title}\" --execute");
            if (prof.Console == "s") args.Append(" --console series-s");
            if (Opt("stream_budget", "default") != "default") args.Append(" --stream-budget ").Append(Opt("stream_budget", ""));
            if (!string.IsNullOrWhiteSpace(prof.ExtraArgs)) args.Append(' ').Append(prof.ExtraArgs.Trim());
            args.Append(" --");
            if (!prof.Intro) args.Append(" -skipToIIS");

            var psi = new ProcessStartInfo(exe, args.ToString())
            {
                WorkingDirectory = p.Here,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            var env = psi.Environment;
            foreach (var k in env.Keys.Where(k => k.StartsWith("LARP_", StringComparison.OrdinalIgnoreCase)).ToList()) env.Remove(k);
            void Set(string k, string v) => env[k] = v;

            // Each build has its own shader and pipeline cache (official and custom builds translate shaders
            // differently, so one shared cache would be thrown away at every switch); game data is shared.
            Set("LARP_CACHE_DIR", BuildCache.Prepare(p, exe, notes));
            Set("LARP_DATA_DIR", p.DataDir);
            Set("LARP_DLSS_PATH", System.IO.Path.Combine(p.Bin, "dlss"));
            Set("LARP_FSR_PATH", System.IO.Path.Combine(p.Bin, "fsr"));
            if (Opt("frame_rate", "default") != "default") Set("LARP_FRAME_RATE", Opt("frame_rate", ""));
            if (Opt("wave_lanes", "default") != "default") Set("LARP_HOST_MAX_WAVE", Opt("wave_lanes", ""));
            if (Opt("darner_mouse", "default") == "on") Set("LARP_MNK", "1");
            if (Opt("fsr_fg_version", "default") != "default") Set("LARP_FSR_FG_VERSION", Opt("fsr_fg_version", ""));
            if (Opt("gpu_debug", "on") == "on") Set("LARP_D3D12_DRED", "1");
            if (Opt("pipeline_wait", "full") != "full") Set("LARP_PIPELINE_WAIT_MS", Opt("pipeline_wait", ""));
            if (Opt("cpu_cores", "fast") != "fast") Set("LARP_CORES", Opt("cpu_cores", ""));
            if (Opt("compile_threads", "default") != "default") Set("LARP_PRELOAD_THREADS", Opt("compile_threads", ""));
            if (Opt("leave_out", "none") != "none") Set("LARP_LEAVE_OUT", Opt("leave_out", ""));
            if (Opt("fg_hudless", "on") == "off") Set("LARP_FG_HUDLESS", "0");
            if (Opt("hdr", "off") == "on")
            {
                // Only builds that also present in HDR10 can take it: one that only tells the game "HDR" renders
                // HDR values into an SDR picture, which shows black (the official amd-4.6.1 larp.exe does that).
                if (BuildInfo.HdrOutput(exe)) Set("LARP_HDR", "1");
                else notes.Add($"HDR is on in this version's options, but {System.IO.Path.GetFileName(exe)} lacks the HDR fix for frame generation (its picture goes black), so it starts in SDR. larp.aniso-hdr.exe has the fix.");
            }
            if (Opt("hdr_paper_white", "default") != "default") Set("LARP_HDR_PAPER_WHITE", Opt("hdr_paper_white", ""));
            if (Opt("hdr_max_nits", "default") != "default") Set("LARP_HDR_MAX_NITS", Opt("hdr_max_nits", ""));
            if (Opt("heap_nonuniform", "default") != "default") Set("LARP_HEAP_NONUNIFORM", Opt("heap_nonuniform", ""));
            if (Opt("mesh_counts", "default") == "exact") Set("LARP_MESH_COUNTS", "exact");
            var nlq = Opt("no_live_quads", "default");
            if (nlq == "off") Set("LARP_NO_LIVE_QUADS", "0"); else if (nlq != "default") Set("LARP_NO_LIVE_QUADS", nlq);
            if (Opt("amd_leave_out", "default") != "default") Set("LARP_AMD_LEAVE_OUT", Opt("amd_leave_out", ""));
            if (Opt("defer_discards", "off") == "on") Set("LARP_DEFER_DISCARDS", "1");
            if (Opt("pipeline_hold", "all") == "drawn") Set("LARP_PIPELINE_HOLD", "drawn");
            if (Opt("fg_proxy", "off") == "on") Set("LARP_FSR_FG_PROXY", "1");
            if (Opt("xess_fg", "off") != "off")
            {
                var xess = System.IO.Path.Combine(p.Bin, "xess");
                if (File.Exists(System.IO.Path.Combine(xess, "libxess_fg.dll")) && File.Exists(System.IO.Path.Combine(xess, "libxell.dll")))
                { Set("LARP_XESS_FG", Opt("xess_fg", "")); Set("LARP_XESS_PATH", xess); }
                else notes.Add("XeSS frame generation is on in options.ini, but its DLLs are not in bin\\xess (the runner's own launcher downloads them once). F10's frame generation is used.");
            }
            if (Opt("game_taa", "auto") == "keep") Set("LARP_KEEP_GAME_TAA", "1");
            if (Opt("bindings_only", "off") == "on") Set("LARP_BINDINGS_ONLY", "1");
            if (Opt("prompts", "auto") != "auto") Set("LARP_PROMPTS", Opt("prompts", ""));
            if (Opt("antilag2", "menu") == "on") Set("LARP_ANTILAG2", "1");
            if (Opt("antilag2", "menu") == "off") Set("LARP_ANTILAG2", "0");
            if (Opt("heap_first_lane", "default") == "on") Set("LARP_HEAP_FIRST_LANE", "1");
            if (Opt("heap_first_lane", "default") == "off") Set("LARP_HEAP_FIRST_LANE", "0");
            if (Opt("audio_gain", "default") != "default") Set("LARP_DSP_GAIN", Opt("audio_gain", ""));
            if (Opt("audio_reverb", "on") == "off") Set("LARP_DSP_CONVOLVE", "0");
            if (Opt("byte_views", "default") == "off") Set("LARP_BYTE_VIEWS", "0");
            if (Opt("shader_replace", "on") == "off")
            {
                var none = System.IO.Path.Combine(p.Bin, "shader-replace-none");
                Directory.CreateDirectory(none);
                Set("LARP_SHADER_REPLACE", none);
            }
            if (prof.ExeOptions != null && prof.ExeOptions.TryGetValue("cpu_fast_paths", out var fp) && fp == "on" && ExeEngine.HasFastPaths(exe))
                foreach (var v in ExeEngine.FastPathVars) Set(v, "1");
            ApplyExtra(env, prof.ExtraEnv);
            Directory.CreateDirectory(p.CacheDir);
            Directory.CreateDirectory(p.DataDir);
            Directory.CreateDirectory(p.Logs);
            return psi;
        }

        public static ProcessStartInfo ForCustom(Profile prof)
        {
            if (!File.Exists(prof.Exe)) throw new InvalidOperationException($"No program at {prof.Exe}.");
            var psi = new ProcessStartInfo(prof.Exe, prof.ExtraArgs ?? "")
            {
                WorkingDirectory = string.IsNullOrWhiteSpace(prof.WorkDir) ? System.IO.Path.GetDirectoryName(prof.Exe) : prof.WorkDir,
                UseShellExecute = false,
            };
            ApplyExtra(psi.Environment, prof.ExtraEnv);
            return psi;
        }

        static void ApplyExtra(IDictionary<string, string> env, string extra)
        {
            if (string.IsNullOrWhiteSpace(extra)) return;
            foreach (var line in extra.Split('\n'))
            {
                var t = line.Trim();
                if (t.Length == 0 || t.StartsWith("#") || t.StartsWith(";")) continue;
                var i = t.IndexOf('=');
                if (i <= 0) continue;
                var k = t.Substring(0, i).Trim();
                var v = t.Substring(i + 1).Trim();
                if (v.Length == 0) env.Remove(k); else env[k] = v;
            }
        }

        /// A start script shipped beside a one-program fork (e.g. victory-bogdy's scripts\PLAY_AMD.ps1): one that
        /// starts this exe and takes the game folder as -GameDirectory. AMD-named scripts first. Null when none.
        public static string StartScript(string exe)
        {
            var dir = System.IO.Path.GetDirectoryName(exe);
            if (dir == null) return null;
            var name = System.IO.Path.GetFileName(exe);
            var found = new[] { dir, System.IO.Path.Combine(dir, "scripts") }.Where(Directory.Exists)
                .SelectMany(d => Directory.GetFiles(d, "*.ps1"))
                .Where(f => Regex.IsMatch(System.IO.Path.GetFileName(f), @"^(play|start|launch|run)", RegexOptions.IgnoreCase))
                .Where(f => { try { var t = File.ReadAllText(f); return t.Contains(name, StringComparison.OrdinalIgnoreCase) && Regex.IsMatch(t, @"\$GameDirectory\b", RegexOptions.IgnoreCase); } catch { return false; } })
                .OrderByDescending(f => Regex.IsMatch(System.IO.Path.GetFileName(f), "amd|rdna|radeon", RegexOptions.IgnoreCase))
                .ThenBy(f => f.Length)
                .FirstOrDefault();
            return found;
        }

        /// A one-program fork (VIctory-style): its exe with the profile's argument template, {game} the game's exe.
        /// Builds Ember knows (see ExeEngine) get the fork's data and per-build cache folders and the Runner tab's options.
        public static ProcessStartInfo ForExe(Profile prof, string gameDir, List<string> notes = null)
        {
            var title = System.IO.Path.Combine(gameDir ?? "", "game_scarlett_master.exe");
            if (!File.Exists(title)) throw new InvalidOperationException($"No game at {title}. Set the game folder in the Profile tab.");
            if (!File.Exists(prof.Exe)) throw new InvalidOperationException($"The program {prof.Exe} is missing.");
            var template = string.IsNullOrWhiteSpace(prof.ExtraArgs) ? "run \"{game}\" --execute" : prof.ExtraArgs;
            bool plain = template == "run \"{game}\" --execute";
            var kind = plain ? ExeEngine.Of(prof) : null;
            RunnerPaths paths = null;
            string cacheDir = null;
            if (kind != null)
            {
                paths = ExeEngine.Paths(prof);
                if (ExeEngine.LastAdopt != null) { notes?.Add(ExeEngine.LastAdopt); ExeEngine.LastAdopt = null; }
                cacheDir = BuildCache.Prepare(paths, prof.Exe, notes);
            }
            string O(string k) => ExeEngine.Opt(prof, k);

            var script = plain ? StartScript(prof.Exe) : null;
            if (script != null)
            {
                // The package's own start script sets what the engine needs (upscaler paths, tuning switches):
                // run it the way its README says, with the game folder, our log, data and cache folders.
                var text = File.ReadAllText(script);
                bool Has(string param) => Regex.IsMatch(text, @"\$" + param + @"\b", RegexOptions.IgnoreCase);
                var a = new StringBuilder($"-NoProfile -ExecutionPolicy Bypass -File \"{script}\" -GameDirectory \"{gameDir.TrimEnd('\\')}\"");
                if (Has("LogDirectory")) a.Append($" -LogDirectory \"{System.IO.Path.Combine(prof.RunnerDir, "logs")}\"");
                if (kind == "script" && Has("DataDirectory")) a.Append($" -DataDirectory \"{paths.DataDir}\"");
                if (kind == "script" && Has("CacheDirectory")) a.Append($" -CacheDirectory \"{cacheDir}\"");
                var console = O("console");
                if (console != null) a.Append(" -Console ").Append(console);
                var intro = O("intro");
                if ((intro == "play" || (intro == null && prof.Intro)) && Regex.IsMatch(text, @"\[switch\]\s*\$Intro\b", RegexOptions.IgnoreCase)) a.Append(" -Intro");
                var ps = new ProcessStartInfo("powershell.exe", a.ToString())
                {
                    WorkingDirectory = System.IO.Path.GetDirectoryName(script),
                    UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
                };
                var vs = O("vram_saving");
                if (vs == "on") ps.Environment["VICTORY_VRAM_SAVING"] = "1"; else if (vs == "off") ps.Environment["VICTORY_VRAM_SAVING"] = "0";
                var sb = O("stream_budget");
                if (sb == "title") ps.Environment["VICTORY_STREAM_BUDGET_MB"] = "0";
                else if (sb != null && Regex.IsMatch(sb, @"^\d+$")) ps.Environment["VICTORY_STREAM_BUDGET_MB"] = sb;
                ApplyExtra(ps.Environment, prof.ExtraEnv);
                return ps;
            }

            var args = template.Replace("{game}", title).Replace("{gamedir}", gameDir);
            if (kind == "larp")
            {
                var b = new StringBuilder(args);
                var console = O("console");
                if (console == "series-x" || console == "series-s") b.Append(" --console ").Append(console);
                var sb = O("stream_budget");
                if (sb == "title" || (sb != null && Regex.IsMatch(sb, @"^\d+$"))) b.Append(" --stream-budget ").Append(sb);
                var cb = O("card_budget");
                if (cb != null && Regex.IsMatch(cb, @"^\d+$")) b.Append(" --card-budget ").Append(cb);
                b.Append(" --");
                if (O("intro") != "play") b.Append(" -skipToIIS");
                args = b.ToString();
            }
            var psi = new ProcessStartInfo(prof.Exe, args)
            {
                WorkingDirectory = System.IO.Path.GetDirectoryName(prof.Exe),
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            if (kind == "larp")
            {
                var env = psi.Environment;
                foreach (var k in env.Keys.Where(k => k.StartsWith("LARP_", StringComparison.OrdinalIgnoreCase)).ToList()) env.Remove(k);
                env["LARP_GAME_DIR"] = gameDir;
                env["LARP_CACHE_DIR"] = cacheDir;
                env["LARP_DATA_DIR"] = paths.DataDir;
                var fsr = ExeEngine.FsrDir(prof.Exe);
                if (fsr != null) env["LARP_FSR_PATH"] = fsr;
                var dlss = ExeEngine.DlssDir(prof.Exe);
                if (dlss != null) env["LARP_DLSS_PATH"] = dlss;
                var sl = ExeEngine.StreamlineDir(prof.Exe);
                if (sl != null) env["LARP_STREAMLINE_DIR"] = sl;
                if (fsr == null && (Gpu.Amd || dlss == null))
                    notes?.Add(Gpu.Nvidia
                        ? "Neither DLSS nor AMD FSR is installed for this build, so it runs without upscaling or frame generation. The Runner tab can download them."
                        : "AMD FSR is not installed for this build, so it runs without upscaling or frame generation. The Runner tab can download it.");
                if (O("hdr") == "on") env["LARP_HDR"] = "1";
                if (O("cpu_fast_paths") == "on") foreach (var v in ExeEngine.FastPathVars) env[v] = "1";
                if (O("hdr_paper_white") is string pw && pw != "default") env["LARP_HDR_PAPER_WHITE"] = pw;
                if (O("hdr_max_nits") is string mn && mn != "default") env["LARP_HDR_MAX_NITS"] = mn;
            }
            ApplyExtra(psi.Environment, prof.ExtraEnv);
            return psi;
        }
    }
}
