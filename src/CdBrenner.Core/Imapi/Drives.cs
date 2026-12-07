using System.Runtime.InteropServices;

namespace CdBrenner.Core.Imapi;

public sealed record DriveEntry(string UniqueId, string DisplayName)
{
    public override string ToString() => DisplayName;
}

public enum MediaState
{
    NoMedia,
    Unsupported,
    Blank,
    NotBlank,
}

public sealed record MediaInfo(
    MediaState State,
    string TypeName,
    bool IsRewritable,
    int FreeSectors,
    int SpeedDivisor,
    int[] WriteSpeedsSectors,
    string Message);

/// <summary>Laufwerke und eingelegte Medien über IMAPI2 abfragen.</summary>
public static class Drives
{
    public const string ClientName = "CD-Brenner";

    internal static dynamic Create(string progId) =>
        Activator.CreateInstance(Type.GetTypeFromProgID(progId, throwOnError: true)!)!;

    internal static dynamic OpenRecorder(string uniqueId)
    {
        dynamic rec = Create("IMAPI2.MsftDiscRecorder2");
        rec.InitializeDiscRecorder(uniqueId);
        return rec;
    }

    public static List<DriveEntry> GetBurners()
    {
        var result = new List<DriveEntry>();
        dynamic master = Create("IMAPI2.MsftDiscMaster2");
        if (!(bool)master.IsSupportedEnvironment) return result;

        int count = master.Count;
        for (int i = 0; i < count; i++)
        {
            string id = master[i];
            try
            {
                dynamic rec = OpenRecorder(id);
                dynamic data = Create("IMAPI2.MsftDiscFormat2Data");
                if (!(bool)data.IsRecorderSupported(rec)) continue; // reines Leselaufwerk

                string letter = "";
                if (rec.VolumePathNames is object[] paths && paths.Length > 0)
                    letter = paths[0]?.ToString()?.TrimEnd('\\') ?? "";
                string name = $"{letter}  {((string)rec.VendorId).Trim()} {((string)rec.ProductId).Trim()}".Trim();
                result.Add(new DriveEntry(id, name));
            }
            catch (COMException)
            {
                // Laufwerk gerade nicht ansprechbar – überspringen.
            }
        }
        return result;
    }

    public static MediaInfo GetMediaInfo(string uniqueId)
    {
        dynamic rec = OpenRecorder(uniqueId);
        dynamic data = Create("IMAPI2.MsftDiscFormat2Data");
        data.Recorder = rec;
        data.ClientName = ClientName;

        int type;
        try { type = data.CurrentPhysicalMediaType; }
        catch (COMException)
        {
            return new MediaInfo(MediaState.NoMedia, "", false, 0, 75, [], "Keine CD eingelegt");
        }

        string typeName = MediaTypeName(type);
        int divisor = type switch { <= 3 => 75, >= 17 => 2195, _ => 675 };
        bool rewritable = type is 3 or 5 or 7 or 10 or 13 or 16 or 19;

        if (!(bool)data.IsCurrentMediaSupported(rec))
            return new MediaInfo(MediaState.Unsupported, typeName, rewritable, 0, divisor, [],
                type == 1 ? "Eingelegte CD ist nicht beschreibbar" : $"{typeName} wird nicht unterstützt");

        bool blank = data.MediaHeuristicallyBlank;
        int free = data.FreeSectorsOnMedia;

        int[] speeds = [];
        try
        {
            if (data.SupportedWriteSpeeds is object[] raw)
                speeds = raw.Select(Convert.ToInt32).Where(s => s > 0).Distinct().OrderDescending().ToArray();
        }
        catch (COMException) { /* Laufwerk liefert keine Liste – dann nur "Maximal" */ }

        if (!blank)
            return new MediaInfo(MediaState.NotBlank, typeName, rewritable, free, divisor, speeds,
                rewritable ? $"{typeName} ist nicht leer – zuerst löschen" : $"{typeName} ist bereits beschrieben");

        return new MediaInfo(MediaState.Blank, typeName, rewritable, free, divisor, speeds,
            $"{typeName} leer – {CdLimits.FormatMinutes(free)} Min. / {CdLimits.FormatMegabytes(free)} frei");
    }

    public static void Eject(string uniqueId)
    {
        try { OpenRecorder(uniqueId).EjectMedia(); }
        catch (COMException) { /* Laufwerk ohne Auswurfmechanik */ }
    }

    private static string MediaTypeName(int type) => type switch
    {
        1 => "CD-ROM",
        2 => "CD-R",
        3 => "CD-RW",
        >= 4 and <= 13 => "DVD",
        >= 14 and <= 16 => "HD-DVD",
        >= 17 and <= 19 => "Blu-ray",
        _ => "Unbekanntes Medium",
    };
}
