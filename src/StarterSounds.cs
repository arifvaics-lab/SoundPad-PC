using System;
using System.IO;

namespace SoundpadApp
{
    public static class StarterSounds
    {
        public static void EnsureStarterSounds(string soundsDir)
        {
            if (!Directory.Exists(soundsDir))
                Directory.CreateDirectory(soundsDir);

            // Only generate if directory has no wav/mp3 files yet
            if (Directory.GetFiles(soundsDir).Length > 0)
                return;

            GenerateDing(Path.Combine(soundsDir, "Notification Ding.wav"));
            GenerateAirhorn(Path.Combine(soundsDir, "Airhorn Chord.wav"));
            GenerateBassBoom(Path.Combine(soundsDir, "Bass Boom.wav"));
            GenerateLaser(Path.Combine(soundsDir, "Retro Laser.wav"));
        }

        private static void GenerateDing(string path)
        {
            const int sr = 44100;
            int samples = (int)(sr * 0.75);
            byte[] pcm = new byte[samples * 2];

            for (int i = 0; i < samples; i++)
            {
                double t = (double)i / sr;
                double env = Math.Exp(-t * 6.0);
                double freq = (t < 0.12) ? 880.0 : 1318.5;
                double val = (Math.Sin(2.0 * Math.PI * freq * t) * 0.7 +
                              Math.Sin(2.0 * Math.PI * freq * 2.0 * t) * 0.25) * env;
                WriteSample(pcm, i, val * 0.75);
            }

            MicRecorder.WriteWavFile(path, pcm, sr, 1, 16);
        }

        private static void GenerateAirhorn(string path)
        {
            const int sr = 44100;
            int samples = (int)(sr * 0.85);
            byte[] pcm = new byte[samples * 2];

            double[] freqs = new double[] { 349.23, 440.0, 523.25 }; // F major brassy chord
            for (int i = 0; i < samples; i++)
            {
                double t = (double)i / sr;
                double env = 1.0;
                if (t < 0.02) env = t / 0.02;
                else if (t > 0.70) env = Math.Max(0, (0.85 - t) / 0.15);

                double sum = 0;
                for (int f = 0; f < freqs.Length; f++)
                {
                    // Sawtooth-like harmonics
                    double w = 0;
                    for (int h = 1; h <= 4; h++)
                        w += Math.Sin(2.0 * Math.PI * freqs[f] * h * t) / h;
                    sum += w;
                }
                double val = Math.Tanh(sum * 0.5) * env;
                WriteSample(pcm, i, val * 0.7);
            }

            MicRecorder.WriteWavFile(path, pcm, sr, 1, 16);
        }

        private static void GenerateBassBoom(string path)
        {
            const int sr = 44100;
            int samples = (int)(sr * 0.90);
            byte[] pcm = new byte[samples * 2];
            double phase = 0;

            for (int i = 0; i < samples; i++)
            {
                double t = (double)i / sr;
                double freq = 140.0 * Math.Exp(-t * 3.5) + 42.0;
                phase += 2.0 * Math.PI * freq / sr;
                double env = Math.Exp(-t * 3.2);
                double val = Math.Tanh(Math.Sin(phase) * 1.6) * env;
                WriteSample(pcm, i, val * 0.85);
            }

            MicRecorder.WriteWavFile(path, pcm, sr, 1, 16);
        }

        private static void GenerateLaser(string path)
        {
            const int sr = 44100;
            int samples = (int)(sr * 0.45);
            byte[] pcm = new byte[samples * 2];
            double phase = 0;

            for (int i = 0; i < samples; i++)
            {
                double t = (double)i / sr;
                double freq = 1600.0 * Math.Exp(-t * 7.5) + 180.0;
                phase += 2.0 * Math.PI * freq / sr;
                double env = Math.Exp(-t * 4.5);
                double val = (Math.Sin(phase) + 0.3 * Math.Sin(phase * 2.0)) * env;
                WriteSample(pcm, i, val * 0.7);
            }

            MicRecorder.WriteWavFile(path, pcm, sr, 1, 16);
        }

        private static void WriteSample(byte[] pcm, int index, double value)
        {
            if (value > 1.0) value = 1.0;
            if (value < -1.0) value = -1.0;
            short s = (short)(value * 32767);
            pcm[index * 2] = (byte)(s & 0xFF);
            pcm[index * 2 + 1] = (byte)((s >> 8) & 0xFF);
        }
    }
}
