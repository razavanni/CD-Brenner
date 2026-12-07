using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace CdBrenner.Core;

/// <summary>Wandelt MP3 in das Format einer Audio-CD um: 44,1 kHz, 16 Bit, Stereo, rohes PCM ohne Header.</summary>
public static class AudioConverter
{
    /// <summary>Schreibt die CD-Audiodaten nach <paramref name="outPath"/> und gibt die Länge in Bytes zurück.</summary>
    public static long ConvertToCdPcm(string mp3Path, string outPath, Action<double>? progress, CancellationToken ct)
    {
        using var reader = new Mp3FileReader(mp3Path);
        ISampleProvider samples = reader.ToSampleProvider();

        samples = samples.WaveFormat.Channels switch
        {
            1 => new MonoToStereoSampleProvider(samples),
            2 => samples,
            _ => throw new NotSupportedException($"{Path.GetFileName(mp3Path)}: mehr als 2 Kanäle werden nicht unterstützt."),
        };
        if (samples.WaveFormat.SampleRate != 44100)
            samples = new WdlResamplingSampleProvider(samples, 44100);

        var pcm = new SampleToWaveProvider16(samples);

        long written = 0;
        var buffer = new byte[CdLimits.AudioSectorBytes * 64];
        using (var output = new FileStream(outPath, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20))
        {
            int read;
            while ((read = pcm.Read(buffer, 0, buffer.Length)) > 0)
            {
                ct.ThrowIfCancellationRequested();
                output.Write(buffer, 0, read);
                written += read;
                if (reader.Length > 0) progress?.Invoke(Math.Min(1.0, (double)reader.Position / reader.Length));
            }

            // Mindestlänge 4 s und auf volle Sektoren auffüllen (Stille).
            long target = Math.Max(written, (long)CdLimits.MinTrackSeconds * CdLimits.AudioBytesPerSecond);
            long remainder = target % CdLimits.AudioSectorBytes;
            if (remainder != 0) target += CdLimits.AudioSectorBytes - remainder;
            Array.Clear(buffer);
            while (written < target)
            {
                int n = (int)Math.Min(buffer.Length, target - written);
                output.Write(buffer, 0, n);
                written += n;
            }
        }
        progress?.Invoke(1.0);
        return written;
    }
}
