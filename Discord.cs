using System;
using System.IO;
using System.Linq;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Ember
{
    /// Discord Rich Presence over Discord's local IPC pipe (\\.\pipe\discord-ipc-N). No library, no network:
    /// the Discord app on this PC shows the activity. Needs the Application ID of a Discord application whose
    /// Rich Presence art has an image with the key "ember".
    public sealed class DiscordPresence : IDisposable
    {
        public string AppId { get; private set; }
        public bool Connected { get; private set; }
        public string Status { get; private set; } = "Off";

        object pending;           // the activity to show (null = clear)
        bool dirty;
        readonly object gate = new object();
        readonly CancellationTokenSource cts = new CancellationTokenSource();
        NamedPipeClientStream pipe;
        Task loop;

        public event Action StatusChanged;

        /// The picture Discord shows: the Rich Presence art named "ember" if the application has it, else the
        /// application's own icon by URL (Discord accepts image URLs), looked up once from Discord's public API.
        string image = "ember";
        bool imageResolved;

        async Task ResolveImage(string id)
        {
            try
            {
                using var http = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(10) };
                http.DefaultRequestHeaders.UserAgent.ParseAdd("Ember-Launcher/2.0");
                var assets = await http.GetStringAsync($"https://discord.com/api/v10/oauth2/applications/{id}/assets");
                if (assets.Contains("\"name\": \"ember\"") || assets.Contains("\"name\":\"ember\"")) { image = "ember"; imageResolved = true; return; }
                using var doc = JsonDocument.Parse(await http.GetStringAsync($"https://discord.com/api/v10/applications/{id}/rpc"));
                if (doc.RootElement.TryGetProperty("icon", out var icon) && icon.ValueKind == JsonValueKind.String)
                    image = $"https://cdn.discordapp.com/app-icons/{id}/{icon.GetString()}.png?size=512";
                imageResolved = true;
                try { File.AppendAllText(Path.Combine(AppContext.BaseDirectory, "discord.log"), $"{DateTime.Now:HH:mm:ss} image {image}{Environment.NewLine}"); } catch { }
            }
            catch { }
        }

        /// Whether the Discord app is running on this PC (its local pipe is open). No connection is made.
        public static bool DiscordRunning()
        {
            try { return Directory.GetFiles(@"\\.\pipe\").Any(f => f.Contains("discord-ipc-", StringComparison.OrdinalIgnoreCase)); }
            catch { return false; }
        }

        public void Start(string appId)
        {
            lock (gate)
            {
                if (appId == AppId && loop != null) return;
                AppId = appId;
                dirty = true;
            }
            Drop();
            loop ??= Task.Run(Run);
        }

        public void Stop()
        {
            lock (gate) { AppId = null; dirty = true; }
            Drop();
            SetStatus(false, "Off");
        }

        /// What to show. Null clears the activity.
        public void Set(string details, string state, DateTime? started, string smallText = null, string buttonLabel = null, string buttonUrl = null)
        {
            var assets = new System.Collections.Generic.Dictionary<string, object>
            {
                ["large_image"] = image,
                ["large_text"] = $"Ember · {Gpu.Label} compatibility launcher",
            };
            if (smallText != null) { assets["small_text"] = smallText; }
            var activity = new System.Collections.Generic.Dictionary<string, object>
            {
                ["details"] = Clip(details),
                ["state"] = Clip(state),
                ["assets"] = assets,
            };
            if (started.HasValue) activity["timestamps"] = new { start = new DateTimeOffset(started.Value).ToUnixTimeSeconds() };
            // Up to two buttons (Discord's limit): the fork's page when there is one, and the support link.
            var buttons = new System.Collections.Generic.List<object>();
            if (buttonLabel != null && buttonUrl != null && buttonUrl.StartsWith("https://")) buttons.Add(new { label = Clip(buttonLabel, 31), url = buttonUrl });
            buttons.Add(new { label = "☕ Buy me a coffee", url = SelfUpdate.Support });
            activity["buttons"] = buttons;
            lock (gate) { pending = activity; dirty = true; }
        }

        public void Clear() { lock (gate) { pending = null; dirty = true; } }

        static string Clip(string s, int max = 127) => string.IsNullOrEmpty(s) ? null : s.Length <= max ? (s.Length < 2 ? s + " " : s) : s.Substring(0, max - 1) + "…";

        async Task Run()
        {
            while (!cts.IsCancellationRequested)
            {
                string id; lock (gate) id = AppId;
                if (string.IsNullOrWhiteSpace(id)) { await Delay(1000); continue; }
                try
                {
                    if (!imageResolved)
                    {
                        await ResolveImage(id);
                        if (imageResolved) lock (gate) { if (pending is System.Collections.Generic.Dictionary<string, object> a && a["assets"] is System.Collections.Generic.Dictionary<string, object> asg) asg["large_image"] = image; dirty = true; }
                    }
                    if (pipe == null || !pipe.IsConnected)
                    {
                        Connected = false;
                        if (!await Connect(id)) { SetStatus(false, "Discord is not running"); await Delay(15000); continue; }
                        SetStatus(true, "Connected");
                        lock (gate) dirty = true;
                    }
                    object act; bool send;
                    lock (gate) { send = dirty; act = pending; dirty = false; }
                    if (send)
                    {
                        var payload = new
                        {
                            cmd = "SET_ACTIVITY",
                            args = new { pid = Environment.ProcessId, activity = act },
                            nonce = Guid.NewGuid().ToString(),
                        };
                        await Write(1, JsonSerializer.Serialize(payload));
                        var (op, body) = await Read();
                        if (op == 2) throw new IOException("Discord closed the connection");
                        if (body != null && body.Contains("\"evt\":\"ERROR\""))
                        {
                            var msg = body.Contains("Invalid Client ID") || body.Contains("4000") ? "Discord rejected the Application ID" : "Discord reported an error";
                            SetStatus(true, msg);
                        }
                        else SetStatus(true, "Connected");
                    }
                    await Delay(1000);
                }
                catch (Exception)
                {
                    Drop();
                    SetStatus(false, "Reconnecting to Discord");
                    await Delay(5000);
                }
            }
        }

        async Task<bool> Connect(string id)
        {
            for (int i = 0; i < 10; i++)
            {
                var p = new NamedPipeClientStream(".", $"discord-ipc-{i}", PipeDirection.InOut, PipeOptions.Asynchronous);
                try
                {
                    await p.ConnectAsync(300, cts.Token);
                    pipe = p;
                    await Write(0, JsonSerializer.Serialize(new { v = 1, client_id = id }));
                    var (op, body) = await Read();
                    if (op == 1 && body != null && body.Contains("READY")) return true;
                    if (body != null && body.Contains("Invalid Client ID")) { SetStatus(false, "Discord rejected the Application ID"); }
                    Drop();
                    return false;
                }
                catch { p.Dispose(); pipe = null; }
            }
            return false;
        }

        async Task Write(int op, string json)
        {
            var data = Encoding.UTF8.GetBytes(json);
            var frame = new byte[8 + data.Length];
            BitConverter.GetBytes(op).CopyTo(frame, 0);
            BitConverter.GetBytes(data.Length).CopyTo(frame, 4);
            data.CopyTo(frame, 8);
            await pipe.WriteAsync(frame, cts.Token);
            await pipe.FlushAsync(cts.Token);
        }

        async Task<(int op, string body)> Read()
        {
            var head = new byte[8];
            await ReadExact(head);
            int op = BitConverter.ToInt32(head, 0), len = BitConverter.ToInt32(head, 4);
            if (len < 0 || len > 1 << 20) throw new IOException("bad frame");
            var body = new byte[len];
            await ReadExact(body);
            return (op, Encoding.UTF8.GetString(body));
        }

        async Task ReadExact(byte[] buf)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cts.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            int got = 0;
            while (got < buf.Length)
            {
                int n = await pipe.ReadAsync(buf.AsMemory(got), timeout.Token);
                if (n == 0) throw new IOException("pipe closed");
                got += n;
            }
        }

        void Drop()
        {
            try { pipe?.Dispose(); } catch { }
            pipe = null;
            Connected = false;
        }

        void SetStatus(bool connected, string status)
        {
            Connected = connected;
            if (status == Status) return;
            Status = status;
            try { File.AppendAllText(Path.Combine(AppContext.BaseDirectory, "discord.log"), $"{DateTime.Now:HH:mm:ss} {status}{Environment.NewLine}"); } catch { }
            StatusChanged?.Invoke();
        }

        async Task Delay(int ms) { try { await Task.Delay(ms, cts.Token); } catch { } }

        public void Dispose()
        {
            try
            {
                if (pipe != null && pipe.IsConnected)
                {
                    lock (gate) { pending = null; }
                    Write(1, JsonSerializer.Serialize(new { cmd = "SET_ACTIVITY", args = new { pid = Environment.ProcessId, activity = (object)null }, nonce = Guid.NewGuid().ToString() })).Wait(500);
                }
            }
            catch { }
            cts.Cancel();
            Drop();
        }
    }
}
