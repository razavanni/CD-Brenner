// Prüft die Brenn-Engine ohne CD-Laufwerk:
// Audio-Umwandlung, MP3-CD-Abbild (ISO wird eingehängt und gelesen), IMAPI-Ereignisse, Laufwerkssuche.
using System.Diagnostics;
using System.Security.Cryptography;
using CdBrenner.Core;
using CdBrenner.Core.Imapi;
using NAudio.MediaFoundation;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

int failures = 0;
void Check(bool ok, string what)
{
    Console.WriteLine($"{(ok ? "OK  " : "FAIL")} {what}");
    if (!ok) failures++;
}

string work = Path.Combine(Path.GetTempPath(), "CdBrennerSmoke");
if (Directory.Exists(work)) Directory.Delete(work, true);
Directory.CreateDirectory(work);

// --- Test-MP3s erzeugen
MediaFoundationApi.Startup();
string MakeMp3(string name, int rate, int channels, double seconds)
{
    string path = Path.Combine(work, name);
    var sig = new SignalGenerator(rate, channels) { Frequency = 440, Gain = 0.2 }
        .Take(TimeSpan.FromSeconds(seconds));
    MediaFoundationEncoder.EncodeToMp3(new SampleToWaveProvider16(sig), path, 128000);
    return path;
}
string a = MakeMp3("stereo44.mp3", 44100, 2, 10);
string b = MakeMp3("mono48.mp3", 48000, 1, 2.5);   // kürzer als 4 s, anderes Format
string c = MakeMp3("stereo48.mp3", 48000, 2, 6);
string hashA = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(a)));

// --- Einlesen
var tracks = new[] { a, b, c }.Select(Track.Load).ToList();
Check(Math.Abs(tracks[0].Duration.TotalSeconds - 10) < 0.3, $"Dauer stereo44 = {tracks[0].Duration}");
Check(Math.Abs(tracks[1].Duration.TotalSeconds - 2.5) < 0.3, $"Dauer mono48 = {tracks[1].Duration}");
Check(tracks[0].Title == "stereo44", "Titel ohne Tags = Dateiname");

// --- Audio-Umwandlung
foreach (var (t, expectSeconds) in new[] { (tracks[0], 10.0), (tracks[1], 4.0), (tracks[2], 6.0) })
{
    string pcm = Path.Combine(work, t.FileName + ".pcm");
    long bytes = AudioConverter.ConvertToCdPcm(t.FilePath, pcm, null, CancellationToken.None);
    double seconds = bytes / (double)CdLimits.AudioBytesPerSecond;
    Check(bytes % 2352 == 0, $"{t.FileName}: {bytes} Bytes, Vielfaches von 2352");
    Check(Math.Abs(seconds - expectSeconds) < 0.15, $"{t.FileName}: {seconds:0.00} s (erwartet ~{expectSeconds})");
    Check(new FileInfo(pcm).Length == bytes, $"{t.FileName}: Dateigröße stimmt");
    // Signal ist nicht stumm (erstes Viertel prüfen)
    var data = File.ReadAllBytes(pcm);
    int peak = 0;
    for (int i = 0; i + 1 < data.Length / 4; i += 2) peak = Math.Max(peak, Math.Abs(BitConverter.ToInt16(data, i)));
    Check(peak > 3000, $"{t.FileName}: Audio vorhanden (Spitze {peak})");
}

// --- Kapazität
long sectors = CdLimits.AudioDiscSectors(tracks.Select(t => t.Duration));
Console.WriteLine($"     Audio-Kapazität: {sectors} Sektoren = {CdLimits.FormatMinutes(sectors)}");
Check(Math.Abs(sectors - ((750 + 150) + (300 + 150) + (450 + 150))) < 60, "Audio-Kapazität plausibel (inkl. 2 s Pausen, min. 4 s)");

// --- Namen
string longName = Naming.Mp3FileName(7, 12, "Ein sehr langer Interpret mit Namen", "Und ein noch viel längerer Titel: Teil 2/3?");
Check(longName.Length <= 64 && longName.StartsWith("07 - ") && longName.EndsWith(".mp3") && !longName.Contains(':'), $"Langer Name: '{longName}'");
Check(Naming.Mp3FileName(5, 120, "", "X") == "005 - X.mp3", "Dreistellige Nummer bei >99 Titeln");
Check(Naming.VolumeName("Sommer Hits 2026 Party!") == "Sommer Hits 202", $"CD-Name gekürzt: '{Naming.VolumeName("Sommer Hits 2026 Party!")}'");

// --- MP3-CD-Abbild mit bearbeiteten Daten
tracks[0].Title = "Erster Titel"; tracks[0].Artist = "Künstler Ä"; tracks[0].Album = "Mein Album"; tracks[0].Year = "2026"; tracks[0].Genre = "Pop";
tracks[1].Title = "Zweiter: Titel?"; tracks[1].Artist = "";
tracks[2].Title = "Dritter"; tracks[2].Artist = "Band";
var order = new List<Track> { tracks[2], tracks[0], tracks[1] }; // umsortiert

// Ereignisse des Dateisystem-Abbilds (prüft die COM-Ereignisanbindung)
string folder = Path.Combine(work, "prep");
Mp3CdPreparer.Prepare(order, folder, null, CancellationToken.None);
int events = 0;
var progress = new SyncProgress(p => { if (p.Fraction != null) events++; });
var img = Burner.CreateImage(folder, "TEST", null, progress, CancellationToken.None);
System.Runtime.InteropServices.Marshal.ReleaseComObject(img);
Check(events > 0, $"IMAPI-Ereignisse empfangen: {events}");

