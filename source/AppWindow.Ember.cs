using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace PrintDesk
{
    public sealed partial class AppWindow
    {
        private readonly EmberEvents emberEvents = new EmberEvents();
        private readonly EmberAudio emberAudio = new EmberAudio();
        private readonly Stopwatch emberClock = new Stopwatch();
        private EmberField emberHeader;
        private CheckBox effectsToggle, soundToggle;
        private Slider soundVolume;
        private DispatcherTimer emberTimer;

        private StackPanel CreateEmberControls()
        {
            effectsToggle = new CheckBox
            {
                Content = "Subtle animation", FontSize = 12, MinHeight = 30,
                Margin = new Thickness(3, 5, 0, 0),
                ToolTip = "Turn off starfield and print-preview animation to reduce effects and power use.",
                IsChecked = ReadEmberPreference("ember-effects.txt",
                    "off") == "on" && !Program.SafeMode && SystemParameters.ClientAreaAnimation
            };
            soundToggle = new CheckBox
            {
                Content = "Play cosmic sound effects", FontSize = 12, MinHeight = 30,
                Margin = new Thickness(3, 0, 0, 0),
                ToolTip = "Play sound when heating starts and after confirmed print completion.",
                IsChecked = ReadEmberPreference("ember-audio.txt", "off") == "on"
            };
            int volume;
            if (!Int32.TryParse(ReadEmberPreference("ember-volume.txt", "40"),
                NumberStyles.Integer, CultureInfo.InvariantCulture, out volume)) volume = 40;
            soundVolume = new Slider
            {
                Minimum = 0, Maximum = 100, Value = Math.Max(0, Math.Min(100, volume)),
                MinHeight = 24, TickFrequency = 5, IsSnapToTickEnabled = true,
                SmallChange = 5, LargeChange = 10
            };
            AutomationProperties.SetName(soundVolume, "Effect sound volume");
            var volumeLabel = Text("", 11, Muted);
            Action updateVolumeLabel = delegate
            {
                volumeLabel.Text = "Effect volume  " + (int)soundVolume.Value + "%";
            };
            updateVolumeLabel();
            effectsToggle.Checked += delegate { UpdateVisualPreference(); };
            effectsToggle.Unchecked += delegate { UpdateVisualPreference(); };
            soundToggle.Checked += delegate { WriteEmberPreference("ember-audio.txt", "on"); };
            soundToggle.Unchecked += delegate
            {
                emberAudio.Stop();
                WriteEmberPreference("ember-audio.txt", "off");
            };
            soundVolume.ValueChanged += delegate
            {
                if (soundVolume.Value == 0) emberAudio.Stop();
                updateVolumeLabel();
                WriteEmberPreference("ember-volume.txt", ((int)soundVolume.Value).ToString(CultureInfo.InvariantCulture));
            };
            return Stack(effectsToggle, soundToggle, volumeLabel, soundVolume);
        }

        private static string ReadEmberPreference(string file, string fallback)
        {
            try
            {
                string path = Path.Combine(Program.DataFolder, file);
                return File.Exists(path) ? File.ReadAllText(path).Trim() : fallback;
            }
            catch (IOException) { return fallback; }
            catch (UnauthorizedAccessException) { return fallback; }
        }

        private static void WriteEmberPreference(string file, string value)
        {
            try { File.WriteAllText(Path.Combine(Program.DataFolder, file), value); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        private void UpdateVisualPreference()
        {
            WriteEmberPreference("ember-effects.txt", effectsToggle.IsChecked == true ? "on" : "off");
            UpdateEmberEffects();
        }

        private void InitializeEmberEffects()
        {
            emberTimer = new DispatcherTimer(DispatcherPriority.Background)
            {
                Interval = TimeSpan.FromMilliseconds(160)
            };
            emberTimer.Tick += delegate
            {
                double elapsed = emberClock.Elapsed.TotalSeconds;
                emberHeader.Advance(elapsed, emberEvents.Heat);
                if (printVisual.IsVisible && SystemParameters.ClientAreaAnimation) printVisual.Animate(elapsed);
            };
            Loaded += delegate { UpdateEmberEffects(); };
            Activated += delegate { UpdateEmberEffects(); };
            Deactivated += delegate { UpdateEmberEffects(); };
            StateChanged += delegate { UpdateEmberEffects(); };
            Closed += delegate
            {
                emberTimer.Stop();
                emberClock.Stop();
                emberAudio.Dispose();
            };
            UpdateEmberEffects();
        }

        private void UpdateEmberEffects()
        {
            if (emberTimer == null) return;
            bool enabled = effectsToggle.IsChecked == true;
            emberHeader.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
            if (enabled && IsLoaded && IsActive && WindowState != WindowState.Minimized)
            {
                emberClock.Start();
                emberTimer.Start();
            }
            else
            {
                emberTimer.Stop();
                emberClock.Stop();
                emberHeader.ClearTransientEffects();
            }
        }

        private void ObserveEmberTemperature(TemperatureUpdate reading)
        {
            if (!printer.Connected || !emberEvents.ObserveTemperature(reading)) return;
            // The bed and nozzle can be reported separately during the same warm-up.
            double now = emberClock.Elapsed.TotalSeconds;
            if (emberTimer.IsEnabled) emberHeader.Awaken(now);
            if (soundToggle.IsChecked == true && (!ignitionCooldown.IsRunning || ignitionCooldown.ElapsedMilliseconds >= 2500))
            {
                ignitionCooldown.Restart();
                emberAudio.Play(false, (int)soundVolume.Value);
            }
        }

        private readonly Stopwatch ignitionCooldown = new Stopwatch();

        private void ObserveEmberPrint(PrintJobSnapshot job)
        {
            if (!emberEvents.ObserveJob(job)) return;
            if (emberTimer.IsEnabled) emberHeader.Celebrate(emberClock.Elapsed.TotalSeconds);
            if (soundToggle.IsChecked == true) emberAudio.Play(true, (int)soundVolume.Value);
        }
    }

    // Cached gradients simulate bloom on the small header surface.
    internal sealed class EmberField : FrameworkElement
    {
        private struct Spark { public double X, Y, Speed, Size, Phase; }
        private readonly Spark[] sparks = new Spark[8];
        private readonly Brush amberGlow = Glow(Color.FromArgb(126, 105, 85, 244));
        private readonly Brush blueGlow = Glow(Color.FromArgb(46, 67, 130, 255));
        private readonly Brush sparkGlow = Glow(Color.FromArgb(160, 114, 214, 255));
        private readonly Brush goldGlow = Glow(Color.FromArgb(205, 127, 255, 213));
        private readonly Brush core = AppWindow.ColorBrush("#CBEEFF");
        private readonly Brush gold = AppWindow.ColorBrush("#B9FFDE");
        private readonly Pen ring = new Pen(AppWindow.ColorBrush("#9BE8FF"), 1);
        private double time, heat, drift;
        private double awakening = Double.NegativeInfinity, celebration = Double.NegativeInfinity;

        public EmberField()
        {
            IsHitTestVisible = false;
            ClipToBounds = true;
            Focusable = false;
            ring.Freeze();
            var random = new Random(207);
            for (int i = 0; i < sparks.Length; i++)
            {
                sparks[i] = new Spark
                {
                    X = random.NextDouble(), Y = random.NextDouble(), Speed = 5 + random.NextDouble() * 11,
                    Size = 0.6 + random.NextDouble() * 1.35, Phase = random.NextDouble() * 2 * Math.PI
                };
            }
        }

        private static Brush Glow(Color color)
        {
            var brush = new RadialGradientBrush(color, Color.FromArgb(0, color.R, color.G, color.B));
            brush.Freeze();
            return brush;
        }

        internal void Awaken(double now)
        {
            if (now - awakening >= 2.5) awakening = now;
        }

        internal void Celebrate(double now) { celebration = now; }

        internal void ClearTransientEffects()
        {
            awakening = celebration = Double.NegativeInfinity;
            InvalidateVisual();
        }

        internal void Advance(double seconds, double targetHeat)
        {
            double elapsed = Math.Max(0, Math.Min(0.1, seconds - time));
            heat += (targetHeat - heat) * (1 - Math.Exp(-elapsed * 3));
            drift += elapsed * (0.55 + heat * 1.6);
            time = seconds;
            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext dc)
        {
            base.OnRender(dc);
            double width = ActualWidth, height = ActualHeight;
            if (width <= 0 || height <= 0) return;
            double pulse = 0.5 + 0.5 * Math.Sin(time * 1.5);
            dc.PushOpacity(0.18 + heat * (0.51 + 0.21 * pulse));
            dc.DrawEllipse(amberGlow, null, new Point(137, height * 0.9), 215 + 85 * heat, 105);
            dc.DrawEllipse(amberGlow, null, new Point(width * 0.48, height), width * 0.26, 63);
            dc.DrawEllipse(blueGlow, null, new Point(width * 0.63, 0), width * 0.22, 98);
            dc.Pop();

            double span = Math.Max(45, width - 650);
            int count = Math.Min(sparks.Length, 3 + (int)(5 * heat));
            for (int i = 0; i < count; i++)
            {
                Spark spark = sparks[i];
                double x = 310 + spark.X * span + 9 * Math.Sin(time * 0.46 + spark.Phase);
                double y = height - (spark.Y * height + drift * spark.Speed) % height;
                double fade = Math.Min(1, Math.Min(y, height - y) / 12);
                double flicker = 0.72 + 0.28 * Math.Sin(time * 1.8 + spark.Phase);
                dc.PushOpacity(fade * flicker * (0.30 + heat * 0.65));
                var center = new Point(x, y);
                dc.DrawEllipse(sparkGlow, null, center, spark.Size * 4.8, spark.Size * 4.8);
                dc.DrawEllipse(core, null, center, spark.Size, spark.Size);
                dc.Pop();
            }

            
            
            
        }

        private void DrawAwakening(DrawingContext dc, Point focus, double age)
        {
            if (age < 0 || age >= 2.5) return;
            double reveal = Math.Min(1, age / 0.42);
            double fade = Math.Min(1, (2.5 - age) / 0.75);

            dc.PushOpacity(reveal * fade);
            dc.DrawEllipse(amberGlow, null, focus, 75 + 20 * reveal, 40);
            dc.DrawEllipse(sparkGlow, null, focus, 34, 24);
            dc.DrawEllipse(core, null, focus, 3 * reveal, 3 * reveal);
            dc.PushTransform(new RotateTransform(-18, focus.X, focus.Y));
            dc.DrawEllipse(null, ring, focus, 27 + 22 * reveal, 11 + 7 * reveal);
            dc.Pop();
            if (age > 0.35 && age < 1.1)
            {
                double wave = (age - 0.35) / 0.75;
                dc.PushOpacity((1 - wave) * 0.6);
                dc.DrawEllipse(null, ring, focus, 28 + 115 * wave, 12 + 35 * wave);
                dc.Pop();
            }
            dc.Pop();
        }

        private void DrawCelebration(DrawingContext dc, Point focus, double age)
        {
            if (age < 0 || age >= 2.15) return;
            double flash = Math.Max(0, 1 - age * 2.5);
            dc.PushOpacity(flash);
            dc.DrawEllipse(goldGlow, null, focus, 115, 53);
            dc.Pop();
            foreach (Spark spark in sparks)
            {
                double life = 0.85 + spark.X * 1.3;
                if (age >= life) continue;
                double travel = 1 - Math.Exp(-age * 2.5);
                double x = focus.X + Math.Cos(spark.Phase) * travel * (65 + spark.Y * 185);
                double y = focus.Y + Math.Sin(spark.Phase) * travel * (14 + spark.X * 37) + age * age * 7;
                double size = spark.Size * (0.7 + 0.45 * (1 - age / life));
                var center = new Point(x, y);
                dc.PushOpacity((1 - age / life) * Math.Min(1, age / 0.1));
                dc.DrawEllipse(goldGlow, null, center, size * 6, size * 6);
                dc.DrawEllipse(gold, null, center, size * 1.6, size);
                dc.Pop();
            }
        }
    }
}
