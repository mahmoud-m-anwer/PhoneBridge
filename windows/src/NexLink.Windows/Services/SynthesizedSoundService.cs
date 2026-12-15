using System.IO;
using System.Media;

namespace NexLink.Windows.Services;

/// <summary>
/// Generates clean, zero-dependency 16-bit 44.1kHz PCM harmonic notification chimes in memory.
/// </summary>
public static class SynthesizedSoundService
{
    public static IReadOnlyList<string> AvailableSoundStyles { get; } =
    [
        "SubtleChime",
        "CrystalPulse",
        "TacticalClick",
        "WarmChord",
        "Silent"
    ];

    public static void PlayNotificationChime(string styleName)
    {
        if (string.Equals(styleName, "Silent", StringComparison.OrdinalIgnoreCase))
            return;

        Task.Run(() =>
        {
            try
            {
                byte[] wav = styleName switch
                {
                    "CrystalPulse" => SynthesizeTwoToneWav(880.0, 1318.5, durationMs: 210, amplitude: 0.22),
                    "TacticalClick" => SynthesizeTwoToneWav(520.0, 780.0, durationMs: 110, amplitude: 0.25),
                    "WarmChord" => SynthesizeTwoToneWav(440.0, 554.37, durationMs: 260, amplitude: 0.20),
                    _ => SynthesizeTwoToneWav(587.33, 880.0, durationMs: 185, amplitude: 0.18) // SubtleChime (D5 -> A5)
                };

                using var ms = new MemoryStream(wav);
                using var player = new SoundPlayer(ms);
                player.PlaySync();
            }
            catch
            {
            }
        });
    }

    private static byte[] SynthesizeTwoToneWav(double freqA, double freqB, int durationMs, double amplitude)
    {
        const int sampleRate = 44100;
        int totalSamples = sampleRate * durationMs / 1000;
        int halfPoint = totalSamples / 2;
        int dataBytes = totalSamples * 2;

        using var ms = new MemoryStream(44 + dataBytes);
        using var bw = new BinaryWriter(ms);

        // RIFF WAVE Header
        bw.Write("RIFF"u8);
        bw.Write(36 + dataBytes);
        bw.Write("WAVE"u8);
        bw.Write("fmt "u8);
        bw.Write(16);
        bw.Write((short)1); // PCM
        bw.Write((short)1); // Mono
        bw.Write(sampleRate);
        bw.Write(sampleRate * 2);
        bw.Write((short)2);
        bw.Write((short)16);
        bw.Write("data"u8);
        bw.Write(dataBytes);

        for (int i = 0; i < totalSamples; i++)
        {
            double t = (double)i / sampleRate;
            double freq = i < halfPoint ? freqA : freqB;
            int localIdx = i < halfPoint ? i : i - halfPoint;
            int localLen = i < halfPoint ? halfPoint : totalSamples - halfPoint;

            // Smooth attack + exponential decay envelope (no clicks!)
            double attack = Math.Min(1.0, localIdx / (sampleRate * 0.008));
            double decay = Math.Exp(-4.5 * localIdx / localLen);
            double sample = Math.Sin(2.0 * Math.PI * freq * t) * amplitude * attack * decay;

            short pcm = (short)Math.Clamp(sample * short.MaxValue, short.MinValue, short.MaxValue);
            bw.Write(pcm);
        }

        return ms.ToArray();
    }
}
