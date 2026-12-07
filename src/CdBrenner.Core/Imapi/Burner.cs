using System.Runtime.InteropServices;
using ComIStream = System.Runtime.InteropServices.ComTypes.IStream;

namespace CdBrenner.Core.Imapi;

/// <summary>Fortschritt für die Anzeige. <see cref="Fraction"/> = null bedeutet "läuft, Dauer unbekannt".</summary>
public sealed record BurnProgress(string Text, double? Fraction);

public sealed class BurnOptions
{
    public required string RecorderId { get; init; }
    /// <summary>Schreibgeschwindigkeit in Sektoren/s, 0 = maximal.</summary>
    public int WriteSpeedSectors { get; init; }
    public bool CloseDisc { get; init; } = true;
    public bool EjectWhenDone { get; init; } = true;
    public string DiscTitle { get; init; } = "";
}

/// <summary>
/// Brennt über IMAPI2, die eingebaute Brennschnittstelle von Windows.
/// Alle Methoden blockieren und müssen auf einem Hintergrund-Thread (MTA) laufen.
/// </summary>
public static class Burner
{
    private static string NewTempDir() =>
        Path.Combine(Path.GetTempPath(), "CdBrenner", Guid.NewGuid().ToString("N"));

    // ---------------------------------------------------------------- Audio-CD

    public static void BurnAudio(IReadOnlyList<Track> tracks, BurnOptions o, IProgress<BurnProgress> p, CancellationToken ct)
    {
        if (tracks.Count == 0) throw new InvalidOperationException("Keine Titel vorhanden.");
        if (tracks.Count > CdLimits.MaxAudioTracks)
            throw new InvalidOperationException($"Eine Audio-CD kann höchstens {CdLimits.MaxAudioTracks} Titel enthalten.");

        string temp = NewTempDir();
        Directory.CreateDirectory(temp);
        try
        {
            EnsureTempSpace(temp, CdLimits.AudioDiscSectors(tracks.Select(t => t.Duration)) * CdLimits.AudioSectorBytes);

            // 1) MP3 -> CD-Audio
            var pcmFiles = new string[tracks.Count];
            var sectors = new long[tracks.Count];
            for (int i = 0; i < tracks.Count; i++)
            {
                int index = i;
                string text = $"Titel {i + 1} von {tracks.Count} wird umgewandelt …";
                pcmFiles[i] = Path.Combine(temp, $"{i + 1:000}.pcm");
                long bytes = AudioConverter.ConvertToCdPcm(tracks[i].FilePath, pcmFiles[i],
                    f => p.Report(new BurnProgress(text, (index + f) / tracks.Count)), ct);
                sectors[i] = bytes / CdLimits.AudioSectorBytes;
            }

            // 2) Brennen
            ct.ThrowIfCancellationRequested();
            p.Report(new BurnProgress("Brenner wird vorbereitet …", null));
            dynamic rec = Drives.OpenRecorder(o.RecorderId);
            dynamic tao = Drives.Create("IMAPI2.MsftDiscFormat2TrackAtOnce");
            if (!(bool)tao.IsRecorderSupported(rec))
                throw new InvalidOperationException("Dieses Laufwerk kann keine Audio-CDs brennen.");
            if (!(bool)tao.IsCurrentMediaSupported(rec))
                throw new InvalidOperationException("Bitte eine leere CD-R oder CD-RW einlegen.");
            EnsureBlank(o.RecorderId);

            tao.Recorder = rec;
            tao.ClientName = Drives.ClientName;
            tao.DoNotFinalizeMedia = !o.CloseDisc;
            if (o.WriteSpeedSectors > 0) tao.SetWriteSpeed(o.WriteSpeedSectors, false);

            long total = sectors.Sum();
            long done = 0;
            int current = 0;
            var handler = new ImapiEvents.FormatUpdate((_, args) =>
            {
                try
                {
                    dynamic a = args;
                    int action = a.CurrentAction;
                    if (action == 2) // schreibt
                    {
                        long written = Math.Max(0, (long)a.LastWrittenLba - (long)a.StartLba);
                        double f = total > 0 ? (done + written) / (double)total : 0;
                        p.Report(new BurnProgress($"Titel {current + 1} von {tracks.Count} wird gebrannt …", Math.Min(f, 1.0)));
                    }
                }
                catch { /* Fortschrittsanzeige darf das Brennen nie abbrechen */ }
            });

            using var sub = ImapiEvents.Subscribe(tao, ImapiEvents.TrackAtOnceEvents, ImapiEvents.DispIdFormatUpdate, handler);
            using var reg = ct.Register(() => Task.Run(() => { try { tao.CancelAddTrack(); } catch { } }));

            tao.PrepareMedia();
            bool completed = false;
            try
            {
                int free = tao.FreeSectorsOnMedia;
                long needed = total + (long)tracks.Count * CdLimits.TrackGapSectors;
                if (free > 0 && needed > free)
                    throw new InvalidOperationException(
                        $"Die Titel sind zu lang für diese CD ({CdLimits.FormatMinutes(needed)} von {CdLimits.FormatMinutes(free)} Min.).");

                for (current = 0; current < pcmFiles.Length; current++)
                {
                    ct.ThrowIfCancellationRequested();
                    ComIStream stream = OpenStream(pcmFiles[current]);
                    try { RunCancellable(() => tao.AddAudioTrack(stream), ct); }
                    finally { Marshal.ReleaseComObject(stream); }
                    done += sectors[current];
                }
                completed = true;
            }
            finally
            {
                p.Report(new BurnProgress(o.CloseDisc ? "CD wird abgeschlossen …" : "Brennvorgang wird beendet …", null));
                // Nach einem Fehler/Abbruch darf ReleaseMedia den eigentlichen Fehler nicht überdecken.
                try { tao.ReleaseMedia(); } catch (COMException) when (!completed) { }
            }

            if (o.EjectWhenDone) Drives.Eject(o.RecorderId);
        }
        finally
        {
            TryDelete(temp);
        }
    }

