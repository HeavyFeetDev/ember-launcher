using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Ember
{
    public static class Net
    {
        public static readonly HttpClient Http = Make();

        static HttpClient Make()
        {
            var h = new HttpClient { Timeout = TimeSpan.FromMinutes(30) };
            h.DefaultRequestHeaders.UserAgent.ParseAdd("Ember-Launcher/2.0");
            return h;
        }
    }

    public class Asset
    {
        public string Name, Url, Sha256;
        public long Size;
    }

    public class ReleaseInfo
    {
        public string Tag, Name, HtmlUrl, Body;
        public bool Pre;
        public DateTime Published;
        public List<Asset> Assets = new List<Asset>();
        /// A checksum list published beside the downloads (SHA256SUMS.txt), for hosts that don't give digests.
        public string SumsUrl;
        /// Set when the fork publishes separate downloads per graphics vendor (LarpCity's AMD, NVIDIA and Arc zips):
        /// then in AMD mode only one named for AMD counts, and in NVIDIA mode none named for AMD or Intel does.
        public bool VendorSplit;

        public static bool IsAmdName(string n) => Gpu.IsAmdName(n);
        public static bool IsWindowsProgram(string n) =>
            Regex.IsMatch(n ?? "", @"\.(zip|exe)$", RegexOptions.IgnoreCase) && !Regex.IsMatch(n, @"linux|flatpak|appimage|macos|darwin|\.pdb|symbols|debug", RegexOptions.IgnoreCase);

        /// The download that runs on Windows with this mode's card (`Gpu`), or null (then it can only be built from source).
        public Asset Pick()
        {
            // Releases of a fork's own launcher (victory-bogdy tags them launcher-v1.3.0) are not game builds.
            if (Regex.IsMatch(Tag ?? "", @"^launcher[-_.]?v?\d", RegexOptions.IgnoreCase)) return null;
            var ok = Assets.Select(a => (a, score: Score(a.Name ?? ""))).Where(x => x.score > 0).ToList();
            // A bare exe next to a zip at least as big is the program on its own; the zip is the whole package
            // (shader folders, scripts, data), e.g. victory-bogdy's victory-amd.exe beside its 146 MB zip.
            long bigExe = ok.Where(x => x.a.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)).Select(x => x.a.Size).DefaultIfEmpty(0).Max();
            if (ok.Any(x => x.a.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) && x.a.Size >= bigExe))
                ok = ok.Where(x => x.a.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)).ToList();
            return ok.OrderByDescending(x => x.score).ThenByDescending(x => x.a.Size).Select(x => x.a).FirstOrDefault();
        }

        public static bool IsOtherVendorName(string n) => Gpu.IsNvidiaName(n) || Gpu.IsIntelName(n);

        int Score(string name)
        {
            var n = name.ToLowerInvariant();
            if (!(n.EndsWith(".zip") || n.EndsWith(".exe"))) return 0;
            if (Regex.IsMatch(n, @"linux|flatpak|appimage|macos|darwin|\.pdb|update\.zip|symbols|debug")) return 0;
            if (Gpu.IsOther(n)) return 0;
            if (VendorSplit && Gpu.Amd && !Gpu.IsAmdName(n)) return 0;
            int s = 10;
            if (Gpu.IsMine(n)) s += 20;
            if (n.Contains("windows") || n.Contains("win64") || n.Contains("x64")) s += 5;
            if (n.Contains("full")) s += 5;
            if (n.EndsWith(".zip")) s += 3;
            if (n.Contains("setup") || n.Contains("installer")) s -= 4;
            return s;
        }
    }

    public static class GitHub
    {
        /// Forks that moved off GitHub to their own Gitea/Forgejo server (same release format, no digests).
        public static readonly Dictionary<string, string> Hosts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["larpcity/larp"] = "https://git.larpcity.xyz",   // LarpCity's official builds, since December 2026
        };

        /// PortWatch names off-GitHub forks with their server in front ("git.larpcity.xyz/larpcity/larp"): keep
        /// "owner/repo" as the id everywhere and remember the server (it is a Gitea/Forgejo, like LarpCity's).
        public static string Normalize(string repo)
        {
            if (string.IsNullOrEmpty(repo)) return repo;
            var m = System.Text.RegularExpressions.Regex.Match(repo.Trim().TrimEnd('/'), @"^(?:https?://)?([a-z0-9\-]+(?:\.[a-z0-9\-]+)+)/([\w.\-]+/[\w.\-]+?)(?:\.git)?$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            if (!m.Success) return repo;
            var host = m.Groups[1].Value.ToLowerInvariant(); var id = m.Groups[2].Value;
            if (host == "github.com" || host == "www.github.com") return id;
            lock (Hosts) if (!Hosts.ContainsKey(id)) Hosts[id] = "https://" + host;
            return id;
        }

        /// Forks on GitHub that keep a mirror elsewhere (same releases, on a Gitea/Forgejo server), used when GitHub
        /// can't be reached or has taken the repository down: id → mirror's base URL with its own owner/repo.
        public static readonly Dictionary<string, string> Mirrors = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["skuza-oss/vodka"] = "https://git.gtahub.st/skuza/vodka",   // VODKA's own mirror (its README names it)
        };
        /// Repositories whose last release list came from their mirror (GitHub didn't answer).
        static readonly HashSet<string> OnMirror = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public static bool UsingMirror(string repo) { lock (OnMirror) return repo != null && OnMirror.Contains(repo); }

        /// The repository's web page: GitHub, the fork's own server, or its mirror when GitHub is unavailable.
        public static string Web(string repo)
        {
            if (repo != null && UsingMirror(repo) && Mirrors.TryGetValue(repo, out var m)) return m;
            return (repo != null && Hosts.TryGetValue(repo, out var h) ? h : "https://github.com") + "/" + repo;
        }
        /// "github.com/owner/repo" or "git.larpcity.xyz/owner/repo".
        public static string Short(string repo) => Web(repo).Replace("https://", "");
        public static string HostName(string repo) => repo == null ? "GitHub" : UsingMirror(repo) && Mirrors.ContainsKey(repo) ? new Uri(Mirrors[repo]).Host : Hosts.ContainsKey(repo) ? new Uri(Hosts[repo]).Host : "GitHub";

        static readonly Dictionary<string, (DateTime at, List<ReleaseInfo> list)> cache = new Dictionary<string, (DateTime, List<ReleaseInfo>)>();

        public static List<ReleaseInfo> Cached(string repo)
        {
            lock (cache) return cache.TryGetValue(repo, out var c) ? c.list : null;
        }

        public static async Task<List<ReleaseInfo>> Releases(string repo, bool force = false)
        {
            lock (cache)
                if (!force && cache.TryGetValue(repo, out var c) && DateTime.Now - c.at < TimeSpan.FromMinutes(15)) return c.list;
            bool gitea = Hosts.TryGetValue(repo, out var host);
            string json;
            try { json = await FetchReleases(gitea ? $"{host}/api/v1/repos/{repo}/releases?limit=50" : $"https://api.github.com/repos/{repo}/releases?per_page=20", gitea, host); lock (OnMirror) OnMirror.Remove(repo); }
            catch (Exception) when (!gitea && Mirrors.TryGetValue(repo, out var mirror))
            {
                // GitHub first; its mirror when GitHub is down, rate-limited, blocked or has removed the repository.
                var u = new Uri(mirror);
                var mhost = $"{u.Scheme}://{u.Host}";
                json = await FetchReleases($"{mhost}/api/v1/repos{u.AbsolutePath.TrimEnd('/')}/releases?limit=50", true, mhost);
                gitea = true;
                lock (OnMirror) OnMirror.Add(repo);
            }
            var list = new List<ReleaseInfo>();
            using var doc = JsonDocument.Parse(json);
            foreach (var r in doc.RootElement.EnumerateArray())
            {
                if (r.TryGetProperty("draft", out var d) && d.GetBoolean()) continue;
                var info = new ReleaseInfo
                {
                    Tag = r.GetProperty("tag_name").GetString(),
                    Name = Str(r, "name"),
                    Body = Str(r, "body"),
                    HtmlUrl = Str(r, "html_url"),
                    Pre = r.TryGetProperty("prerelease", out var pr) && pr.GetBoolean(),
                    Published = r.TryGetProperty("published_at", out var pa) && pa.ValueKind == JsonValueKind.String ? pa.GetDateTime() : DateTime.MinValue,
                };
                if (r.TryGetProperty("assets", out var assets))
                    foreach (var a in assets.EnumerateArray())
                    {
                        if (System.Text.RegularExpressions.Regex.IsMatch(Str(a, "name") ?? "", @"^sha256sums(\.txt)?$", System.Text.RegularExpressions.RegexOptions.IgnoreCase)) { info.SumsUrl = Str(a, "browser_download_url"); continue; }
                        info.Assets.Add(new Asset
                        {
                            Name = Str(a, "name"),
                            Url = Str(a, "browser_download_url"),
                            Size = a.TryGetProperty("size", out var sz) ? sz.GetInt64() : 0,
                            Sha256 = Str(a, "digest")?.Replace("sha256:", "").ToUpperInvariant(),
                        });
                    }
                list.Add(info);
            }
            list = list.OrderByDescending(x => x.Published).ToList();
            // Per-vendor packages (e.g. LarpCity's AMD, NVIDIA and Arc zips): only this mode's download is offered.
            // A generic package beside an AMD exe is not a vendor split (victory-bogdy ships its full zip that way).
            var programs = list.SelectMany(r => r.Assets).Where(a => ReleaseInfo.IsWindowsProgram(a.Name)).ToList();
            bool split = programs.Any(a => ReleaseInfo.IsAmdName(a.Name)) && programs.Any(a => ReleaseInfo.IsOtherVendorName(a.Name));
            foreach (var r in list) r.VendorSplit = split;
            // Hosts without digests: read the newest releases' SHA256SUMS.txt (small) so their downloads are checked too.
            if (gitea) await Task.WhenAll(list.Where(r => r.SumsUrl != null).Take(8).Select(FillSums));
            lock (cache) cache[repo] = (DateTime.Now, list);
            return list;
        }

        /// Test switch --no-github: GitHub counts as unreachable, to try mirrors.
        public static bool TestNoGitHub;

        static async Task<string> FetchReleases(string url, bool gitea, string host)
        {
            if (TestNoGitHub && !gitea) throw new InvalidOperationException("GitHub unreachable (--no-github)");
            var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.Accept.ParseAdd(gitea ? "application/json" : "application/vnd.github+json");
            using var resp = await Net.Http.SendAsync(req);
            if (gitea && !resp.IsSuccessStatusCode) throw new InvalidOperationException($"{new Uri(host).Host} answered {(int)resp.StatusCode}; try again later.");
            if ((int)resp.StatusCode == 403 || (int)resp.StatusCode == 429) throw new InvalidOperationException("GitHub's hourly limit for unsigned requests is used up; try again later.");
            if ((int)resp.StatusCode == 404) throw new InvalidOperationException("The repository is gone or private.");
            if ((int)resp.StatusCode == 451) throw new InvalidOperationException("GitHub has blocked this repository.");
            resp.EnsureSuccessStatusCode();
            return await resp.Content.ReadAsStringAsync();
        }

        /// Fills the downloads' SHA-256 from the release's SHA256SUMS.txt ("<hash>  <name>" lines).
        public static async Task FillSums(ReleaseInfo r)
        {
            if (r.SumsUrl == null || r.Assets.All(a => a.Sha256 != null)) return;
            try
            {
                var text = await Net.Http.GetStringAsync(r.SumsUrl);
                foreach (var line in text.Split('\n'))
                {
                    var m = System.Text.RegularExpressions.Regex.Match(line.Trim(), @"^([0-9a-fA-F]{64})\s+\*?(.+)$");
                    if (!m.Success) continue;
                    var name = Path.GetFileName(m.Groups[2].Value.Trim());
                    foreach (var a in r.Assets.Where(a => string.Equals(a.Name, name, StringComparison.OrdinalIgnoreCase))) a.Sha256 = m.Groups[1].Value.ToUpperInvariant();
                }
            }
            catch { }
        }

        static string Str(JsonElement e, string k) => e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    }

    /// What Ember installed in a version folder.
    public class InstallRecord
    {
        public string Repo { get; set; }
        public string Tag { get; set; }
        public string Kind { get; set; }        // larp: a full larp package (bin\, options.ini); exe: one program
        public string Exe { get; set; }         // the official program, relative to the version folder
        public string Asset { get; set; }
        public string Source { get; set; }      // release | source
        public string Sha256 { get; set; }
        public DateTime InstalledAt { get; set; }
        public string LaunchArgs { get; set; }  // exe kind: {game} is the game's exe

        [System.Text.Json.Serialization.JsonIgnore] public string Dir { get; set; }
        [System.Text.Json.Serialization.JsonIgnore] public string ExePath => Path.Combine(Dir, Exe);

        public const string FileName = "scarlet-install.json";

        public static InstallRecord Load(string dir)
        {
            try
            {
                var f = Path.Combine(dir, FileName);
                if (!File.Exists(f)) return null;
                var r = JsonSerializer.Deserialize<InstallRecord>(File.ReadAllText(f));
                r.Dir = dir;
                return r;
            }
            catch { return null; }
        }

        public void Save() => File.WriteAllText(Path.Combine(Dir, FileName), JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
    }

    public static class Store
    {
        /// Where versions are installed: forks\ inside Ember's folder, or a forks\ folder beside it when one is
        /// already there (an Ember run from an app\ subfolder).
        public static string Root
        {
            get
            {
                var beside = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "forks"));
                return Directory.Exists(beside) ? beside : Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "forks"));
            }
        }

        public static string Safe(string s) => Regex.Replace(s ?? "", @"[^A-Za-z0-9\.\-_]", "-");
        public static string ForkDir(string repo) => Path.Combine(Root, Safe(repo.Replace('/', '-')));
        public static string VersionDir(string repo, string tag) => Path.Combine(ForkDir(repo), Safe(tag));

        public static List<InstallRecord> Installed()
        {
            var list = new List<InstallRecord>();
            if (!Directory.Exists(Root)) return list;
            foreach (var fork in Directory.GetDirectories(Root))
                foreach (var v in Directory.GetDirectories(fork))
                {
                    var r = InstallRecord.Load(v);
                    if (r != null) list.Add(r);
                }
            return list.OrderByDescending(r => r.InstalledAt).ToList();
        }

        public static List<InstallRecord> Installed(string repo) =>
            Installed().Where(r => string.Equals(r.Repo, repo, StringComparison.OrdinalIgnoreCase)).ToList();

        public static bool IsInstalled(string repo, string tag) => File.Exists(Path.Combine(VersionDir(repo, tag), InstallRecord.FileName));
    }

    public static class Installer
    {
        public static string FullSha(string path)
        {
            using var s = File.OpenRead(path);
            return Convert.ToHexString(SHA256.HashData(s));
        }

        /// Downloads a release into forks\<fork>\<tag>. A larp package gets the fork's shared data\ and cache\
        /// (one folder up), the options.ini of the fork's newest other version, and the game folder.
        public static async Task<InstallRecord> InstallRelease(string repo, ReleaseInfo rel, string gameDir, IProgress<(string text, double frac)> progress, CancellationToken ct)
        {
            var asset = rel.Pick() ?? throw new InvalidOperationException($"{rel.Tag} has no {Gpu.Label} download for Windows.");
            var dir = Store.VersionDir(repo, rel.Tag);
            if (Store.IsInstalled(repo, rel.Tag)) throw new InvalidOperationException($"{rel.Tag} is already installed.");
            var work = Path.Combine(Path.GetTempPath(), "scarlet-install", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(work);
            try
            {
                var file = Path.Combine(work, Store.Safe(asset.Name));
                await GitHub.FillSums(rel);
                await Download(asset, file, $"{rel.Tag}", progress, ct);
                if (asset.Sha256 != null)
                {
                    progress.Report(("Checking the download's SHA-256", 0.86));
                    var sha = FullSha(file);
                    if (sha != asset.Sha256) throw new InvalidOperationException($"The download does not match the release's checksum; nothing was installed.");
                }
                var stage = Path.Combine(work, "stage");
                Directory.CreateDirectory(stage);
                if (file.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                {
                    progress.Report(("Unpacking", 0.9));
                    ZipFile.ExtractToDirectory(file, stage);
                }
                else File.Move(file, Path.Combine(stage, asset.Name));

                progress.Report(("Installing", 0.95));
                var rec = new InstallRecord { Repo = repo, Tag = rel.Tag, Asset = asset.Name, Source = "release", InstalledAt = DateTime.Now };
                var larpRoot = FindLarpRoot(stage);
                if (larpRoot != null)
                {
                    MoveDir(larpRoot, dir);
                    rec.Kind = "larp";
                    rec.Exe = Path.Combine("bin", "larp.exe");
                    PrepareLarp(repo, dir, gameDir);
                }
                else
                {
                    var root = SingleChild(stage);
                    var exe = MainExe(root, repo) ?? throw new InvalidOperationException("The download has no program in it.");
                    MoveDir(root, dir);
                    rec.Kind = "exe";
                    rec.Exe = Path.GetRelativePath(root, exe);
                    rec.LaunchArgs = "run \"{game}\" --execute";
                }
                rec.Dir = dir;
                rec.Sha256 = FullSha(rec.ExePath);
                rec.Save();
                // Builds on larp's engine that ship as a bare exe (MiniXS) fetch AMD FSR and the D3D12 runtime themselves.
                if (rec.Kind == "exe" && ExeEngine.OfExe(rec.ExePath) == "larp" && ExeEngine.CanFetch(rec.ExePath))
                {
                    progress.Report((Gpu.Nvidia ? "Downloading DLSS, FSR and the DirectX 12 runtime" : "Downloading AMD FSR and the DirectX 12 runtime", 0.97));
                    try { await ExeEngine.FetchComponents(rec.ExePath); } catch { }
                }
                progress.Report(($"Installed {rel.Tag}", 1));
                return rec;
            }
            catch
            {
                try { if (Directory.Exists(dir) && !File.Exists(Path.Combine(dir, InstallRecord.FileName))) Directory.Delete(dir, true); } catch { }
                throw;
            }
            finally
            {
                try { Directory.Delete(work, true); } catch { }
            }
        }

        /// Clones the repository (at a tag, or its newest commit) and builds it with cargo.
        public static async Task<InstallRecord> BuildFromSource(string repo, string tag, IProgress<(string text, double frac)> progress, CancellationToken ct)
        {
            if (!OnPath("git.exe")) throw new InvalidOperationException("Building needs Git (winget install Git.Git).");
            if (!OnPath("cargo.exe")) throw new InvalidOperationException("Building needs Rust (winget install Rustlang.Rustup).");
            var label = tag ?? "source-" + DateTime.Now.ToString("yyyyMMdd-HHmm");
            var dir = Store.VersionDir(repo, label);
            if (Store.IsInstalled(repo, label)) throw new InvalidOperationException($"{label} is already installed.");
            Directory.CreateDirectory(dir);
            var src = Path.Combine(dir, "src");
            try
            {
                progress.Report(($"Cloning {repo}", 0.05));
                var cloneArgs = tag == null ? $"clone --depth 1 {GitHub.Web(repo)}.git src" : $"clone --depth 1 --branch \"{tag}\" {GitHub.Web(repo)}.git src";
                await Run("git", cloneArgs, dir, line => progress.Report(("git: " + line, 0.1)), ct);
                var commit = "";
                await Run("git", "rev-parse --short HEAD", src, line => commit = line.Trim(), ct);
                progress.Report(("Building with cargo (this takes several minutes)", 0.15));
                int n = 0;
                await Run("cargo", "build --release", src, line =>
                {
                    n++;
                    var t = line.Trim();
                    if (t.StartsWith("Compiling") || t.StartsWith("Finished") || t.StartsWith("error")) progress.Report(("cargo: " + t, Math.Min(0.95, 0.15 + n / 1200.0)));
                }, ct);
                var rel = Path.Combine(src, "target", "release");
                var exe = MainExe(rel, repo, topOnly: true) ?? throw new InvalidOperationException("cargo finished but made no program.");
                var rec = new InstallRecord
                {
                    Repo = repo, Tag = label + (commit.Length > 0 && tag == null ? $"-{commit}" : ""), Kind = "exe", Source = "source",
                    Exe = Path.GetRelativePath(dir, exe), InstalledAt = DateTime.Now, LaunchArgs = "run \"{game}\" --execute", Dir = dir,
                };
                rec.Sha256 = FullSha(exe);
                rec.Save();
                progress.Report(($"Built {rec.Tag}", 1));
                return rec;
            }
            catch
            {
                try { Directory.Delete(dir, true); } catch { }
                throw;
            }
        }

        static async Task Download(Asset asset, string file, string label, IProgress<(string, double)> progress, CancellationToken ct)
        {
            using var resp = await Net.Http.GetAsync(asset.Url, HttpCompletionOption.ResponseHeadersRead, ct);
            resp.EnsureSuccessStatusCode();
            var total = resp.Content.Headers.ContentLength ?? asset.Size;
            using var src = await resp.Content.ReadAsStreamAsync(ct);
            using var dst = File.Create(file);
            var buf = new byte[1 << 16];
            long got = 0; int n; var last = DateTime.MinValue;
            while ((n = await src.ReadAsync(buf, ct)) > 0)
            {
                await dst.WriteAsync(buf.AsMemory(0, n), ct);
                got += n;
                if (DateTime.Now - last > TimeSpan.FromMilliseconds(250))
                {
                    last = DateTime.Now;
                    progress.Report(($"Downloading {label}  ·  {got / 1048576.0:0} / {total / 1048576.0:0} MB", total > 0 ? 0.85 * got / total : 0.1));
                }
            }
        }

        /// A larp package: the fork's data\ and cache\ one folder up (shared by its versions), options.ini carried
        /// over from the newest other version, our HDR option lines in launch.ps1, and the game folder.
        public static void PrepareLarp(string repo, string dir, string gameDir)
        {
            var fork = Store.ForkDir(repo);
            Directory.CreateDirectory(Path.Combine(fork, "data"));
            Directory.CreateDirectory(Path.Combine(fork, "cache"));
            var previous = Store.Installed(repo).Where(r => r.Kind == "larp" && !string.Equals(r.Dir, dir, StringComparison.OrdinalIgnoreCase)).FirstOrDefault();
            if (previous != null && File.Exists(Path.Combine(previous.Dir, "options.ini")))
            {
                var ini = Path.Combine(dir, "options.ini");
                if (File.Exists(ini)) File.Copy(ini, ini + ".release", true);
                File.Copy(Path.Combine(previous.Dir, "options.ini"), ini, true);
            }
            PatchLaunchHdr(Path.Combine(dir, "bin", "launch.ps1"));
            if (previous != null) Mods.CarryOver(previous.Dir, dir);
            if (!string.IsNullOrWhiteSpace(gameDir)) File.WriteAllText(Path.Combine(dir, "game-dir.txt"), gameDir + "\r\n", new UTF8Encoding(false));
        }

        static string FindLarpRoot(string dir)
        {
            if (File.Exists(Path.Combine(dir, "bin", "larp.exe"))) return dir;
            foreach (var d in Directory.GetDirectories(dir))
            {
                var r = FindLarpRoot(d);
                if (r != null) return r;
            }
            return null;
        }

        static string SingleChild(string dir)
        {
            while (Directory.GetFiles(dir).Length == 0 && Directory.GetDirectories(dir).Length == 1) dir = Directory.GetDirectories(dir)[0];
            return dir;
        }

        /// The program to start: a known name, else the biggest .exe (installers and helpers left out).
        static string MainExe(string dir, string repo, bool topOnly = false)
        {
            if (!Directory.Exists(dir)) return null;
            var exes = Directory.GetFiles(dir, "*.exe", topOnly ? SearchOption.TopDirectoryOnly : SearchOption.AllDirectories)
                .Where(f => !Regex.IsMatch(Path.GetFileName(f), @"setup|install|unins|vc_?redist|crash|helper|build-script|deps", RegexOptions.IgnoreCase)).ToList();
            var repoName = repo.Split('/').Last().ToLowerInvariant();
            foreach (var want in new[] { "victory", "larp", repoName, "victory-amd" })
            {
                var hit = exes.FirstOrDefault(f => Path.GetFileNameWithoutExtension(f).Equals(want, StringComparison.OrdinalIgnoreCase));
                if (hit != null) return hit;
            }
            return exes.OrderByDescending(f => new FileInfo(f).Length).FirstOrDefault();
        }

        static void MoveDir(string from, string to)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(to));
            if (Directory.Exists(to)) Directory.Delete(to, true);
            try { Directory.Move(from, to); }
            catch (IOException)
            {
                foreach (var f in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
                {
                    var d = Path.Combine(to, Path.GetRelativePath(from, f));
                    Directory.CreateDirectory(Path.GetDirectoryName(d));
                    File.Copy(f, d, true);
                }
            }
        }

        static bool OnPath(string exe) =>
            (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';').Any(p => { try { return File.Exists(Path.Combine(p.Trim(), exe)); } catch { return false; } })
            || File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".cargo", "bin", exe));

        static async Task Run(string exe, string args, string cwd, Action<string> line, CancellationToken ct)
        {
            if (exe == "cargo" && !OnPath("cargo.exe")) exe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".cargo", "bin", "cargo.exe");
            var psi = new ProcessStartInfo(exe, args) { WorkingDirectory = cwd, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            using var p = new Process { StartInfo = psi };
            var tail = new Queue<string>();
            void On(string s) { if (s == null) return; lock (tail) { tail.Enqueue(s); if (tail.Count > 12) tail.Dequeue(); } line(s); }
            p.OutputDataReceived += (o, e) => On(e.Data);
            p.ErrorDataReceived += (o, e) => On(e.Data);
            p.Start();
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();
            using (ct.Register(() => { try { p.Kill(true); } catch { } }))
                await p.WaitForExitAsync(ct);
            if (p.ExitCode != 0)
            {
                string last; lock (tail) last = string.Join(" | ", tail.Where(t => t.Trim().Length > 0).TakeLast(3));
                throw new InvalidOperationException($"{Path.GetFileName(exe)} failed (exit {p.ExitCode}): {last}");
            }
        }

        public static void Uninstall(InstallRecord rec)
        {
            if (rec?.Dir == null || !rec.Dir.StartsWith(Store.Root, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Not a Ember install.");
            ForceDelete(rec.Dir);
        }

        /// Deletes a folder under Ember's forks\ folder, read-only files included (git's object files are).
        public static void ForceDelete(string dir)
        {
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return;
            var full = Path.GetFullPath(dir);
            if (!full.StartsWith(Store.Root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Refusing to delete outside Ember's forks folder: " + full);
            // Junctions (shared cache folders) are removed as links: what they point to is never entered or deleted.
            var noLinks = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true };
            foreach (var d in Directory.EnumerateDirectories(full, "*", SearchOption.AllDirectories).Where(d => (File.GetAttributes(d) & FileAttributes.ReparsePoint) != 0).ToList())
                try { Directory.Delete(d, false); } catch { }
            foreach (var f in Directory.EnumerateFiles(full, "*", noLinks))
                try { File.SetAttributes(f, FileAttributes.Normal); } catch { }
            Directory.Delete(full, true);
        }

        /// Adds the hdr, hdr_paper_white and hdr_max_nits options to a larp package's launch.ps1.
        public static void PatchLaunchHdr(string path)
        {
            if (!File.Exists(path)) return;
            var s = File.ReadAllText(path);
            if (s.Contains("$env:LARP_HDR = '1'")) return;
            var nl = s.Contains("\r\n") ? "\r\n" : "\n";
            var table = Regex.Match(s, @"(\$opt\s*=\s*@\{.*?)(\s*\})", RegexOptions.Singleline);
            var anchor = "if ($opt['fg_hudless'] -eq 'off') { $env:LARP_FG_HUDLESS = '0' }";
            if (!table.Success || !s.Contains(anchor)) return;
            s = s.Substring(0, table.Groups[1].Index + table.Groups[1].Length) + "; hdr = 'off'; hdr_paper_white = 'default'; hdr_max_nits = 'default'" + s.Substring(table.Groups[2].Index);
            s = s.Replace(anchor, anchor + nl +
                "if ($opt['hdr'] -notin 'off', 'on') { throw \"${ini}: hdr is off or on, not $($opt['hdr'])\" }" + nl +
                "if ($opt['hdr'] -eq 'on') { $env:LARP_HDR = '1' }" + nl +
                "if ($opt['hdr_paper_white'] -ne 'default') { $env:LARP_HDR_PAPER_WHITE = $opt['hdr_paper_white'] }" + nl +
                "if ($opt['hdr_max_nits'] -ne 'default') { $env:LARP_HDR_MAX_NITS = $opt['hdr_max_nits'] }");
            File.WriteAllText(path, s);
        }
    }

    // ---------------- PortWatch ----------------

    public class PwBuild
    {
        public string Name, Repo, Status, Rt, Reached;
        public double Score = -1, Fps = -1, Crashes = -1, Works = -1, Vram = -1, Ram = -1, FpsLo = -1, FpsHi = -1, AmdFps = -1, NvFps = -1;
        public int Testers, Reports, AmdReports, NvReports;
        public List<string> Vendors = new List<string>(), Oses = new List<string>();
        /// Reports and fps from cards of this mode's vendor (`Gpu`).
        public int GpuReports => Gpu.Nvidia ? NvReports : AmdReports;
        public double GpuFps => Gpu.Nvidia ? NvFps : AmdFps;
        /// Whether Discover lists it in this mode. AMD: named for AMD, or run on AMD cards and not named for
        /// NVIDIA. NVIDIA: not named for AMD, and run on NVIDIA cards (or on no AMD card yet).
        /// Builds Ember no longer lists on Discover (installed copies keep working and keep their stats).
        static readonly HashSet<string> Delisted = new(StringComparer.OrdinalIgnoreCase) { "wagnur/Project-Kovak" };
        public bool ForGpu
        {
            get
            {
                if (Repo != null && Delisted.Contains(Repo)) return false;
                var n = (Name ?? "") + " " + (Repo ?? "");
                return Gpu.Nvidia
                    ? !Gpu.IsAmdName(n) && (NvReports > 0 || AmdReports == 0)
                    : Gpu.IsAmdName(n) || (AmdReports > 0 && !Gpu.IsNvidiaName(n));
            }
        }
    }

    public class PwData
    {
        public DateTime Updated;
        public int Testers, Reports;
        public string Reference;
        public List<PwBuild> Builds = new List<PwBuild>();
    }

    public static class PortWatch
    {
        public const string Site = "https://portwatch-vi.xyz/";
        const string DataUrl = "https://portwatch-vi.xyz/data/community.json";

        public static async Task<PwData> Fetch()
        {
            var json = await Net.Http.GetStringAsync(DataUrl + "?t=" + DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var d = new PwData();
            if (root.TryGetProperty("updated", out var u) && u.ValueKind == JsonValueKind.String && DateTime.TryParse(u.GetString(), out var dt)) d.Updated = dt.ToLocalTime();
            if (root.TryGetProperty("reference", out var rf) && rf.ValueKind == JsonValueKind.String) d.Reference = rf.GetString();
            if (root.TryGetProperty("totals", out var t)) { d.Testers = Int(t, "testers"); d.Reports = Int(t, "reports"); }
            if (root.TryGetProperty("builds", out var builds) && builds.ValueKind == JsonValueKind.Object)
                foreach (var prop in builds.EnumerateObject())
                {
                    var b = prop.Value;
                    var pb = new PwBuild
                    {
                        Name = Str(b, "name") ?? prop.Name, Repo = GitHub.Normalize(Str(b, "repo")), Status = Str(b, "status"), Rt = Str(b, "rt"),
                        Testers = Int(b, "testers"), Reports = Int(b, "reports"), Crashes = Num(b, "crashesPerHour"), Works = Num(b, "worksShare"),
                    };
                    if (b.TryGetProperty("lab", out var lab) && lab.ValueKind == JsonValueKind.Object) { pb.Score = Num(lab, "score"); pb.Reached = Str(lab, "reached"); }
                    if (b.TryGetProperty("gta", out var g) && g.ValueKind == JsonValueKind.Object) { pb.Fps = Num(g, "fps"); pb.Vram = Num(g, "vramGb"); pb.Ram = Num(g, "ramGb"); }
                    if (b.TryGetProperty("fpsRange", out var fr) && fr.ValueKind == JsonValueKind.Array && fr.GetArrayLength() == 2)
                    {
                        pb.FpsLo = fr[0].ValueKind == JsonValueKind.Number ? fr[0].GetDouble() : -1;
                        pb.FpsHi = fr[1].ValueKind == JsonValueKind.Number ? fr[1].GetDouble() : -1;
                    }
                    if (b.TryGetProperty("byVendor", out var bv) && bv.ValueKind == JsonValueKind.Object)
                    {
                        pb.Vendors = bv.EnumerateObject().Where(x => x.Value.ValueKind == JsonValueKind.Object && Int(x.Value, "reports") > 0).Select(x => x.Name).ToList();
                        if (bv.TryGetProperty("AMD", out var amd) && amd.ValueKind == JsonValueKind.Object) { pb.AmdReports = Int(amd, "reports"); pb.AmdFps = Num(amd, "fps"); }
                        if (bv.TryGetProperty("NVIDIA", out var nv) && nv.ValueKind == JsonValueKind.Object) { pb.NvReports = Int(nv, "reports"); pb.NvFps = Num(nv, "fps"); }
                    }
                    if (b.TryGetProperty("byOs", out var bo) && bo.ValueKind == JsonValueKind.Object)
                        pb.Oses = bo.EnumerateObject().Where(x => x.Value.ValueKind == JsonValueKind.Object && Int(x.Value, "reports") > 0).Select(x => x.Name).ToList();
                    d.Builds.Add(pb);
                }
            return d;
        }

        static string Str(JsonElement e, string k) => e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        static double Num(JsonElement e, string k) => e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : -1;
        static int Int(JsonElement e, string k) => e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number ? (int)v.GetDouble() : 0;
    }
}
