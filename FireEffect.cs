using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;

namespace Ember
{
    /// A small fire that follows the cursor over a Canvas, simulated the way real-time fire is in games and demos:
    /// a low-resolution heat field (a quarter of the layer's size) is fed heat at the cursor; heat rises, spreads
    /// a little and cools through a scrolling noise map, which forms flickering flame tongues; a colour ramp turns
    /// heat into white-hot core, yellow, orange, deep red and fading smoke. Sparks with short trails are drawn into
    /// the same bitmap. One WriteableBitmap, scaled up smoothly by the GPU, is the only element drawn.
    /// Cost: about 15,000 cells updated at most 60 times a second, only while something is burning; it stops
    /// entirely once the field has cooled.
    public sealed class FireEffect
    {
        const int Cell = 4;             // screen pixels per heat cell
        const int MaxW = 360, MaxH = 96;
        const double StepTime = 1.0 / 60;

        sealed class Spark { public double X, Y, VX, VY, Age, Life, Seed, PX, PY; }

        readonly Canvas layer;
        readonly Image image = new Image { IsHitTestVisible = false, Stretch = Stretch.Fill };
        readonly Ellipse glow;
        readonly TranslateTransform glowMove = new TranslateTransform();
        readonly Random rng = new Random();
        readonly List<Spark> sparks = new List<Spark>();
        static readonly uint[] AmdRamp = MakeRamp(false), NvRamp = MakeRamp(true);
        /// The colour ramp of the graphics card mode: orange-red fire on AMD, a blue-green-red one on NVIDIA.
        static uint[] Ramp => Gpu.Nvidia ? NvRamp : AmdRamp;

        WriteableBitmap bitmap;
        int w, h;
        float[] heat, next;
        byte[] cool;                    // cooling noise, twice the field's height so it can scroll
        uint[] pixels;
        int coolScroll;

        Point cursor, lastCursor, glowAt;
        bool hover, running, enabled = true, hadCursor;
        double lastTime = -1, acc, glowOpacity, sinceHeat, holdUntil, releaseAt = -1;

        static double Clock() => Environment.TickCount64 / 1000.0;

        public FireEffect(Canvas layer)
        {
            this.layer = layer;
            RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.Linear);
            glow = new Ellipse
            {
                Width = 260, Height = 260, Opacity = 0, IsHitTestVisible = false, RenderTransform = glowMove,
            };
            Recolor();
            layer.Children.Add(glow);
            layer.Children.Add(image);
            layer.SizeChanged += (s, e) => { if (running) Resize(); };
        }

        /// Takes the glow colour of the graphics card mode (the flame and sparks follow it as they are drawn).
        public void Recolor() => glow.Fill = Gpu.Nvidia
            ? Radial(("#2EE6C8", 0.30, 0), ("#76B900", 0.12, 0.5), ("#E0245E", 0, 1))
            : Radial(("#FF7A2E", 0.30, 0), ("#FF2E63", 0.10, 0.5), ("#FF2E63", 0, 1));

        public bool Enabled
        {
            get => enabled;
            set
            {
                enabled = value;
                if (!value) { hover = false; sparks.Clear(); if (heat != null) { Array.Clear(heat, 0, heat.Length); Draw(); } glowOpacity = 0; glow.Opacity = 0; Stop(); }
            }
        }

        public void Move(Point p)
        {
            if (!enabled) return;
            if (!hover || !hadCursor) { lastCursor = p; glowAt = p; }
            cursor = p;
            hover = hadCursor = true;
            Start();
        }

        /// Lights the flame at a point; even a quick click burns for a moment before it is let go.
        public void Ignite(Point p)
        {
            if (!enabled) return;
            hover = false;          // a fresh flame: no trail from wherever the last one was
            Move(p);
            releaseAt = -1;
            holdUntil = Clock() + 0.45;
            for (int i = 0; i < 10; i++)
                AddSpark(p.X + (rng.NextDouble() - 0.5) * 16, p.Y, (rng.NextDouble() - 0.5) * 160, -(120 + rng.NextDouble() * 160), 0.5 + rng.NextDouble() * 0.6);
        }

        /// Stops feeding the flame (it burns out), but not before a click's short minimum burn.
        public void Leave()
        {
            if (Clock() < holdUntil) { releaseAt = holdUntil; return; }
            hover = false;
        }

        /// A one-off burst from a point (the Play button igniting): a flare of heat and sparks thrown outwards.
        public void Burst(Point at, int count)
        {
            if (!enabled) return;
            Start();
            if (heat == null) return;
            Heat(at.X, at.Y, 9, 1.0, 0.9);
            for (int i = 0; i < count; i++)
            {
                var a = rng.NextDouble() * Math.PI * 2;
                var v = 140 + rng.NextDouble() * 300;
                AddSpark(at.X, at.Y, Math.Cos(a) * v, Math.Sin(a) * v * 0.7 - 90, 0.7 + rng.NextDouble() * 0.8);
            }
            glowAt = at; glowOpacity = Math.Max(glowOpacity, 0.8);
        }

