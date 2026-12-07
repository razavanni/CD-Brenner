namespace CdBrenner.Core;

/// <summary>Feste Größen von CDs und die Kapazitätsrechnung.</summary>
public static class CdLimits
{
    public const int AudioSectorBytes = 2352;          // 1/75 Sekunde Stereo-PCM
    public const int DataSectorBytes = 2048;
    public const int SectorsPerSecond = 75;            // 1x = 75 Sektoren/s
    public const int AudioBytesPerSecond = 44100 * 2 * 2;
    public const int TrackGapSectors = 2 * SectorsPerSecond; // Track-at-Once: 2 s Pause je Titel
    public const int MinTrackSeconds = 4;              // Red Book: Titel mindestens 4 s
    public const int MaxAudioTracks = 99;
    public const int Default80MinSectors = 360_000;    // 80-Minuten-Rohling
    public const int MaxVolumeNameLength = 15;
    public const int MaxJolietNameLength = 64;

    /// <summary>Sektoren, die ein Titel auf einer Audio-CD belegt (ohne Pause).</summary>
    public static long AudioTrackSectors(TimeSpan duration)
    {
        double seconds = Math.Max(duration.TotalSeconds, MinTrackSeconds);
        return (long)Math.Ceiling(seconds * SectorsPerSecond);
    }

    /// <summary>Gesamtbedarf einer Audio-CD in Sektoren, inkl. Pausen.</summary>
    public static long AudioDiscSectors(IEnumerable<TimeSpan> durations) =>
        durations.Sum(d => AudioTrackSectors(d) + TrackGapSectors);

    /// <summary>Gesamtbedarf einer MP3-CD in Sektoren, inkl. grober Reserve für das Dateisystem.</summary>
    public static long DataDiscSectors(IEnumerable<long> fileSizes)
    {
        const long overheadSectors = 600; // Verzeichnisse, ISO9660 + Joliet, ~1,2 MB
        return overheadSectors + fileSizes.Sum(s => (s + DataSectorBytes - 1) / DataSectorBytes);
    }

    public static string FormatMinutes(long audioSectors)
    {
        long totalSeconds = audioSectors / SectorsPerSecond;
        return $"{totalSeconds / 60}:{totalSeconds % 60:00}";
    }

    public static string FormatMegabytes(long dataSectors) =>
        $"{dataSectors * DataSectorBytes / (1024.0 * 1024.0):0} MB";
}