    // ---------------------------------------------------------------- MP3-CD

    public static void BurnMp3(IReadOnlyList<Track> tracks, BurnOptions o, IProgress<BurnProgress> p, CancellationToken ct)
    {
        if (tracks.Count == 0) throw new InvalidOperationException("Keine Titel vorhanden.");

        string temp = NewTempDir();
        try
        {
            EnsureTempSpace(Path.GetTempPath(), tracks.Sum(t => t.FileSize) + (50L << 20));
            Mp3CdPreparer.Prepare(tracks, temp,
                i => p.Report(new BurnProgress($"Datei {i + 1} von {tracks.Count} wird vorbereitet …", (double)i / tracks.Count)), ct);

            ct.ThrowIfCancellationRequested();
            p.Report(new BurnProgress("Brenner wird vorbereitet …", null));
            dynamic rec = Drives.OpenRecorder(o.RecorderId);
            dynamic data = Drives.Create("IMAPI2.MsftDiscFormat2Data");
            if (!(bool)data.IsCurrentMediaSupported(rec))
                throw new InvalidOperationException("Bitte eine leere CD einlegen.");
            EnsureBlank(o.RecorderId);

            data.Recorder = rec;
            data.ClientName = Drives.ClientName;
            data.ForceMediaToBeClosed = o.CloseDisc;
            if (o.WriteSpeedSectors > 0) data.SetWriteSpeed(o.WriteSpeedSectors, false);

            ComIStream image = CreateImage(temp, Naming.VolumeName(o.DiscTitle), rec, p, ct);
            try
            {
                var handler = new ImapiEvents.FormatUpdate((_, args) =>
                {
                    try
                    {
                        dynamic a = args;
                        int action = a.CurrentAction;
                        switch (action)
                        {
                            case 4: // schreibt
                                long count = a.SectorCount;
                                long written = Math.Max(0, (long)a.LastWrittenLba - (long)a.StartLba);
                                p.Report(new BurnProgress("Dateien werden gebrannt …", count > 0 ? Math.Min(1.0, written / (double)count) : null));
                                break;
                            case 5:
                                p.Report(new BurnProgress("CD wird abgeschlossen …", null));
                                break;
                            case 7:
                                p.Report(new BurnProgress("CD wird überprüft …", null));
                                break;
                        }
                    }
                    catch { /* Fortschrittsanzeige darf das Brennen nie abbrechen */ }
                });
                using var sub = ImapiEvents.Subscribe(data, ImapiEvents.DataEvents, ImapiEvents.DispIdFormatUpdate, handler);
                using var reg = ct.Register(() => Task.Run(() => { try { data.CancelWrite(); } catch { } }));
                RunCancellable(() => data.Write(image), ct);
            }
            finally
            {
                Marshal.ReleaseComObject(image);
            }

            if (o.EjectWhenDone) Drives.Eject(o.RecorderId);
        }
        finally
        {
            TryDelete(temp);
        }
    }

    /// <summary>Erstellt das ISO9660+Joliet-Abbild eines Ordners. Ohne Brenner wird von einer 80-Min-CD-R ausgegangen.</summary>
    internal static ComIStream CreateImage(string folder, string volumeName, object? recorder, IProgress<BurnProgress>? p, CancellationToken ct)
    {
        p?.Report(new BurnProgress("CD-Abbild wird erstellt …", null));
        dynamic fsi = Drives.Create("IMAPI2FS.MsftFileSystemImage");
        if (recorder != null) fsi.ChooseImageDefaults(recorder);
        else fsi.ChooseImageDefaultsForMediaType(2); // CD-R
        fsi.FileSystemsToCreate = 1 | 2;               // ISO9660 + Joliet
        fsi.VolumeName = volumeName;

        var handler = new ImapiEvents.FileSystemUpdate((_, file, copied, total) =>
            p?.Report(new BurnProgress("CD-Abbild wird erstellt …", total > 0 ? copied / (double)total : null)));
        using (ImapiEvents.Subscribe(fsi, ImapiEvents.FileSystemImageEvents, ImapiEvents.DispIdFileSystemUpdate, handler))
        {
            fsi.Root.AddTree(folder, false);
        }
        ct.ThrowIfCancellationRequested();
        dynamic result = fsi.CreateResultImage();
        return (ComIStream)result.ImageStream;
    }

