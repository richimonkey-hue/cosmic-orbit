using System;
using System.IO;
using System.Media;

namespace PrintDesk
{
    internal sealed class EmberAudio : IDisposable
    {
        private const int Rate = 44100;
        private const short Channels = 2;
        private readonly SoundPlayer player = new SoundPlayer();
        private MemoryStream wave;

        public void Play(bool completion, int volume)
        {
            Stop();
            if (volume <= 0) return;
            try
            {
                wave = Synthesize(completion, volume);
                player.Stream = wave;
                player.Play();
            }
            catch (InvalidOperationException) { Stop(); }
            catch (TimeoutException) { Stop(); }
        }

        public void Stop()
        {
            if (wave == null) return;
            player.Stop();
            player.Stream = null;
            wave.Dispose();
            wave = null;
        }

        public void Dispose()
        {
            Stop();
            player.Dispose();
        }

        internal static MemoryStream Synthesize(bool completion, int volume)
        {
            int samples = (int)(Rate * (completion ? 3.0 : 2.8));
            int bytesPerSample = 2 * Channels;
            var stream = new MemoryStream(44 + samples * bytesPerSample);
            var writer = new BinaryWriter(stream);
            writer.Write(new[] { (byte)'R', (byte)'I', (byte)'F', (byte)'F' });
            writer.Write(36 + samples * bytesPerSample);
            writer.Write(System.Text.Encoding.ASCII.GetBytes("WAVEfmt "));
            writer.Write(16);
            writer.Write((short)1);
            writer.Write(Channels);
            writer.Write(Rate);
            writer.Write(Rate * bytesPerSample);
            writer.Write((short)bytesPerSample);
            writer.Write((short)16);
            writer.Write(System.Text.Encoding.ASCII.GetBytes("data"));
            writer.Write(samples * bytesPerSample);

            var random = new Random(completion ? 1807 : 802);
            double filteredNoise = 0, gain = Math.Max(0, Math.Min(100, volume)) / 100.0;
            for (int i = 0; i < samples; i++)
            {
                double t = (double)i / Rate;
                double left, right;
                if (completion)
                {
                    // A soft, rising major-nine arpeggio with gently detuned shimmer.
                    left = Chime(t, 0.00, 523.25, -0.58) + Chime(t, 0.20, 659.25, -0.26)
                        + Chime(t, 0.42, 783.99, 0.12) + Chime(t, 0.65, 987.77, 0.54)
                        + Chime(t, 1.08, 1174.66, -0.12);
                    right = Chime(t, 0.00, 523.25, 0.58) + Chime(t, 0.20, 659.25, 0.26)
                        + Chime(t, 0.42, 783.99, -0.12) + Chime(t, 0.65, 987.77, -0.54)
                        + Chime(t, 1.08, 1174.66, 0.12);
                    double bed = Bell(t - 0.74, 392.00) * 0.22 + Bell(t - 1.12, 659.25) * 0.18;
                    left += bed;
                    right += bed;
                }
                else
                {
                    // A quiet upward sweep and three floating tones for the warm-up cue.
                    double sweep = Sweep(t, 233.08, 466.16, 1.05) * Envelope(t, 0.18, 1.52) * 0.13;
                    double airy = random.NextDouble() * 2 - 1;
                    filteredNoise += 0.035 * (airy - filteredNoise);
                    double sparkle = filteredNoise * Envelope(t - 0.04, 0.05, 0.9) * 0.055;
                    left = sweep + sparkle + Chime(t, 0.42, 440.00, -0.35) * 0.72
                        + Chime(t, 0.72, 659.25, 0.35) * 0.62 + Bell(t - 1.02, 880.00) * 0.18;
                    right = sweep + sparkle + Chime(t, 0.42, 440.00, 0.35) * 0.72
                        + Chime(t, 0.72, 659.25, -0.35) * 0.62 + Bell(t - 1.02, 880.00) * 0.18;
                }

                double fade = Math.Min(1, (samples - i - 1) / (0.12 * Rate));
                writer.Write(ToPcm(left * fade * gain));
                writer.Write(ToPcm(right * fade * gain));
            }
            writer.Flush();
            stream.Position = 0;
            return stream;
        }

        private static short ToPcm(double sample)
        {
            return (short)(Math.Max(-1, Math.Min(1, sample)) * Int16.MaxValue);
        }

        private static double Pan(double value, double position)
        {
            double angle = (Math.Max(-1, Math.Min(1, position)) + 1) * Math.PI / 4;
            return value * Math.Sqrt(2) * Math.Cos(angle);
        }

        private static double Tone(double frequency, double t)
        {
            return Math.Sin(2 * Math.PI * frequency * t);
        }

        private static double Sweep(double t, double start, double end, double duration)
        {
            if (t < 0 || t >= duration) return 0;
            double phase = start * t + 0.5 * (end - start) * t * t / duration;
            return Math.Sin(2 * Math.PI * phase);
        }

        private static double Envelope(double t, double attack, double duration)
        {
            if (t < 0 || t >= duration) return 0;
            double rise = Math.Min(1, t / attack);
            double release = Math.Pow(1 - t / duration, 2.1);
            return rise * release;
        }

        private static double Chime(double now, double delay, double pitch, double pan)
        {
            double t = now - delay;
            if (t < 0) return 0;
            double envelope = Envelope(t, 0.035, 1.85);
            double shimmer = Tone(pitch * 1.003, t) + Tone(pitch * 0.997, t);
            double voice = envelope * (0.064 * Tone(pitch, t) + 0.030 * shimmer
                + 0.012 * Tone(pitch * 2.01, t) + 0.006 * Tone(pitch * 3.98, t));
            return Pan(voice, pan);
        }

        private static double Bell(double t, double pitch)
        {
            return Envelope(t, 0.028, 1.7) * (0.042 * Tone(pitch, t)
                + 0.012 * Tone(pitch * 2.01, t) + 0.004 * Tone(pitch * 3.92, t));
        }
    }
}
