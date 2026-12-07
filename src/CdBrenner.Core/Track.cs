using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace CdBrenner.Core;

/// <summary>Ein Titel in der Zusammenstellung. Die Originaldatei wird nie verändert.</summary>
public sealed class Track : INotifyPropertyChanged
{
    private int _number;
    private string _title = "";
    private string _artist = "";
    private string _album = "";
    private string _year = "";
    private string _genre = "";
    private bool _isMissing;

    public required string FilePath { get; init; }
    public TimeSpan Duration { get; init; }
    public long FileSize { get; init; }

    public string FileName => Path.GetFileName(FilePath);
    public string DurationText => Duration.TotalHours >= 1
        ? Duration.ToString(@"h\:mm\:ss")
        : Duration.ToString(@"m\:ss");

    public int Number { get => _number; set => Set(ref _number, value); }
    public string Title { get => _title; set => Set(ref _title, value ?? ""); }
    public string Artist { get => _artist; set => Set(ref _artist, value ?? ""); }
    public string Album { get => _album; set => Set(ref _album, value ?? ""); }
    public string Genre { get => _genre; set => Set(ref _genre, value ?? ""); }
    public bool IsMissing { get => _isMissing; set => Set(ref _isMissing, value); }

    /// <summary>Jahr als Text, damit man im Raster frei tippen kann. Nur Ziffern werden übernommen.</summary>
    public string Year
    {
        get => _year;
        set => Set(ref _year, new string((value ?? "").Where(char.IsDigit).Take(4).ToArray()));
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    /// <summary>Liest eine MP3-Datei samt vorhandener Tags ein.</summary>
    public static Track Load(string path)
    {
        var info = new FileInfo(path);
        string title = Path.GetFileNameWithoutExtension(path), artist = "", album = "", genre = "", year = "";
        TimeSpan duration = TimeSpan.Zero;

        try
        {
            using var f = TagLib.File.Create(path);
            if (!string.IsNullOrWhiteSpace(f.Tag.Title)) title = f.Tag.Title.Trim();
            artist = (f.Tag.FirstPerformer ?? f.Tag.FirstAlbumArtist ?? "").Trim();
            album = (f.Tag.Album ?? "").Trim();
            genre = (f.Tag.FirstGenre ?? "").Trim();
            if (f.Tag.Year > 0) year = f.Tag.Year.ToString();
            duration = f.Properties?.Duration ?? TimeSpan.Zero;
        }
        catch
        {
            // Defekte Tags: Dateiname als Titel verwenden, Dauer unten ermitteln.
        }

        if (duration <= TimeSpan.Zero)
        {
            try
            {
                using var reader = new NAudio.Wave.Mp3FileReader(path);
                duration = reader.TotalTime;
            }
            catch { /* Dauer bleibt unbekannt */ }
        }

        return new Track
        {
            FilePath = path,
            FileSize = info.Length,
            Duration = duration,
            Title = title,
            Artist = artist,
            Album = album,
            Genre = genre,
            Year = year,
        };
    }
}