    /// <summary>Schreibt das MP3-CD-Abbild als ISO-Datei (zum Prüfen ohne Brenner).</summary>
    public static void SaveMp3Iso(IReadOnlyList<Track> tracks, string discTitle, string isoPath, CancellationToken ct = default)
    {
        string temp = NewTempDir();
        try
        {
            Mp3CdPreparer.Prepare(tracks, temp, null, ct);
            ComIStream image = CreateImage(temp, Naming.VolumeName(discTitle), null, null, ct);
            try
            {
                using var file = File.Create(isoPath);
                var buffer = new byte[1 << 20];
                IntPtr readPtr = Marshal.AllocHGlobal(sizeof(int));
                try
                {
                    while (true)
                    {
                        image.Read(buffer, buffer.Length, readPtr);
                        int read = Marshal.ReadInt32(readPtr);
                        if (read <= 0) break;
                        file.Write(buffer, 0, read);
                    }
                }
                finally { Marshal.FreeHGlobal(readPtr); }
            }
            finally { Marshal.ReleaseComObject(image); }
        }
        finally { TryDelete(temp); }
    }

    // ---------------------------------------------------------------- CD-RW löschen

    public static void EraseRewritable(string recorderId, IProgress<BurnProgress> p)
    {
        dynamic rec = Drives.OpenRecorder(recorderId);
        dynamic erase = Drives.Create("IMAPI2.MsftDiscFormat2Erase");
        if (!(bool)erase.IsCurrentMediaSupported(rec))
            throw new InvalidOperationException("Die eingelegte CD kann nicht gelöscht werden (nur CD-RW).");
        erase.Recorder = rec;
        erase.ClientName = Drives.ClientName;
        erase.FullErase = false;

        p.Report(new BurnProgress("CD-RW wird gelöscht …", null));
        var handler = new ImapiEvents.EraseUpdate((_, elapsed, total) =>
            p.Report(new BurnProgress("CD-RW wird gelöscht …", total > 0 ? Math.Min(1.0, elapsed / (double)total) : null)));
        using (ImapiEvents.Subscribe(erase, ImapiEvents.EraseEvents, ImapiEvents.DispIdFormatUpdate, handler))
        {
            erase.EraseMedia();
        }
    }

    // ---------------------------------------------------------------- Hilfen

    private static void EnsureBlank(string recorderId)
    {
        var info = Drives.GetMediaInfo(recorderId);
        if (info.State != MediaState.Blank)
            throw new InvalidOperationException(info.Message);
    }

    /// <summary>Wandelt den COM-Fehler nach einem Abbruch in eine OperationCanceledException um.</summary>
    private static void RunCancellable(Action action, CancellationToken ct)
    {
        try { action(); }
        catch (COMException) when (ct.IsCancellationRequested) { throw new OperationCanceledException(ct); }
    }

    private static void EnsureTempSpace(string path, long bytesNeeded)
    {
        string? root = Path.GetPathRoot(Path.GetFullPath(path));
        if (string.IsNullOrEmpty(root)) return;
        var drive = new DriveInfo(root);
        if (drive.IsReady && drive.AvailableFreeSpace < bytesNeeded + (100L << 20))
            throw new IOException(
                $"Zu wenig freier Speicher auf {root} für temporäre Dateien (benötigt ca. {bytesNeeded >> 20} MB).");
    }

    private static void TryDelete(string dir)
    {
        try { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); } catch { /* wird beim nächsten Mal aufgeräumt */ }
    }

    /// <summary>Löscht übrig gebliebene Temp-Ordner älterer Läufe.</summary>
    public static void CleanupOldTempFiles()
    {
        string root = Path.Combine(Path.GetTempPath(), "CdBrenner");
        if (!Directory.Exists(root)) return;
        foreach (var dir in Directory.GetDirectories(root))
            if (Directory.GetLastWriteTimeUtc(dir) < DateTime.UtcNow.AddHours(-12)) TryDelete(dir);
    }

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true, PreserveSig = false)]
    private static extern void SHCreateStreamOnFileEx(string file, uint mode, uint attributes, bool create,
        ComIStream? template, out ComIStream stream);

    internal static ComIStream OpenStream(string path)
    {
        const uint STGM_READ = 0x0, STGM_SHARE_DENY_WRITE = 0x20;
        SHCreateStreamOnFileEx(path, STGM_READ | STGM_SHARE_DENY_WRITE, 0, false, null, out var stream);
        return stream;
    }
}
