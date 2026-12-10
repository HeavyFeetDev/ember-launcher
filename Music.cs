using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;

namespace Ember
{
    /// The launcher music: a short track built into Ember, handed to the sound card once and looped by Windows itself
    /// (waveOut with a looping buffer), so the loop has no seam and playing costs no CPU. Paused (not restarted) while a
    /// game runs or Ember is minimized or hidden; fades in when it starts or comes back. Off by default.
    public static class LauncherMusic
    {
        [StructLayout(LayoutKind.Sequential)] struct WaveFormat { public ushort Tag, Channels; public uint Rate, BytesPerSec; public ushort Align, Bits, Extra; }
        [StructLayout(LayoutKind.Sequential)] struct WaveHdr { public IntPtr Data; public uint Length, Recorded; public IntPtr User; public uint Flags, Loops; public IntPtr Next, Reserved; }
        [DllImport("winmm.dll")] static extern int waveOutOpen(out IntPtr h, int device, ref WaveFormat fmt, IntPtr cb, IntPtr inst, int flags);
        [DllImport("winmm.dll")] static extern int waveOutPrepareHeader(IntPtr h, IntPtr hdr, int size);
        [DllImport("winmm.dll")] static extern int waveOutUnprepareHeader(IntPtr h, IntPtr hdr, int size);
        [DllImport("winmm.dll")] static extern int waveOutWrite(IntPtr h, IntPtr hdr, int size);
        [DllImport("winmm.dll")] static extern int waveOutPause(IntPtr h);
        [DllImport("winmm.dll")] static extern int waveOutRestart(IntPtr h);
        [DllImport("winmm.dll")] static extern int waveOutReset(IntPtr h);
        [DllImport("winmm.dll")] static extern int waveOutClose(IntPtr h);
        [DllImport("winmm.dll")] static extern int waveOutSetVolume(IntPtr h, uint volume);
        const uint WHDR_BEGINLOOP = 4, WHDR_ENDLOOP = 8;

        static IntPtr dev, hdr, data;
        static bool paused;
        static double volume = 0.4, level;
        static DispatcherTimer fade;

        public static bool Playing => dev != IntPtr.Zero && !paused;

        [StructLayout(LayoutKind.Sequential)] struct MmTime { public uint Type, Value, Pad; }
        [DllImport("winmm.dll")] static extern int waveOutGetPosition(IntPtr h, ref MmTime t, int size);

        /// Test: plays silently for a while and reports how many bytes the sound card played (past the track's length
        /// means it looped).
        public static async System.Threading.Tasks.Task<string> SilentTest(int seconds)
        {
            if (!Open()) return "could not open the track";
            var len = Marshal.PtrToStructure<WaveHdr>(hdr).Length;
            await System.Threading.Tasks.Task.Delay(seconds * 1000);
            var t = new MmTime { Type = 4 };
            waveOutGetPosition(dev, ref t, Marshal.SizeOf<MmTime>());
            Stop();
            return $"track {len} bytes ({len / 176400.0:0.0} s); played {t.Value} bytes ({t.Value / 176400.0:0.0} s) in {seconds} s at volume 0 -> {(t.Value > len ? "looped" : "did not loop")}";
        }

        /// Starts the loop (or resumes it where it was), fading in to the volume.
        public static void Play(double vol)
        {
            volume = Math.Clamp(vol, 0, 1);
            try
            {
                if (dev == IntPtr.Zero && !Open()) return;
                if (paused) { waveOutRestart(dev); paused = false; }
                FadeTo(volume, 1.2);
            }
            catch { }
        }

        /// Pauses where it is (fading out quickly first).
        public static void Pause()
        {
            if (dev == IntPtr.Zero || paused) return;
            FadeTo(0, 0.35, () => { if (dev != IntPtr.Zero && !paused) { waveOutPause(dev); paused = true; } });
        }

        public static void SetVolume(double vol)
        {
            volume = Math.Clamp(vol, 0, 1);
            if (Playing) FadeTo(volume, 0.25);
        }

