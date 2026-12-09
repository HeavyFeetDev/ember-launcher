using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Ember
{
    /// Ember's own updates from its GitHub releases. A newer release is downloaded in the background, checked
    /// against GitHub's SHA-256, and staged in update\. The swap happens when Ember starts (or on "Restart to
    /// update"): the running Ember.exe is renamed to Ember.old.exe (Windows allows renaming a running program),
    /// the new one takes its name, and it is started.
    public static class SelfUpdate
    {
        public const string Repo = "HeavyFeetDev/ember-launcher";
        public const string Support = "https://buymeacoffee.com/emberlauncher";

        public class Info
        {
            public Version Version;
            public string Tag, AssetUrl, Sha256, HtmlUrl;
            public long Size;
        }

        public static Version Current
        {
            get
            {
                var v = Assembly.GetExecutingAssembly().GetName().Version ?? new Version(0, 0);
                return new Version(v.Major, v.Minor, Math.Max(0, v.Build));
            }
        }

        static string Exe => Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "Ember.exe");
        static string Dir => AppContext.BaseDirectory;
        static string Stage => Path.Combine(Dir, "update");
        static string StagedExe => Path.Combine(Stage, "Ember.exe");
        static string StagedVersion => Path.Combine(Stage, "version.txt");
        static string OldExe => Path.Combine(Dir, "Ember.old.exe");

        /// Only a real Ember.exe updates itself (not a development build run from bin\ or via dotnet).
        public static bool Supported =>
            Path.GetFileName(Exe).Equals("Ember.exe", StringComparison.OrdinalIgnoreCase)
            && !Dir.Replace('/', '\\').Contains(@"\bin\", StringComparison.OrdinalIgnoreCase);

        public static Version Parse(string tag)
        {
            var m = Regex.Match(tag ?? "", @"(\d+)\.(\d+)(?:\.(\d+))?");
            return m.Success ? new Version(int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value), m.Groups[3].Success ? int.Parse(m.Groups[3].Value) : 0) : null;
        }

        /// The latest full release, or null when there is none or it has no Windows zip.
        public static async Task<Info> Check()
        {
            var req = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{Repo}/releases/latest");
            req.Headers.Accept.ParseAdd("application/vnd.github+json");
            using var resp = await Net.Http.SendAsync(req);
            if ((int)resp.StatusCode == 404) return null;
            resp.EnsureSuccessStatusCode();
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            var r = doc.RootElement;
            var tag = r.GetProperty("tag_name").GetString();
            var info = new Info { Tag = tag, Version = Parse(tag), HtmlUrl = r.TryGetProperty("html_url", out var h) ? h.GetString() : null };
            if (info.Version == null) return null;
            foreach (var a in r.GetProperty("assets").EnumerateArray())
            {
                var name = a.GetProperty("name").GetString() ?? "";
                if (!Regex.IsMatch(name, @"^Ember-.*win-x64\.zip$", RegexOptions.IgnoreCase)) continue;
                info.AssetUrl = a.GetProperty("browser_download_url").GetString();
                info.Size = a.TryGetProperty("size", out var s) ? s.GetInt64() : 0;
                info.Sha256 = a.TryGetProperty("digest", out var d) && d.ValueKind == JsonValueKind.String ? d.GetString().Replace("sha256:", "").ToUpperInvariant() : null;
            }
            return info.AssetUrl == null ? null : info;
        }

        public static Version Staged()
        {
            try { return File.Exists(StagedExe) && File.Exists(StagedVersion) ? Parse(File.ReadAllText(StagedVersion)) : null; }
            catch { return null; }
        }

        /// Downloads and checks a release, and leaves its Ember.exe in update\ for the next start.
        public static async Task Download(Info info, IProgress<double> progress, CancellationToken ct)
        {
            Directory.CreateDirectory(Stage);
            var zip = Path.Combine(Stage, "package.zip");
            using (var resp = await Net.Http.GetAsync(info.AssetUrl, HttpCompletionOption.ResponseHeadersRead, ct))
            {
                resp.EnsureSuccessStatusCode();
                var total = resp.Content.Headers.ContentLength ?? info.Size;
                using var src = await resp.Content.ReadAsStreamAsync(ct);
                using var dst = File.Create(zip);
                var buf = new byte[1 << 16];
                long got = 0; int n;
                while ((n = await src.ReadAsync(buf, ct)) > 0)
                {
                    await dst.WriteAsync(buf.AsMemory(0, n), ct);
                    got += n;
                    if (total > 0) progress?.Report((double)got / total);
                }
            }
            if (info.Sha256 != null && Installer.FullSha(zip) != info.Sha256)
            {
                File.Delete(zip);
                throw new InvalidOperationException("The download does not match GitHub's checksum.");
            }
            using (var archive = ZipFile.OpenRead(zip))
            {
                var entry = archive.Entries.FirstOrDefault(e => e.Name.Equals("Ember.exe", StringComparison.OrdinalIgnoreCase))
                            ?? throw new InvalidOperationException("The release has no Ember.exe.");
                entry.ExtractToFile(StagedExe, true);
            }
            File.Delete(zip);
            File.WriteAllText(StagedVersion, info.Version.ToString());
        }

        /// At start: when a newer Ember is staged, put it in place and start it. True means: quit now.
        public static bool ApplyStaged(string args)
        {
            try
            {
                var staged = Staged();
                if (!Supported || staged == null) return false;
                if (staged <= Current) { Directory.Delete(Stage, true); return false; }
                if (File.Exists(OldExe)) File.Delete(OldExe);
                File.Move(Exe, OldExe);
                try { File.Move(StagedExe, Exe); }
                catch { File.Move(OldExe, Exe); throw; }
                try { Directory.Delete(Stage, true); } catch { }
                Process.Start(new ProcessStartInfo(Exe, args ?? "") { UseShellExecute = false, WorkingDirectory = Dir });
                return true;
            }
            catch { return false; }
        }

        /// The previous Ember.exe, left beside the new one by the swap.
        public static void Cleanup()
        {
            for (int i = 0; i < 10 && File.Exists(OldExe); i++)
            {
                try { File.Delete(OldExe); }
                catch { Thread.Sleep(300); }
            }
        }
    }
}
