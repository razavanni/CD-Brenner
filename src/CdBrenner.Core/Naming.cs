using System.Text;

namespace CdBrenner.Core;

/// <summary>Dateinamen und CD-Namen, die auf CDs (Joliet) erlaubt sind.</summary>
public static class Naming
{
    private static readonly HashSet<char> Invalid =
        [.. Path.GetInvalidFileNameChars(), ';', '*', '?', ':', '"', '<', '>', '|', '/', '\\'];

    /// <summary>
    /// Dateiname auf der MP3-CD, z.B. "01 - Interpret - Titel.mp3".
    /// Die Nummer vorne sorgt dafür, dass Autoradios die Reihenfolge einhalten.
    /// </summary>
    public static string Mp3FileName(int number, int totalTracks, string artist, string title)
    {
        string prefix = number.ToString(totalTracks > 99 ? "000" : "00");
        string name = Clean(title);
        if (name.Length == 0) name = "Titel";
        string clean = Clean(artist);
        string baseName = clean.Length > 0 ? $"{prefix} - {clean} - {name}" : $"{prefix} - {name}";

        const string ext = ".mp3";
        int max = CdLimits.MaxJolietNameLength - ext.Length;
        if (baseName.Length > max) baseName = baseName[..max].TrimEnd(' ', '-', '.');
        return baseName + ext;
    }

    /// <summary>CD-Name (Laufwerksbezeichnung im Explorer), max. 15 Zeichen.</summary>
    public static string VolumeName(string discTitle)
    {
        var sb = new StringBuilder();
        foreach (char c in discTitle.Trim())
            if (char.IsLetterOrDigit(c) || c is ' ' or '_' or '-') sb.Append(c);
        string name = sb.ToString().Trim();
        if (name.Length == 0) name = "MP3-CD";
        return name.Length > CdLimits.MaxVolumeNameLength ? name[..CdLimits.MaxVolumeNameLength].TrimEnd() : name;
    }

    private static string Clean(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (char c in s.Trim())
            sb.Append(Invalid.Contains(c) || char.IsControl(c) ? '_' : c);
        return sb.ToString().Trim().TrimEnd('.');
    }
}