        /// Stops and gives the sound card back (when the music is switched off or Ember closes).
        public static void Stop()
        {
            fade?.Stop();
            if (dev == IntPtr.Zero) return;
            try
            {
                waveOutReset(dev);
                waveOutUnprepareHeader(dev, hdr, Marshal.SizeOf<WaveHdr>());
                waveOutClose(dev);
            }
            catch { }
            if (hdr != IntPtr.Zero) Marshal.FreeHGlobal(hdr);
            if (data != IntPtr.Zero) Marshal.FreeHGlobal(data);
            dev = hdr = data = IntPtr.Zero; paused = false; level = 0;
        }

        static bool Open()
        {
            using var s = typeof(LauncherMusic).Assembly.GetManifestResourceStream("music.wav");
            if (s == null) return false;
            using var br = new BinaryReader(s);
            if (new string(br.ReadChars(4)) != "RIFF") return false;
            br.ReadUInt32();
            if (new string(br.ReadChars(4)) != "WAVE") return false;
            var fmt = new WaveFormat();
            byte[] pcm = null;
            while (s.Position < s.Length - 8)
            {
                var id = new string(br.ReadChars(4)); var size = br.ReadInt32();
                if (id == "fmt ")
                {
                    fmt.Tag = br.ReadUInt16(); fmt.Channels = br.ReadUInt16(); fmt.Rate = br.ReadUInt32(); fmt.BytesPerSec = br.ReadUInt32(); fmt.Align = br.ReadUInt16(); fmt.Bits = br.ReadUInt16();
                    if (size > 16) br.ReadBytes(size - 16);
                }
                else if (id == "data") { pcm = br.ReadBytes(size); break; }
                else br.ReadBytes(size + (size & 1));
            }
            if (pcm == null || fmt.Tag != 1) return false;
            if (waveOutOpen(out dev, -1, ref fmt, IntPtr.Zero, IntPtr.Zero, 0) != 0) { dev = IntPtr.Zero; return false; }
            waveOutSetVolume(dev, 0);
            data = Marshal.AllocHGlobal(pcm.Length);
            Marshal.Copy(pcm, 0, data, pcm.Length);
            var h = new WaveHdr { Data = data, Length = (uint)pcm.Length, Flags = WHDR_BEGINLOOP | WHDR_ENDLOOP, Loops = uint.MaxValue };
            hdr = Marshal.AllocHGlobal(Marshal.SizeOf<WaveHdr>());
            Marshal.StructureToPtr(h, hdr, false);
            waveOutPrepareHeader(dev, hdr, Marshal.SizeOf<WaveHdr>());
            // PrepareHeader may clear the loop flags: set them again before writing.
            h = Marshal.PtrToStructure<WaveHdr>(hdr);
            h.Flags |= WHDR_BEGINLOOP | WHDR_ENDLOOP; h.Loops = uint.MaxValue;
            Marshal.StructureToPtr(h, hdr, false);
            waveOutWrite(dev, hdr, Marshal.SizeOf<WaveHdr>());
            paused = false; level = 0;
            return true;
        }

        static void Apply(double v)
        {
            level = v;
            if (dev == IntPtr.Zero) return;
            // A gentle curve: the middle of the range sounds like the middle.
            uint x = (uint)Math.Round(Math.Clamp(v * v, 0, 1) * 0xFFFF);
            waveOutSetVolume(dev, x | (x << 16));
        }

        static void FadeTo(double target, double seconds, Action done = null)
        {
            fade?.Stop();
            double from = level, t = 0, step = 0.03;
            fade = new DispatcherTimer { Interval = TimeSpan.FromSeconds(step) };
            fade.Tick += (s, e) =>
            {
                t += step;
                double k = Math.Min(1, t / seconds);
                Apply(from + (target - from) * (k * k * (3 - 2 * k)));
                if (k >= 1) { fade.Stop(); done?.Invoke(); }
            };
            fade.Start();
        }
    }

    public partial class MainWindow
    {
        /// Music plays while Ember is on screen and no game runs; paused otherwise; off unless switched on.
        void UpdateMusic()
        {
            if (snapshot) return;
            bool want = config.Music && IsLoaded && IsVisible && WindowState != WindowState.Minimized && !Busy && !externalRunning;
            if (want) LauncherMusic.Play(config.MusicVolume / 100.0);
            else if (!config.Music) LauncherMusic.Stop();
            else LauncherMusic.Pause();
        }
    }
}