string iso = Path.Combine(work, "test.iso");
Burner.SaveMp3Iso(order, "Mein Album", iso);
Check(File.Exists(iso) && new FileInfo(iso).Length > 100_000, $"ISO erstellt ({new FileInfo(iso).Length / 1024} KB)");

// ISO einhängen und lesen
string Ps(string cmd)
{
    var psi = new ProcessStartInfo("powershell", $"-NoProfile -Command \"{cmd}\"") { RedirectStandardOutput = true, RedirectStandardError = true };
    using var proc = Process.Start(psi)!;
    string output = proc.StandardOutput.ReadToEnd() + proc.StandardError.ReadToEnd();
    proc.WaitForExit();
    return output.Trim();
}
string letter = Ps($"(Mount-DiskImage -ImagePath '{iso}' -PassThru | Get-Volume).DriveLetter");
try
{
    Check(letter.Length == 1, $"ISO eingehängt als {letter}:");
    string label = Ps($"(Get-Volume -DriveLetter {letter}).FileSystemLabel");
    Check(label == "Mein Album", $"CD-Name im Explorer: '{label}'");
    var files = Directory.GetFiles($"{letter}:\\").Select(Path.GetFileName).Order().ToArray();
    Console.WriteLine("     Dateien: " + string.Join(" | ", files));
    Check(files.SequenceEqual(["01 - Band - Dritter.mp3", "02 - Künstler Ä - Erster Titel.mp3", "03 - Zweiter_ Titel_.mp3"]), "Dateinamen und Reihenfolge");

    using var f = TagLib.File.Create($"{letter}:\\02 - Künstler Ä - Erster Titel.mp3");
    Check(f.Tag.Title == "Erster Titel" && f.Tag.FirstPerformer == "Künstler Ä" && f.Tag.Album == "Mein Album"
          && f.Tag.Year == 2026 && f.Tag.FirstGenre == "Pop" && f.Tag.Track == 2 && f.Tag.TrackCount == 3,
        $"Tags auf CD: {f.Tag.Title} / {f.Tag.FirstPerformer} / {f.Tag.Album} / {f.Tag.Year} / {f.Tag.FirstGenre} / {f.Tag.Track}/{f.Tag.TrackCount}");
}
finally
{
    Ps($"Dismount-DiskImage -ImagePath '{iso}' | Out-Null");
}

Check(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(a))) == hashA, "Originaldatei unverändert");

// --- Stream-Übergabe an IMAPI über dynamic (wie bei data.Write / tao.AddAudioTrack)
{
    string probeSrc = Path.Combine(work, "probe.bin");
    var probeBytes = new byte[300_000];
    new Random(42).NextBytes(probeBytes);
    File.WriteAllBytes(probeSrc, probeBytes);

    var stream = Burner.OpenStream(probeSrc);
    dynamic fsi = Drives.Create("IMAPI2FS.MsftFileSystemImage");
    fsi.ChooseImageDefaultsForMediaType(2);
    fsi.FileSystemsToCreate = 3;
    fsi.VolumeName = "PROBE";
    fsi.Root.AddFile("probe.bin", stream);
    dynamic res = fsi.CreateResultImage();
    var img2 = (System.Runtime.InteropServices.ComTypes.IStream)res.ImageStream;
    string iso2 = Path.Combine(work, "probe.iso");
    using (var fs = File.Create(iso2))
    {
        var buf = new byte[1 << 20];
        IntPtr rp = System.Runtime.InteropServices.Marshal.AllocHGlobal(4);
        while (true)
        {
            img2.Read(buf, buf.Length, rp);
            int n = System.Runtime.InteropServices.Marshal.ReadInt32(rp);
            if (n <= 0) break;
            fs.Write(buf, 0, n);
        }
        System.Runtime.InteropServices.Marshal.FreeHGlobal(rp);
    }
    System.Runtime.InteropServices.Marshal.ReleaseComObject(img2);
    System.Runtime.InteropServices.Marshal.ReleaseComObject(stream);

    string l2 = Ps($"(Mount-DiskImage -ImagePath '{iso2}' -PassThru | Get-Volume).DriveLetter");
    try
    {
        bool same = l2.Length == 1 && File.ReadAllBytes($"{l2}:\\probe.bin").AsSpan().SequenceEqual(probeBytes);
        Check(same, "COM-Stream über dynamic an IMAPI übergeben, Inhalt byte-identisch");
    }
    finally { Ps($"Dismount-DiskImage -ImagePath '{iso2}' | Out-Null"); }
}

// --- Projekt speichern/laden
var proj = new ProjectFile { DiscType = DiscType.Mp3, DiscTitle = "X", Tracks = [new ProjectTrack { Path = a, Title = "T" }] };
string projPath = Path.Combine(work, "p" + ProjectFile.Extension);
proj.Save(projPath);
var loaded = ProjectFile.Load(projPath);
Check(loaded.DiscType == DiscType.Mp3 && loaded.Tracks[0].Title == "T", "Projekt speichern/laden");

// --- Laufwerke
try
{
    var drives = Drives.GetBurners();
    Check(true, $"Laufwerkssuche ohne Fehler ({drives.Count} Brenner gefunden)");
    foreach (var d in drives) Console.WriteLine($"     {d.DisplayName}: {Drives.GetMediaInfo(d.UniqueId).Message}");
}
catch (Exception ex) { Check(false, "Laufwerkssuche: " + ex.Message); }

Console.WriteLine(failures == 0 ? "\nALLE TESTS OK" : $"\n{failures} FEHLER");
return failures == 0 ? 0 : 1;

sealed class SyncProgress(Action<BurnProgress> action) : IProgress<BurnProgress>
{
    public void Report(BurnProgress value) => action(value);
}
