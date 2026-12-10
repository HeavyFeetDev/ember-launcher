using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Ember
{
    /// Key art for a fork's header: a picture the user chose, else the first large landscape image in the fork's
    /// README on GitHub (downloaded once into forks\<fork>\art\). Images only come from GitHub's own hosts.
    public static class ForkArt
    {
        static readonly string[] Exts = { ".png", ".jpg", ".jpeg", ".webp" };
        static readonly HashSet<string> busy = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        static readonly Dictionary<string, (string a, string b, string bg0, string bg1)> palettes = new Dictionary<string, (string, string, string, string)>(StringComparer.OrdinalIgnoreCase);

        static string Dir(string repo) => Path.Combine(Store.ForkDir(repo), "art");

        /// The picture to show: the user's own (custom.*) wins over the README's (key.*). Null when there is none.
        public static string File(string repo)
        {
            if (string.IsNullOrEmpty(repo)) return null;
            var d = Dir(repo);
            if (!Directory.Exists(d)) return null;
            foreach (var name in new[] { "custom", "key" })
                foreach (var e in Exts)
                {
                    var f = Path.Combine(d, name + e);
                    if (System.IO.File.Exists(f)) return f;
                }
            return null;
        }

        /// The game's own splash screen (from its MicrosoftGame.config), read from the user's game folder; never copied.
        public static string GameArt(string gameDir)
        {
            try
            {
                if (string.IsNullOrEmpty(gameDir)) return null;
                var cfg = Path.Combine(gameDir, "MicrosoftGame.config");
                if (!System.IO.File.Exists(cfg)) return null;
                var m = Regex.Match(System.IO.File.ReadAllText(cfg), @"SplashScreenImage\s*=\s*""([^""]+)""");
                if (!m.Success) return null;
                var f = Path.GetFullPath(Path.Combine(gameDir, m.Groups[1].Value));
                return f.StartsWith(Path.GetFullPath(gameDir), StringComparison.OrdinalIgnoreCase) && System.IO.File.Exists(f) ? f : null;
            }
            catch { return null; }
        }

        public static bool HasCustom(string repo) => Exts.Any(e => System.IO.File.Exists(Path.Combine(Dir(repo), "custom" + e)));

        public static void SetCustom(string repo, string source)
        {
            var d = Dir(repo);
            Directory.CreateDirectory(d);
            ResetCustom(repo);
            var ext = Path.GetExtension(source).ToLowerInvariant();
            if (!Exts.Contains(ext)) ext = ".png";
            System.IO.File.Copy(source, Path.Combine(d, "custom" + ext), true);
            lock (palettes) palettes.Clear();
        }

        public static void ResetCustom(string repo)
        {
            foreach (var e in Exts) { var f = Path.Combine(Dir(repo), "custom" + e); if (System.IO.File.Exists(f)) System.IO.File.Delete(f); }
            lock (palettes) palettes.Clear();
        }

        /// Downloads the README's picture once (retried after a week when the README had none). Returns the file or null.
        public static async Task<string> Ensure(string repo)
        {
            var have = File(repo);
            if (have != null || string.IsNullOrEmpty(repo) || !repo.Contains('/')) return have;
            var d = Dir(repo);
            var none = Path.Combine(d, "none.txt");
            if (System.IO.File.Exists(none) && DateTime.Now - System.IO.File.GetLastWriteTime(none) < TimeSpan.FromDays(7)) return null;
            lock (busy) { if (!busy.Add(repo)) return null; }
            try
            {
                Directory.CreateDirectory(d);
                var req = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{repo}/readme");
                req.Headers.Accept.ParseAdd("application/vnd.github.raw");
                using var resp = await Net.Http.SendAsync(req);
                if (!resp.IsSuccessStatusCode) { if ((int)resp.StatusCode == 404) System.IO.File.WriteAllText(none, "no README"); return null; }
                var md = await resp.Content.ReadAsStringAsync();
                foreach (var url in Candidates(repo, md).Take(6))
                {
                    try
                    {
                        using var img = await Net.Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
                        if (!img.IsSuccessStatusCode) continue;
                        if (img.Content.Headers.ContentLength > 12_000_000) continue;
                        var bytes = await img.Content.ReadAsByteArrayAsync();
                        if (bytes.Length > 12_000_000 || bytes.Length < 20_000) continue;
                        var frame = BitmapDecoder.Create(new MemoryStream(bytes), BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad).Frames[0];
                        double ratio = (double)frame.PixelWidth / Math.Max(1, frame.PixelHeight);
                        if (frame.PixelWidth < 800 || ratio < 1.2 || ratio > 4) continue;
                        var ext = bytes.Length > 3 && bytes[0] == 0x89 && bytes[1] == 0x50 ? ".png" : bytes.Length > 2 && bytes[0] == 0xFF && bytes[1] == 0xD8 ? ".jpg" : ".png";
                        var path = Path.Combine(d, "key" + ext);
                        if (ext == ".png" && !(bytes[0] == 0x89))
                        {
                            // Another format (webp, gif): store it re-encoded as PNG so every Windows decoder reads it.
                            var enc = new PngBitmapEncoder(); enc.Frames.Add(frame);
                            using var fs = System.IO.File.Create(path); enc.Save(fs);
                        }
                        else System.IO.File.WriteAllBytes(path, bytes);
                        System.IO.File.WriteAllText(Path.Combine(d, "source.txt"), url + Environment.NewLine);
                        if (System.IO.File.Exists(none)) System.IO.File.Delete(none);
                        return path;
                    }
                    catch { }
                }
                System.IO.File.WriteAllText(none, "no large landscape picture in the README");
                return null;
            }
            catch { return null; }
            finally { lock (busy) busy.Remove(repo); }
        }

        /// Image links in a README, in order, as GitHub-hosted absolute URLs; badges and icons left out.
        static IEnumerable<string> Candidates(string repo, string md)
        {
            var found = new List<string>();
            foreach (Match m in Regex.Matches(md, @"!\[[^\]]*\]\(\s*<?([^)\s>]+)")) found.Add(m.Groups[1].Value);
            foreach (Match m in Regex.Matches(md, @"<img[^>]+src\s*=\s*[""']([^""']+)[""']", RegexOptions.IgnoreCase)) found.Add(m.Groups[1].Value);
            // Order by where each link sits in the README.
            found = found.Distinct().OrderBy(u => md.IndexOf(u, StringComparison.Ordinal)).ToList();
            foreach (var raw in found)
            {
                var u = raw.Trim();
                if (Regex.IsMatch(u, @"badge|shields\.io|\.svg(\?|$)|icon|logo|avatar|emoji|\.gif(\?|$)", RegexOptions.IgnoreCase)) continue;
                if (!u.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                    u = $"https://raw.githubusercontent.com/{repo}/HEAD/{u.TrimStart('.', '/')}";
                u = Regex.Replace(u, @"^https://github\.com/([^/]+/[^/]+)/blob/", "https://github.com/$1/raw/");
                if (!Uri.TryCreate(u, UriKind.Absolute, out var uri) || uri.Scheme != "https") continue;
                var host = uri.Host.ToLowerInvariant();
                if (host != "raw.githubusercontent.com" && host != "github.com" && host != "user-images.githubusercontent.com" && !host.EndsWith(".githubusercontent.com")) continue;
                yield return u;
            }
        }

        /// The picture, scaled for the header and frozen (no file lock).
        public static BitmapImage Load(string path)
        {
            var b = new BitmapImage();
            b.BeginInit();
            b.CacheOption = BitmapCacheOption.OnLoad;
            b.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            b.DecodePixelWidth = 1800;
            b.UriSource = new Uri(path);
            b.EndInit();
            b.Freeze();
            return b;
        }

        /// Header colours drawn from the picture: its two strongest hues for the glows, and a deep tone of the first
        /// for the background. Null for a picture without colour (then the fork's own palette stays).
        public static (string a, string b, string bg0, string bg1)? Palette(string path)
        {
            if (path == null) return null;
            var key = path + "|" + System.IO.File.GetLastWriteTimeUtc(path).Ticks;
            lock (palettes) if (palettes.TryGetValue(key, out var hit)) return hit;
            try
            {
                var b = new BitmapImage();
                b.BeginInit(); b.CacheOption = BitmapCacheOption.OnLoad; b.DecodePixelWidth = 72; b.UriSource = new Uri(path); b.EndInit();
                var src = new FormatConvertedBitmap(b, PixelFormats.Bgra32, null, 0);
                int w = src.PixelWidth, h = src.PixelHeight;
                var px = new byte[w * h * 4];
                src.CopyPixels(px, w * 4, 0);
                const int Bins = 24;
                var weight = new double[Bins];
                var sumR = new double[Bins]; var sumG = new double[Bins]; var sumB = new double[Bins];
                for (int i = 0; i < px.Length; i += 4)
                {
                    double r = px[i + 2] / 255.0, g = px[i + 1] / 255.0, bl = px[i] / 255.0;
                    var (hue, sat, val) = ToHsv(r, g, bl);
                    if (val < 0.18 || sat < 0.22) continue;
                    int bin = (int)(hue / 360.0 * Bins) % Bins;
                    double wgt = sat * val * val;
                    weight[bin] += wgt; sumR[bin] += r * wgt; sumG[bin] += g * wgt; sumB[bin] += bl * wgt;
                }
                int first = Array.IndexOf(weight, weight.Max());
                if (weight[first] <= 0) { lock (palettes) palettes[key] = default; return null; }
                int second = -1;
                for (int i = 0; i < Bins; i++)
                {
                    int dist = Math.Min(Math.Abs(i - first), Bins - Math.Abs(i - first));
                    if (dist >= 3 && weight[i] > weight[first] * 0.12 && (second < 0 || weight[i] > weight[second])) second = i;
                }
                (double h, double s, double v) Avg(int bin) => ToHsv(sumR[bin] / weight[bin], sumG[bin] / weight[bin], sumB[bin] / weight[bin]);
                var a = Avg(first);
                (double h, double s, double v) bb = second >= 0 ? Avg(second) : ((a.h + 35) % 360, a.s, a.v);
                string A = Hex(a.h, Math.Max(a.s, 0.62), Math.Max(a.v, 0.9));
                string B = Hex(bb.h, Math.Max(bb.s, 0.55), Math.Max(bb.v, 0.88));
                string bg0 = Hex(a.h, 0.55, 0.11), bg1 = Hex(a.h, 0.45, 0.08);
                var pal = (A, B, bg0, bg1);
                lock (palettes) palettes[key] = pal;
                return pal;
            }
            catch { return null; }
        }

        static (double h, double s, double v) ToHsv(double r, double g, double b)
        {
            double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b)), d = max - min;
            double h = d == 0 ? 0 : max == r ? 60 * (((g - b) / d) % 6) : max == g ? 60 * ((b - r) / d + 2) : 60 * ((r - g) / d + 4);
            if (h < 0) h += 360;
            return (h, max == 0 ? 0 : d / max, max);
        }

        static string Hex(double h, double s, double v)
        {
            s = Math.Min(1, s); v = Math.Min(1, v);
            double c = v * s, x = c * (1 - Math.Abs(h / 60 % 2 - 1)), m = v - c;
            var (r, g, b) = h < 60 ? (c, x, 0d) : h < 120 ? (x, c, 0d) : h < 180 ? (0d, c, x) : h < 240 ? (0d, x, c) : h < 300 ? (x, 0d, c) : (c, 0d, x);
            byte B(double t) => (byte)Math.Round((t + m) * 255);
            return $"#{B(r):X2}{B(g):X2}{B(b):X2}";
        }
    }
}
