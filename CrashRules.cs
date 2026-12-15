using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace Ember
{
    /// The crash explainer's rules (crash-rules.json in Ember's repository): the known reasons a build stops, and
    /// the builds made for NVIDIA cards only. Ember ships a copy, and fetches the newest at startup (only when it
    /// changed: ETag), so a new cause reaches everyone without a new Ember. A fetched file that doesn't read, or is
    /// older than the copy inside Ember, is ignored.
    public static class CrashRules
    {
        public sealed class Rule
        {
            [JsonPropertyName("id")] public string Id { get; set; }
            [JsonPropertyName("title")] public string Title { get; set; }
            [JsonPropertyName("text")] public string Text { get; set; }
            [JsonPropertyName("textNoAlt")] public string TextNoAlt { get; set; }
            [JsonPropertyName("codes")] public List<string> Codes { get; set; }
            [JsonPropertyName("maxSeconds")] public double MaxSeconds { get; set; }
            [JsonPropertyName("log")] public string Log { get; set; }
            [JsonPropertyName("gpu")] public string Gpu { get; set; }
            [JsonPropertyName("nvidiaBuild")] public bool NvidiaBuild { get; set; }
            [JsonPropertyName("action")] public string Action { get; set; }
            [JsonPropertyName("actionLabel")] public string ActionLabel { get; set; }
            [JsonPropertyName("value")] public string Value { get; set; }
        }

        public sealed class Set
        {
            [JsonPropertyName("version")] public int Version { get; set; }
            [JsonPropertyName("nvidiaOnly")] public Dictionary<string, string> NvidiaOnly { get; set; }
            [JsonPropertyName("rules")] public List<Rule> Rules { get; set; }
        }

        const string Url = "https://raw.githubusercontent.com/HeavyFeetDev/ember-launcher/main/crash-rules.json";
        static string CacheFile => Path.Combine(AppContext.BaseDirectory, "crash-rules.json");
        static string EtagFile => CacheFile + ".etag";

        static Set builtIn, current;
        /// Where the rules in use came from, for the window's footnote.
        public static string Source { get; private set; } = "built in";

        static Set Parse(string json)
        {
            var s = JsonSerializer.Deserialize<Set>(json);
            if (s?.Rules == null || s.Rules.Count == 0 || s.Rules.Any(r => string.IsNullOrWhiteSpace(r.Title) || string.IsNullOrWhiteSpace(r.Text))) return null;
            s.NvidiaOnly = new Dictionary<string, string>(s.NvidiaOnly ?? new(), StringComparer.OrdinalIgnoreCase);
            return s;
        }

        static Set BuiltIn()
        {
            if (builtIn != null) return builtIn;
            try
            {
                using var r = new StreamReader(typeof(CrashRules).Assembly.GetManifestResourceStream("crash-rules.json"));
                builtIn = Parse(r.ReadToEnd());
            }
            catch { }
            return builtIn ??= new Set { Version = 0, Rules = new(), NvidiaOnly = new(StringComparer.OrdinalIgnoreCase) };
        }

        /// The rules in use: the newest that reads, of the fetched copy and the one inside Ember.
        public static Set Current
        {
            get
            {
                if (current != null) return current;
                var b = BuiltIn();
                try
                {
                    if (File.Exists(CacheFile) && Parse(File.ReadAllText(CacheFile)) is { } c && c.Version >= b.Version) { Source = "updated from GitHub"; return current = c; }
                }
                catch { }
                Source = "built in";
                return current = b;
            }
        }

        /// At startup: fetches the rules when they changed since the last time. Quiet on any failure.
        public static async Task Refresh()
        {
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, Url);
                if (File.Exists(EtagFile) && File.Exists(CacheFile)) req.Headers.TryAddWithoutValidation("If-None-Match", File.ReadAllText(EtagFile).Trim());
                using var resp = await Net.Http.SendAsync(req);
                if (resp.StatusCode == System.Net.HttpStatusCode.NotModified || !resp.IsSuccessStatusCode) return;
                var json = await resp.Content.ReadAsStringAsync();
                if (json.Length > 512 * 1024 || Parse(json) is not { } s || s.Version < BuiltIn().Version) return;
                File.WriteAllText(CacheFile + ".part", json);
                File.Move(CacheFile + ".part", CacheFile, true);
                if (resp.Headers.ETag != null) File.WriteAllText(EtagFile, resp.Headers.ETag.ToString());
                current = null;
            }
            catch { }
        }

        public static bool NvidiaOnly(string repo) => repo != null && Current.NvidiaOnly.ContainsKey(repo);
        public static string AmdForkOf(string repo) => repo != null && Current.NvidiaOnly.TryGetValue(repo, out var a) ? a : null;

        /// The first rule that explains this run's end: its exit code, how long it ran, the end of its log.
        public static Rule Match(int exitCode, double seconds, IReadOnlyList<string> log, string repo, bool nvidiaMode)
        {
            uint code = unchecked((uint)exitCode);
            foreach (var r in Current.Rules)
            {
                if (r.Gpu == "amd" && nvidiaMode || r.Gpu == "nvidia" && !nvidiaMode) continue;
                if (r.NvidiaBuild && !Ember.Gpu.NvidiaOnly(repo)) continue;
                bool byCode = r.Codes != null && r.Codes.Any(c => TryCode(c, out var v) && v == code) && (r.MaxSeconds <= 0 || seconds <= r.MaxSeconds);
                if (byCode || LogMatches(r.Log, log)) return r;
            }
            return null;
        }

        static bool TryCode(string s, out uint v)
        {
            v = 0; s = s?.Trim();
            if (string.IsNullOrEmpty(s)) return false;
            if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) return uint.TryParse(s.Substring(2), System.Globalization.NumberStyles.HexNumber, null, out v);
            if (int.TryParse(s, out int i)) { v = unchecked((uint)i); return true; }
            return false;
        }

        static bool LogMatches(string pattern, IReadOnlyList<string> log)
        {
            if (string.IsNullOrWhiteSpace(pattern) || log == null || log.Count == 0) return false;
            try
            {
                // Rules come from the network: a time limit, so a bad pattern can't hang Ember.
                var re = new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(250));
                return log.Any(l => re.IsMatch(l));
            }
            catch { return false; }
        }
    }
}
