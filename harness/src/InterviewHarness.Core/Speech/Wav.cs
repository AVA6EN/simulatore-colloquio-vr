using System;
using System.IO;
using System.Text;

namespace InterviewHarness.Speech
{
    /// <summary>
    /// Costruisce file WAV (PCM 16 bit) dai campioni registrati dal microfono.
    /// Serve alla CLI (registrazione con NAudio) e a Unity (Microphone restituisce float).
    /// </summary>
    public static class Wav
    {
        /// <summary>WAV da byte PCM 16 bit little-endian, come li fornisce WaveIn.</summary>
        public static byte[] FromPcm16(byte[] pcm, int sampleRate, int channels = 1)
        {
            if (pcm == null) throw new ArgumentNullException(nameof(pcm));
            using (var stream = new MemoryStream(44 + pcm.Length))
            using (var writer = new BinaryWriter(stream, Encoding.ASCII))
            {
                int blockAlign = channels * 2;
                writer.Write(Encoding.ASCII.GetBytes("RIFF"));
                writer.Write(36 + pcm.Length);
                writer.Write(Encoding.ASCII.GetBytes("WAVE"));
                writer.Write(Encoding.ASCII.GetBytes("fmt "));
                writer.Write(16);                       // dimensione del blocco fmt
                writer.Write((short)1);                 // PCM
                writer.Write((short)channels);
                writer.Write(sampleRate);
                writer.Write(sampleRate * blockAlign);  // byte al secondo
                writer.Write((short)blockAlign);
                writer.Write((short)16);                // bit per campione
                writer.Write(Encoding.ASCII.GetBytes("data"));
                writer.Write(pcm.Length);
                writer.Write(pcm);
                writer.Flush();
                return stream.ToArray();
            }
        }

        /// <summary>WAV da campioni float tra -1 e 1 (es. AudioClip.GetData in Unity).</summary>
        public static byte[] FromSamples(float[] samples, int sampleRate, int channels = 1)
        {
            if (samples == null) throw new ArgumentNullException(nameof(samples));
            var pcm = new byte[samples.Length * 2];
            for (int i = 0; i < samples.Length; i++)
            {
                float clamped = Math.Max(-1f, Math.Min(1f, samples[i]));
                short value = (short)Math.Round(clamped * short.MaxValue);
                pcm[2 * i] = (byte)(value & 0xFF);
                pcm[2 * i + 1] = (byte)((value >> 8) & 0xFF);
            }
            return FromPcm16(pcm, sampleRate, channels);
        }

        /// <summary>Livello di picco (0-1) di un buffer PCM 16 bit: serve a capire se il microfono ha sentito qualcosa.</summary>
        public static double PeakLevel(byte[] pcm, int offset = 0, int count = -1)
        {
            if (count < 0) count = pcm.Length - offset;
            int peak = 0;
            for (int i = offset; i + 1 < offset + count; i += 2)
            {
                int value = Math.Abs((int)(short)(pcm[i] | (pcm[i + 1] << 8)));
                if (value > peak) peak = value;
            }
            return Math.Min(1.0, peak / 32767.0);
        }
    }
}