        void Start()
        {
            if (running) return;
            if (layer.ActualWidth < 8 || layer.ActualHeight < 8) return;
            Resize();
            running = true;
            lastTime = -1;
            CompositionTarget.Rendering += Tick;
        }

        void Stop()
        {
            if (!running) return;
            running = false;
            CompositionTarget.Rendering -= Tick;
        }

        void Resize()
        {
            int nw = Math.Clamp((int)Math.Ceiling(layer.ActualWidth / Cell), 8, MaxW);
            int nh = Math.Clamp((int)Math.Ceiling(layer.ActualHeight / Cell), 8, MaxH);
            if (nw == w && nh == h && bitmap != null) { Place(); return; }
            w = nw; h = nh;
            heat = new float[w * h];
            next = new float[w * h];
            pixels = new uint[w * h];
            bitmap = new WriteableBitmap(w, h, 96, 96, PixelFormats.Pbgra32, null);
            image.Source = bitmap;
            // Cooling noise: random values smoothed a few times, so flames break up into soft tongues, not static.
            cool = new byte[w * h * 2];
            var raw = new double[w * h * 2];
            for (int i = 0; i < raw.Length; i++) raw[i] = rng.NextDouble();
            for (int pass = 0; pass < 3; pass++)
                for (int y = 0; y < h * 2; y++)
                    for (int x = 0; x < w; x++)
                    {
                        int i = y * w + x;
                        double s = raw[i] * 2 + raw[y * w + (x + 1) % w] + raw[y * w + (x + w - 1) % w] + raw[((y + 1) % (h * 2)) * w + x] + raw[((y + h * 2 - 1) % (h * 2)) * w + x];
                        raw[i] = s / 6;
                    }
            double lo = double.MaxValue, hi = double.MinValue;
            foreach (var v in raw) { lo = Math.Min(lo, v); hi = Math.Max(hi, v); }
            for (int i = 0; i < raw.Length; i++) cool[i] = (byte)Math.Round((raw[i] - lo) / Math.Max(1e-6, hi - lo) * 255);
            Place();
        }

        void Place()
        {
            image.Width = w * Cell; image.Height = h * Cell;
            Canvas.SetLeft(image, 0); Canvas.SetTop(image, 0);
        }

        void Tick(object sender, EventArgs e)
        {
            var now = ((RenderingEventArgs)e).RenderingTime.TotalSeconds;
            if (releaseAt >= 0 && Clock() >= releaseAt) { releaseAt = -1; hover = false; }
            if (lastTime < 0) { lastTime = now; return; }
            var dt = Math.Min(0.1, now - lastTime);
            lastTime = now;
            if (dt <= 0) return;
            acc += dt;
            if (acc < StepTime) return;           // at most 60 updates a second, whatever the monitor's refresh rate
            int steps = Math.Min(3, (int)(acc / StepTime));
            acc -= steps * StepTime;
            if (acc > StepTime) acc = 0;

            for (int s = 0; s < steps; s++) Step(now);
            Draw();

            // A soft light under the flame, easing after the cursor.
            var follow = 1 - Math.Exp(-StepTime * steps * 10);
            glowAt = new Point(glowAt.X + (cursor.X - glowAt.X) * follow, glowAt.Y + (cursor.Y - glowAt.Y) * follow);
            glowOpacity += ((hover ? 1 : 0) - glowOpacity) * (1 - Math.Exp(-StepTime * steps * (hover ? 5 : 2.5)));
            glow.Opacity = glowOpacity * (0.85 + 0.15 * Math.Sin(now * 19) * Math.Sin(now * 6.1));
            glowMove.X = glowAt.X - glow.Width / 2; glowMove.Y = glowAt.Y - glow.Height * 0.6;

            if (!hover && sparks.Count == 0 && sinceHeat > 1.5 && glowOpacity < 0.01) { glow.Opacity = 0; Stop(); }
        }

