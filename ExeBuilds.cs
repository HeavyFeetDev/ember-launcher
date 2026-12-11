using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace Ember
{
    /// One launch option of a one-program build, shown on its Runner tab.
    public class ExeOption
    {
        public string Key, Title, Help, Default;
        public string[] Values;
        public bool Editable;   // other values may be typed in (sizes in MB)
    }

    /// One-program builds Ember knows how to set up beyond "run the exe":
    ///   "larp"   – a build on larp's engine that reads LARP_* settings (MiniXS);
    ///   "script" – a package whose own start script takes the data and cache folders (victory-bogdy's PLAY_AMD.ps1).
    /// Both get the fork's own data\ (saves, the in-game menu's settings.ini) and cache\ (one per build, as for larp),
    /// so the Graphics, Saves and Runner tabs work for them and uninstalling cleans everything up.
    public static class ExeEngine
    {
        static readonly Dictionary<string, string> kinds = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        public static string Of(Profile p) => p == null || p.Kind != "exe" ? null : OfExe(p.Exe);

        public static string OfExe(string exe)
        {
            if (string.IsNullOrEmpty(exe) || !File.Exists(exe)) return null;
            var fi = new FileInfo(exe);
            var key = $"{exe}|{fi.Length}|{fi.LastWriteTimeUtc.Ticks}";
            lock (kinds) if (kinds.TryGetValue(key, out var k)) return k;
            string kind = null;
            try
            {
                var script = Launch.StartScript(exe);
                if (script != null && Regex.IsMatch(File.ReadAllText(script), @"\$DataDirectory\b", RegexOptions.IgnoreCase)) kind = "script";
                else if (Encoding.Latin1.GetString(File.ReadAllBytes(exe)).Contains("LARP_DATA_DIR")) kind = "larp";
            }
            catch { }
            lock (kinds) kinds[key] = kind;
            return kind;
        }

        /// The fork's data\ and cache\ (made if missing), shared by every version of it.
        public static RunnerPaths Paths(Profile p)
        {
            var fork = Directory.GetParent(p.RunnerDir)?.FullName ?? p.RunnerDir;
            Directory.CreateDirectory(Path.Combine(fork, "data"));
            Directory.CreateDirectory(Path.Combine(fork, "cache"));
            var paths = RunnerPaths.For(p.RunnerDir);
            // Bring in what the build kept elsewhere, but never while that build's game is running (its cache is in use).
            if (!File.Exists(Path.Combine(paths.DataDir, ".ember-adopted")) && !IsRunning(p.Exe)) LastAdopt = Adopt(p, paths);
            return paths;
        }

        /// The note from the last move-in (shown once by whoever starts the game), or null.
        public static string LastAdopt;

        public static bool IsRunning(string exe)
        {
            try { return Process.GetProcessesByName(Path.GetFileNameWithoutExtension(exe)).Length > 0; } catch { return true; }
        }

        // ---------------- options ----------------

        /// larp's CPU fast paths: off in the engine by default. victory-bogdy turns its own versions on; on larp-amd
        /// they gave a small gain with shallower dips in one test, so they are offered, off, for more testing.
        public static readonly string[] FastPathVars = { "LARP_OPT_COPY_BATCH", "LARP_OPT_LIST_REUSE", "LARP_OPT_RELEASE_HELD", "LARP_OPT_VIEW_MIRROR" };

        public static ExeOption FastPathsOption => new ExeOption
        {
            Key = "cpu_fast_paths", Title = "CPU fast paths (experimental)", Default = "off", Values = new[] { "off", "on" },
            Help = "Four of larp's faster ways of handing work to the card (batched uploads, reused draw lists, non-blocking releases, mirrored views), which the engine leaves off. In one test: about 4% more FPS and shallower dips. Turn off if you see new stutter or glitches.",
        };

        static readonly Dictionary<string, bool> fastPaths = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

        public static bool HasFastPaths(string exe)
        {
            try
            {
                var fi = new FileInfo(exe);
                if (!fi.Exists) return false;
                var key = $"{exe}|{fi.Length}|{fi.LastWriteTimeUtc.Ticks}";
                lock (fastPaths) if (fastPaths.TryGetValue(key, out var hit)) return hit;
                var t = Encoding.Latin1.GetString(File.ReadAllBytes(exe));
                bool ok = FastPathVars.All(t.Contains);
                lock (fastPaths) fastPaths[key] = ok;
                return ok;
            }
            catch { return false; }
        }

        public static List<ExeOption> Options(Profile p)
        {
            var list = new List<ExeOption>();
            var kind = Of(p);
            if (kind == "larp")
            {
                list.Add(new ExeOption { Key = "console", Title = "Console", Default = "menu", Values = new[] { "menu", "series-x", "series-s" },
                    Help = "Which Xbox the game sees. menu: the one picked in the in-game settings menu (else Series X)." });
                list.Add(new ExeOption { Key = "intro", Title = "Intro videos", Default = "skip", Values = new[] { "skip", "play" },
                    Help = "Skip the logo videos at start." });
                list.Add(new ExeOption { Key = "hdr", Title = "HDR", Default = "off", Values = new[] { "off", "on" },
                    Help = "HDR10 output. Windows' HDR must be on for the display (Settings > Display > HDR)." });
                list.Add(new ExeOption { Key = "hdr_paper_white", Title = "HDR paper white", Default = "default", Values = new[] { "default", "100", "150", "200", "250", "300" }, Editable = true,
                    Help = "Brightness of white in the HUD and menus, in nits. Only with HDR on." });
                list.Add(new ExeOption { Key = "hdr_max_nits", Title = "HDR peak brightness", Default = "default", Values = new[] { "default", "400", "600", "800", "1000", "1500" }, Editable = true,
                    Help = "Your display's peak brightness in nits. Only with HDR on." });
                list.Add(new ExeOption { Key = "stream_budget", Title = "Streamed memory budget", Default = "auto", Values = new[] { "auto", "title", "2000", "2500", "3000", "4000", "6000", "8000" }, Editable = true,
                    Help = "How much card memory the game streams textures and geometry into, in MB. auto: sized to your card. title: the console's own. Lower it if the game runs out of video memory." });
                if (HasFastPaths(p.Exe)) list.Add(FastPathsOption);
                list.Add(new ExeOption { Key = "card_budget", Title = "Card memory limit", Default = "off", Values = new[] { "off", "6144", "8192", "12288" }, Editable = true,
                    Help = "Treat the card as having at most this much memory, in MB: for a card other programs share, or to test a smaller card." });
            }
            else if (kind == "script")
            {
                var text = ScriptText(p);
                if (Regex.IsMatch(text, @"ValidateSet\('series-x','series-s'\)\]\[string\]\$Console", RegexOptions.IgnoreCase))
                    list.Add(new ExeOption { Key = "console", Title = "Console", Default = "series-x", Values = new[] { "series-x", "series-s" },
                        Help = "Which Xbox the game sees. A picture mode chosen in the in-game menu (F1) overrides this." });
                if (Regex.IsMatch(text, @"\[switch\]\s*\$Intro\b", RegexOptions.IgnoreCase))
                    list.Add(new ExeOption { Key = "intro", Title = "Intro videos", Default = "skip", Values = new[] { "skip", "play" }, Help = "Skip the logo videos at start." });
                if (text.Contains("VICTORY_VRAM_SAVING"))
                    list.Add(new ExeOption { Key = "vram_saving", Title = "VRAM saving", Default = "auto", Values = new[] { "auto", "on", "off" },
                        Help = "Caps kept texture levels and aims for 88% of card memory (peak about 3 GB lower). auto: on for cards with 8 GB or less." });
                if (text.Contains("VICTORY_STREAM_BUDGET_MB"))
                    list.Add(new ExeOption { Key = "stream_budget", Title = "Streamed memory budget", Default = "auto", Values = new[] { "auto", "title", "2000", "2500", "3000", "4000", "6000" }, Editable = true,
                        Help = "How much card memory the game streams into, in MB. auto: 2000 MB on 6 GB cards, 2500 MB on 8 GB cards, the game's own above that. title: always the game's own." });
            }
            return list;
        }

        public static string Opt(Profile p, string key)
        {
            var o = Options(p).FirstOrDefault(x => x.Key == key);
            if (o == null) return null;
            return p.ExeOptions != null && p.ExeOptions.TryGetValue(key, out var v) && !string.IsNullOrWhiteSpace(v) ? v : o.Default;
        }

        static string ScriptText(Profile p)
        {
            try { var s = Launch.StartScript(p.Exe); return s != null ? File.ReadAllText(s) : ""; } catch { return ""; }
        }

        // ---------------- components (larp engine) ----------------

        /// The folder with AMD's FidelityFX DLLs (FSR upscaling and frame generation), or null.
        public static string FsrDir(string exe)
        {
            var dir = Path.GetDirectoryName(exe);
            foreach (var d in new[] { Path.Combine(dir, "fsr"), dir })
                if (File.Exists(Path.Combine(d, "amd_fidelityfx_loader_dx12.dll"))) return d;
            return null;
        }

        public static bool HasD3D12(string exe) => File.Exists(Path.Combine(Path.GetDirectoryName(exe), "D3D12", "D3D12Core.dll"));

        /// NVIDIA's DLSS DLLs (dlss\nvngx_dlss.dll), or null.
        public static string DlssDir(string exe)
        {
            var d = Path.Combine(Path.GetDirectoryName(exe), "dlss");
            return File.Exists(Path.Combine(d, "nvngx_dlss.dll")) ? d : null;
        }

        /// NVIDIA Streamline (DLSS frame generation and Reflex: streamline\sl.interposer.dll), or null.
        public static string StreamlineDir(string exe)
        {
            var d = Path.Combine(Path.GetDirectoryName(exe), "streamline");
            return File.Exists(Path.Combine(d, "sl.interposer.dll")) ? d : null;
        }

        /// A package's own runtime downloader (VODKA's scripts\get-runtimes.ps1: pinned SHA-256 downloads of the
        /// D3D12 runtime, DLSS, Streamline, FSR and SDL3 into folders beside the exe), or null.
        public static string RuntimeScript(string exe)
        {
            var dir = Path.GetDirectoryName(exe);
            var s = Path.Combine(dir, "scripts", "get-runtimes.ps1");
            return File.Exists(s) ? s : null;
        }

        /// What a runtime-script package is missing for this graphics card mode, as the script's component names.
        public static List<string> MissingRuntimes(string exe)
        {
            var list = new List<string>();
            if (!HasD3D12(exe)) list.Add("D3D12");
            if (FsrDir(exe) == null) list.Add("FSR");
            if (!File.Exists(Path.Combine(Path.GetDirectoryName(exe), "SDL3.dll"))) list.Add("SDL3");
            if (Gpu.Nvidia)
            {
                if (DlssDir(exe) == null) list.Add("DLSS");
                if (StreamlineDir(exe) == null) list.Add("Streamline");
            }
            return list;
        }

        /// Whether the build can download them itself (MiniXS has get-fsr and get-d3d12 commands; VODKA has a
        /// get-runtimes.ps1 script).
        public static bool CanFetch(string exe)
        {
            if (RuntimeScript(exe) != null) return true;
            try { var t = Encoding.Latin1.GetString(File.ReadAllBytes(exe)); return t.Contains("get-fsr") && t.Contains("get-d3d12"); } catch { return false; }
        }

        /// Runs the build's own downloads of what is missing: AMD FidelityFX into fsr\ and Microsoft's D3D12 Agility
        /// SDK into D3D12\, both beside the exe so an uninstall removes them. Returns what happened, one line each.
        public static async Task<List<string>> FetchComponents(string exe)
        {
            var done = new List<string>();
            var dir = Path.GetDirectoryName(exe);
            var script = RuntimeScript(exe);
            if (script != null)
            {
                // The package's own downloader checks every file against its pinned SHA-256. Run through -Command so
                // the component list arrives as an array (-File would pass "D3D12,FSR" as one word).
                var want = MissingRuntimes(exe);
                if (want.Count == 0) return done;
                var cmd = $"& '{script.Replace("'", "''")}' -Components {string.Join(",", want)}";
                var ps = new ProcessStartInfo("powershell.exe", $"-NoProfile -ExecutionPolicy Bypass -Command \"{cmd}\"")
                { WorkingDirectory = dir, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
                using (var pr = Process.Start(ps))
                {
                    var so = pr.StandardOutput.ReadToEndAsync(); var se = pr.StandardError.ReadToEndAsync();
                    await Task.Run(() => pr.WaitForExit(900000));
                    await Task.WhenAll(so, se);
                }
                var still = MissingRuntimes(exe);
                foreach (var c in want)
                {
                    var name = c switch { "D3D12" => "DirectX 12 runtime", "FSR" => "AMD FSR", "SDL3" => "SDL3 (controllers)", "DLSS" => "NVIDIA DLSS", "Streamline" => "NVIDIA Streamline (frame generation, Reflex)", _ => c };
                    done.Add(still.Contains(c) ? $"{name} download failed" : $"{name} installed");
                }
                return done;
            }
            async Task<bool> Run(string args)
            {
                var psi = new ProcessStartInfo(exe, args) { WorkingDirectory = dir, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
                using var pr = Process.Start(psi);
                var so = pr.StandardOutput.ReadToEndAsync(); var se = pr.StandardError.ReadToEndAsync();
                await Task.Run(() => pr.WaitForExit(600000));
                await Task.WhenAll(so, se);
                return pr.HasExited && pr.ExitCode == 0;
            }
            if (FsrDir(exe) == null)
                done.Add(await Run($"get-fsr --dir \"{Path.Combine(dir, "fsr")}\"") && FsrDir(exe) != null ? "AMD FSR installed" : "AMD FSR download failed");
            if (!HasD3D12(exe))
                done.Add(await Run("get-d3d12") && HasD3D12(exe) ? "DirectX 12 runtime installed" : "DirectX 12 runtime download failed");
            return done;
        }

        // ---------------- moving in ----------------

        /// The first time Ember starts a fork of this kind, what the build kept in its own default folders comes in:
        /// saves and settings are copied (the originals stay), the shader and pipeline cache is moved (same drive,
        /// so it is instant) into this build's cache. Returns a note for the user, or null.
        public static string Adopt(Profile p, RunnerPaths paths)
        {
            var marker = Path.Combine(paths.DataDir, ".ember-adopted");
            if (File.Exists(marker)) return null;
            string home = null, data = null, cache = null;
            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (Of(p) == "larp") { home = Path.Combine(local, "larp"); data = Path.Combine(home, "data"); cache = Path.Combine(home, "cache"); }
            else if (Of(p) == "script")
            {
                var t = ScriptText(p);
                var h = Regex.Match(t, @"GetFolderPath\('LocalApplicationData'\)\)\s*'([^']+)'");
                var c = Regex.Match(t, @"\$cache\s*=.*?Join-Path\s+\$home_\s+'([^']+)'");
                var d = Regex.Match(t, @"\$data\s*=.*?Join-Path\s+\$home_\s+'([^']+)'");
                if (h.Success) { home = Path.Combine(local, h.Groups[1].Value); if (c.Success) cache = Path.Combine(home, c.Groups[1].Value); if (d.Success) data = Path.Combine(home, d.Groups[1].Value); }
            }
            var log = new List<string>();
            bool any = false;
            try
            {
                if (data != null && Directory.Exists(data) && !Directory.EnumerateFileSystemEntries(paths.DataDir).Any(e => !e.EndsWith(".ember-adopted")))
                {
                    CopyDir(data, paths.DataDir);
                    log.Add($"copied {data}");
                    any = true;
                }
                if (cache != null && Directory.Exists(cache))
                {
                    var build = BuildCache.DirFor(paths, p.Exe);
                    Directory.CreateDirectory(build);
                    foreach (var e in Directory.GetFileSystemEntries(cache))
                    {
                        var name = Path.GetFileName(e);
                        bool shared = name.Equals("dstorage", StringComparison.OrdinalIgnoreCase) || name.Equals("images", StringComparison.OrdinalIgnoreCase);
                        var to = Path.Combine(shared ? paths.CacheDir : build, name);
                        if (Directory.Exists(to) || File.Exists(to)) continue;
                        try { if (Directory.Exists(e)) Directory.Move(e, to); else File.Move(e, to); log.Add($"moved {e}"); any = true; }
                        catch (Exception ex) { log.Add($"left {e}: {ex.Message}"); }
                    }
                }
            }
            catch (Exception ex) { log.Add("stopped: " + ex.Message); }
            // Anything left behind (a folder in use) is tried again next time: no marker until everything came in.
            if (!log.Any(l => l.StartsWith("left ") || l.StartsWith("stopped")))
                File.WriteAllText(marker, string.Join(Environment.NewLine, log.DefaultIfEmpty("nothing to bring in")) + Environment.NewLine);
            return any ? "Your saves, in-game settings and shader cache for this fork now live in Ember's folder for it." : null;
        }

        static void CopyDir(string from, string to)
        {
            Directory.CreateDirectory(to);
            foreach (var f in Directory.GetFiles(from))
            {
                var dest = Path.Combine(to, Path.GetFileName(f));
                if (!File.Exists(dest)) File.Copy(f, dest);
            }
            foreach (var d in Directory.GetDirectories(from))
                if ((File.GetAttributes(d) & FileAttributes.ReparsePoint) == 0) CopyDir(d, Path.Combine(to, Path.GetFileName(d)));
        }
    }
}
