namespace CdBrenner.Core;

/// <summary>
/// Legt für die MP3-CD Kopien der Dateien in einem temporären Ordner an:
/// mit nummerierten Dateinamen und den bearbeiteten Tags. Die Originale bleiben unberührt.
/// </summary>
public static class Mp3CdPreparer
{
    public static void Prepare(IReadOnlyList<Track> tracks, string targetDir, Action<int>? onFile, CancellationToken ct)
    {
        Directory.CreateDirectory(targetDir);

        // ID3v2.3 wird von Autoradios am zuverlässigsten gelesen.
        TagLib.Id3v2.Tag.DefaultVersion = 3;
        TagLib.Id3v2.Tag.ForceDefaultVersion = true;

        for (int i = 0; i < tracks.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            onFile?.Invoke(i);
            var t = tracks[i];
            string dest = Path.Combine(targetDir, Naming.Mp3FileName(i + 1, tracks.Count, t.Artist, t.Title));
            File.Copy(t.FilePath, dest, overwrite: true);
            File.SetAttributes(dest, FileAttributes.Normal);
            WriteTags(dest, t, i + 1, tracks.Count);
        }
    }

    private static void WriteTags(string path, Track t, int number, int count)
    {
        using var f = TagLib.File.Create(path);
        f.GetTag(TagLib.TagTypes.Id3v2, create: true);
        var tag = f.Tag;
        tag.Title = Empty(t.Title);
        tag.Performers = string.IsNullOrWhiteSpace(t.Artist) ? [] : [t.Artist.Trim()];
        tag.Album = Empty(t.Album);
        tag.Genres = string.IsNullOrWhiteSpace(t.Genre) ? [] : [t.Genre.Trim()];
        tag.Year = uint.TryParse(t.Year, out var y) ? y : 0;
        tag.Track = (uint)number;
        tag.TrackCount = (uint)count;
        f.Save();
    }

    private static string? Empty(string s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}