        void Step(double now)
        {
            // Heat at the cursor, along the path it moved (fast moves leave a trail of flame).
            if (hover)
            {
                var d = cursor - lastCursor;
                int n = Math.Max(1, (int)(d.Length / (Cell * 1.5)));
                for (int i = 1; i <= n; i++)
                {
                    var p = lastCursor + d * ((double)i / n);
                    Heat(p.X, p.Y + 10, 5.5, 0.62, 0.85);
                }
                if (rng.NextDouble() < 0.18 + Math.Min(0.5, d.Length / 60)) AddSpark(cursor.X + (rng.NextDouble() - 0.5) * 14, cursor.Y - 4, (rng.NextDouble() - 0.5) * 70 + d.X * 2, -(90 + rng.NextDouble() * 120), 0.5 + rng.NextDouble() * 0.7);
                lastCursor = cursor;
            }

            // Heat rises one row a step, spreading between neighbours and drifting with a slow sway; the
            // scrolling noise cools it unevenly, which is what shapes the tongues.
            coolScroll = (coolScroll + 1) % (h * 2);
            // A gentle, changing breeze: leans the heat a fraction of a cell, never a whole cell per row.
            float wind = (float)(Math.Sin(now * 1.3) * 0.16 + Math.Sin(now * 3.7 + 1.1) * 0.08);
            float wl = 1 + wind, wr = 1 - wind;
            float total = 0;
            for (int y = 0; y < h - 1; y++)
            {
                int row = y * w, below = (y + 1) * w;
                int crow = ((y + coolScroll) % (h * 2)) * w;
                for (int x = 0; x < w; x++)
                {
                    int xl = x > 0 ? x - 1 : 0, xr = x < w - 1 ? x + 1 : w - 1;
                    float v = (heat[below + xl] * wr + heat[below + x] * 2 + heat[below + xr] * wl) * 0.25f;
                    v = v * 0.975f + heat[row + x] * 0.015f - cool[crow + x] * 0.00016f - 0.003f;
                    if (v < 0) v = 0;
                    next[row + x] = v;
                    total += v;
                }
            }
            Array.Clear(next, (h - 1) * w, w);
            var t = heat; heat = next; next = t;
            sinceHeat = total > 0.5f ? 0 : sinceHeat + StepTime;

            // Sparks: buoyant, flickering, slowed by the air.
            for (int i = sparks.Count - 1; i >= 0; i--)
            {
                var s = sparks[i];
                s.Age += StepTime;
                if (s.Age >= s.Life) { sparks.RemoveAt(i); continue; }
                s.PX = s.X; s.PY = s.Y;
                s.VY -= 160 * StepTime;
                s.VX += Math.Sin(s.Age * 9 + s.Seed) * 260 * StepTime;
                s.VX *= 1 - 1.6 * StepTime; s.VY *= 1 - 0.9 * StepTime;
                s.X += s.VX * StepTime; s.Y += s.VY * StepTime;
            }
        }

        /// Adds heat in a soft disc around a point in layer coordinates (radius in cells, 0..1 strength).
        void Heat(double px, double py, double radius, double strength, double jitter)
        {
            int cx = (int)(px / Cell), cy = (int)(py / Cell), r = (int)Math.Ceiling(radius);
            for (int y = cy - r; y <= cy + r; y++)
            {
                if (y < 0 || y >= h) continue;
                for (int x = cx - r; x <= cx + r; x++)
                {
                    if (x < 0 || x >= w) continue;
                    double d = Math.Sqrt((x - cx) * (x - cx) + (y - cy) * (y - cy)) / radius;
                    if (d > 1) continue;
                    var add = (float)(strength * (1 - d * d) * (1 - jitter + jitter * rng.NextDouble()));
                    int i = y * w + x;
                    heat[i] = Math.Min(1.15f, heat[i] + add);
                }
            }
        }

        void AddSpark(double x, double y, double vx, double vy, double life)
        {
            if (sparks.Count >= 48) return;
            sparks.Add(new Spark { X = x, Y = y, PX = x, PY = y, VX = vx, VY = vy, Life = life, Seed = rng.NextDouble() * 10 });
        }

        void Draw()
        {
            if (bitmap == null) return;
            for (int i = 0; i < pixels.Length; i++)
            {
                float v = heat[i];
                pixels[i] = v <= 0.004f ? 0u : Ramp[v >= 1 ? 255 : (int)(v * 255)];
            }
            foreach (var s in sparks)
            {
                double life = 1 - s.Age / s.Life;
                uint c = SparkColor(life);
                // A short trail from the last position: brightest at the head.
                for (int k = 0; k <= 2; k++)
                {
                    double f = k / 2.0;
                    int x = (int)((s.X + (s.PX - s.X) * f * 2.2) / Cell), y = (int)((s.Y + (s.PY - s.Y) * f * 2.2) / Cell);
                    if (x < 0 || y < 0 || x >= w || y >= h) continue;
                    pixels[y * w + x] = Max(pixels[y * w + x], k == 0 ? c : Scale(c, 0.55 - 0.2 * k));
                }
            }
            bitmap.WritePixels(new Int32Rect(0, 0, w, h), pixels, w * 4, 0);
        }

