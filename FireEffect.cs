using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Ember
{
    /// A small fire that follows the cursor over a Canvas: a warm glow eases after the pointer and glowing embers
    /// rise off it, drifting, flickering and fading. Runs on the render loop only while something is visible.
    public sealed class FireEffect
    {
        sealed class Particle
        {
            public Ellipse Shape;
            public ScaleTransform Scale;
            public TranslateTransform Move;
            public double X, Y, VX, VY, Age, Life, Size, Seed, Rise;
            public bool Alive;
        }

        readonly Canvas layer;
        readonly List<Particle> embers = new List<Particle>();
        readonly Random rng = new Random();
        readonly Ellipse glow, core;
        readonly TranslateTransform glowMove = new TranslateTransform(), coreMove = new TranslateTransform();
        static readonly Brush[] Brushes = MakeBrushes();
        const int Max = 160;

        Point cursor, glowAt;
        bool hover, running, enabled = true;
        double glowOpacity, spawnDebt, lastTime = -1;

        public FireEffect(Canvas layer)
        {
            this.layer = layer;
            glow = new Ellipse
            {
                Width = 300, Height = 300, Opacity = 0, IsHitTestVisible = false, RenderTransform = glowMove,
                Fill = Radial(("#FF6A3A", 0.42, 0), ("#FF2E63", 0.16, 0.45), ("#FF2E63", 0, 1)),
            };
            core = new Ellipse
            {
                Width = 90, Height = 116, Opacity = 0, IsHitTestVisible = false, RenderTransform = coreMove,
                Fill = Radial(("#FFF3C4", 0.55, 0), ("#FFB347", 0.35, 0.35), ("#FF5A36", 0, 1)),
            };
            layer.Children.Add(glow);
            layer.Children.Add(core);
        }

        public bool Enabled
        {
            get => enabled;
            set { enabled = value; if (!value) { hover = false; foreach (var e in embers) Kill(e); glowOpacity = 0; glow.Opacity = core.Opacity = 0; } }
        }

        public void Move(Point p)
        {
            if (!enabled) return;
            if (!hover) glowAt = p;
            var d = (p - cursor).Length;
            cursor = p;
            hover = true;
            // Faster movement throws more embers.
            spawnDebt += Math.Min(8, d / 7.0);
            Start();
        }

        public void Leave() => hover = false;

        /// A one-off burst of embers flying out from a point (the Play button igniting).
        public void Burst(Point at, int count)
        {
            if (!enabled) return;
            for (int i = 0; i < count; i++)
            {
                var keep = cursor;
                cursor = at;
                Spawn();
                cursor = keep;
                var p = embers[LastSpawned];
                var angle = rng.NextDouble() * Math.PI * 2;
                var speed = 120 + rng.NextDouble() * 260;
                p.VX = Math.Cos(angle) * speed;
                p.VY = Math.Sin(angle) * speed * 0.7 - 80;
                p.Life *= 1.2;
            }
            glowAt = at;
            Start();
        }

        int LastSpawned;

        void Start()
        {
            if (running) return;
            running = true;
            lastTime = -1;
            CompositionTarget.Rendering += Tick;
        }

        void Stop()
        {
            running = false;
            CompositionTarget.Rendering -= Tick;
        }

        void Tick(object sender, EventArgs e)
        {
            var now = ((RenderingEventArgs)e).RenderingTime.TotalSeconds;
            if (lastTime < 0) { lastTime = now; return; }
            var dt = Math.Min(0.05, now - lastTime);
            lastTime = now;
            if (dt <= 0) return;

            // Glow eases after the cursor and fades in/out with hover.
            var follow = 1 - Math.Exp(-dt * 9);
            glowAt = new Point(glowAt.X + (cursor.X - glowAt.X) * follow, glowAt.Y + (cursor.Y - glowAt.Y) * follow);
            glowOpacity += ((hover ? 1 : 0) - glowOpacity) * (1 - Math.Exp(-dt * (hover ? 6 : 3)));
            var flicker = 0.88 + 0.12 * Math.Sin(now * 23) * Math.Sin(now * 7.3);
            glow.Opacity = glowOpacity * flicker;
            core.Opacity = glowOpacity * (0.75 + 0.25 * flicker);
            glowMove.X = glowAt.X - glow.Width / 2; glowMove.Y = glowAt.Y - glow.Height / 2;
            coreMove.X = glowAt.X - core.Width / 2; coreMove.Y = glowAt.Y - core.Height * 0.62;

            // A steady flame while hovering, plus what movement added.
            if (hover) spawnDebt += dt * 75;
            while (spawnDebt >= 1) { Spawn(); spawnDebt -= 1; }

            int alive = 0;
            foreach (var p in embers)
            {
                if (!p.Alive) continue;
                p.Age += dt;
                var t = p.Age / p.Life;
                if (t >= 1) { Kill(p); continue; }
                alive++;
                p.VY -= p.Rise * dt;                                   // heat rises, faster as it goes
                p.VX += Math.Sin(p.Age * 5.5 + p.Seed) * 38 * dt;      // turbulence
                p.VX *= 1 - 0.9 * dt;
                p.X += p.VX * dt;
                p.Y += p.VY * dt;
                var s = (1 - t * 0.6) * (0.85 + 0.15 * Math.Sin(p.Age * 30 + p.Seed));
                p.Scale.ScaleX = p.Scale.ScaleY = s;
                p.Move.X = p.X - p.Size / 2; p.Move.Y = p.Y - p.Size / 2;
                p.Shape.Opacity = t < 0.1 ? t / 0.1 : Math.Pow(1 - t, 1.1);
            }
            if (!hover && alive == 0 && glowOpacity < 0.01) { glow.Opacity = core.Opacity = 0; Stop(); }
        }

        void Spawn()
        {
            Particle p = null;
            foreach (var e in embers) if (!e.Alive) { p = e; break; }
            if (p == null)
            {
                if (embers.Count >= Max) return;
                p = new Particle { Scale = new ScaleTransform(), Move = new TranslateTransform() };
                var group = new TransformGroup();
                group.Children.Add(p.Scale);
                group.Children.Add(p.Move);
                p.Shape = new Ellipse { IsHitTestVisible = false, RenderTransform = group };
                embers.Add(p);
                layer.Children.Add(p.Shape);
            }
            bool spark = rng.NextDouble() < 0.18;
            p.Size = spark ? 3.5 + rng.NextDouble() * 3.5 : 11 + rng.NextDouble() * 17;
            p.Shape.Width = p.Shape.Height = p.Size;
            p.Scale.CenterX = p.Scale.CenterY = p.Size / 2;
            p.Shape.Fill = spark ? Brushes[0] : Brushes[1 + rng.Next(Brushes.Length - 1)];
            p.X = cursor.X + (rng.NextDouble() - 0.5) * 22;
            p.Y = cursor.Y + (rng.NextDouble() - 0.3) * 14;
            p.VX = (rng.NextDouble() - 0.5) * (spark ? 120 : 50);
            p.VY = -(spark ? 120 + rng.NextDouble() * 140 : 40 + rng.NextDouble() * 70);
            p.Rise = spark ? 90 : 60 + rng.NextDouble() * 60;
            p.Life = spark ? 0.6 + rng.NextDouble() * 0.7 : 0.7 + rng.NextDouble() * 0.8;
            p.Seed = rng.NextDouble() * 10;
            p.Age = 0;
            p.Alive = true;
            p.Shape.Visibility = Visibility.Visible;
            LastSpawned = embers.IndexOf(p);
        }

        static void Kill(Particle p)
        {
            p.Alive = false;
            p.Shape.Visibility = Visibility.Collapsed;
        }

        static Brush[] MakeBrushes() => new Brush[]
        {
            Radial(("#FFFDF2", 1, 0), ("#FFD27A", 0.9, 0.4), ("#FF8A2B", 0, 1)),                  // spark
            Radial(("#FFF1C1", 1, 0), ("#FFB347", 0.85, 0.3), ("#FF5A36", 0.35, 0.65), ("#FF2E63", 0, 1)),
            Radial(("#FFE3A3", 0.95, 0), ("#FF8A2B", 0.75, 0.35), ("#FF2E63", 0.3, 0.7), ("#C8102E", 0, 1)),
            Radial(("#FFD08A", 0.9, 0), ("#FF5A36", 0.7, 0.4), ("#C8102E", 0, 1)),
        };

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