        static uint SparkColor(double life)
        {
            byte a = (byte)(255 * Math.Min(1, life * 1.6));
            if (Gpu.Nvidia)
            {
                // Cyan-white when fresh, cooling through green to red and fading out.
                double nr = life > 0.5 ? 0.55 - 0.5 * (life - 0.5) : 0.95 - 0.8 * life;
                double ng = life > 0.5 ? 0.85 + 0.15 * (life - 0.5) * 2 : 0.25 + 1.2 * life;
                double nb = 0.15 + 0.85 * life * life;
                return Pack(nr, ng, nb, a / 255.0);
            }
            // White-yellow when fresh, cooling to orange and fading out.
            double r = 1, g = 0.55 + 0.4 * life, b = 0.15 + 0.55 * life * life;
            return Pack(r, g, b, a / 255.0);
        }

        static uint Max(uint p, uint q) => ((p >> 24) >= (q >> 24)) ? p : q;

        static uint Scale(uint c, double f)
        {
            uint a = (uint)((c >> 24) * f), r = (uint)(((c >> 16) & 255) * f), g = (uint)(((c >> 8) & 255) * f), b = (uint)((c & 255) * f);
            return (a << 24) | (r << 16) | (g << 8) | b;
        }

        /// Premultiplied BGRA from 0..1 colour and alpha.
        static uint Pack(double r, double g, double b, double a)
        {
            a = Math.Clamp(a, 0, 1);
            uint A = (uint)Math.Round(a * 255), R = (uint)Math.Round(Math.Clamp(r, 0, 1) * a * 255), G = (uint)Math.Round(Math.Clamp(g, 0, 1) * a * 255), B = (uint)Math.Round(Math.Clamp(b, 0, 1) * a * 255);
            return (A << 24) | (R << 16) | (G << 8) | B;
        }

        /// Heat to colour, the way flame looks: faint dark smoke at the cool edges, deep red, orange, yellow, and a
        /// near-white core; opacity rises with heat so the cool parts melt into the header.
        static uint[] MakeRamp(bool nvidia)
        {
            var stops = nvidia ? new (double t, double r, double g, double b, double a)[]
            {
                // NVIDIA mode: crimson tips, NVIDIA green through the body, teal and blue toward a blue-white core.
                (0.00, 0.35, 0.04, 0.08, 0.00),
                (0.06, 0.55, 0.06, 0.12, 0.22),   // faint crimson haze at the tips
                (0.16, 0.88, 0.10, 0.20, 0.58),   // crimson
                (0.30, 0.46, 0.74, 0.04, 0.82),   // NVIDIA green
                (0.48, 0.10, 0.86, 0.52, 0.93),   // green-teal
                (0.68, 0.16, 0.74, 1.00, 0.98),   // cyan-blue
                (0.86, 0.62, 0.90, 1.00, 1.00),   // pale blue
                (1.00, 0.92, 0.98, 1.00, 1.00),   // blue-white core
            } : new (double t, double r, double g, double b, double a)[]
            {
                (0.00, 0.30, 0.05, 0.05, 0.00),
                (0.06, 0.45, 0.07, 0.06, 0.22),   // faint ember haze at the tips
                (0.16, 0.85, 0.14, 0.06, 0.58),   // deep red
                (0.30, 1.00, 0.36, 0.08, 0.82),   // red-orange
                (0.48, 1.00, 0.58, 0.14, 0.93),   // orange
                (0.68, 1.00, 0.80, 0.34, 0.98),   // yellow
                (0.86, 1.00, 0.94, 0.68, 1.00),   // pale yellow
                (1.00, 1.00, 0.99, 0.90, 1.00),   // white-hot
            };
            var ramp = new uint[256];
            for (int i = 0; i < 256; i++)
            {
                double t = i / 255.0;
                int k = 0;
                while (k < stops.Length - 2 && t > stops[k + 1].t) k++;
                var p = stops[k]; var q = stops[k + 1];
                double f = (t - p.t) / (q.t - p.t);
                f = f * f * (3 - 2 * f);
                ramp[i] = Pack(p.r + (q.r - p.r) * f, p.g + (q.g - p.g) * f, p.b + (q.b - p.b) * f, p.a + (q.a - p.a) * f);
            }
            return ramp;
        }

        static RadialGradientBrush Radial(params (string color, double alpha, double offset)[] stops)
        {
            var b = new RadialGradientBrush();
            foreach (var (c, a, o) in stops)
            {
                var col = (Color)ColorConverter.ConvertFromString(c);
                col.A = (byte)Math.Round(a * 255);
                b.GradientStops.Add(new GradientStop(col, o));
            }
            b.Freeze();
            return b;
        }
    }
}
