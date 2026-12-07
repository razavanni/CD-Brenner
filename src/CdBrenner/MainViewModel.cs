using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using CdBrenner.Core;
using CdBrenner.Core.Imapi;

namespace CdBrenner;

public sealed record SpeedOption(int SectorsPerSecond, string Label)
{
    public override string ToString() => Label;
}

/// <summary>Zustand des Hauptfensters: Titelliste, CD-Einstellungen, Laufwerk, Fortschritt.</summary>
public sealed class MainViewModel : INotifyPropertyChanged
{
    private static readonly SpeedOption MaxSpeed = new(0, "Maximal");

    public MainViewModel()
    {
        Tracks.CollectionChanged += OnTracksChanged;
        Speeds.Add(MaxSpeed);
        _selectedSpeed = MaxSpeed;
        UpdateCapacity();
    }

    // ------------------------------------------------------------ Titel

    public ObservableCollection<Track> Tracks { get; } = [];
    public bool HasTracks => Tracks.Count > 0;

    private void OnTracksChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.OldItems != null)
            foreach (Track t in e.OldItems) t.PropertyChanged -= OnTrackPropertyChanged;
        if (e.NewItems != null)
            foreach (Track t in e.NewItems) t.PropertyChanged += OnTrackPropertyChanged;
        for (int i = 0; i < Tracks.Count; i++) Tracks[i].Number = i + 1;
        IsDirty = true;
        UpdateCapacity();
        OnPropertyChanged(nameof(HasTracks));
    }

    private void OnTrackPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(Track.Number)) IsDirty = true;
    }

    public void Insert(IEnumerable<Track> tracks, int index)
    {
        index = Math.Clamp(index, 0, Tracks.Count);
        foreach (var t in tracks) Tracks.Insert(index++, t);
    }

    public void MoveTo(Track track, int newIndex)
    {
        int old = Tracks.IndexOf(track);
        if (old < 0) return;
        if (newIndex > old) newIndex--; // Eintrag wird vorher entfernt
        newIndex = Math.Clamp(newIndex, 0, Tracks.Count - 1);
        if (old != newIndex) Tracks.Move(old, newIndex);
    }

    /// <summary>Verschiebt die ausgewählten Titel um eine Position nach oben (-1) oder unten (+1).</summary>
    public void MoveSelected(IList<Track> selected, int delta)
    {
        var indices = selected.Select(Tracks.IndexOf).Where(i => i >= 0).Order().ToList();
        if (indices.Count == 0) return;
        if (delta < 0 && indices[0] == 0) return;
        if (delta > 0 && indices[^1] == Tracks.Count - 1) return;
        if (delta > 0) indices.Reverse();
        foreach (int i in indices) Tracks.Move(i, i + delta);
    }

    // ------------------------------------------------------------ CD

    private DiscType _discType = DiscType.Audio;
    public DiscType DiscType
    {
        get => _discType;
        set
        {
            if (!Set(ref _discType, value)) return;
            IsDirty = true;
            OnPropertyChanged(nameof(IsAudio));
            OnPropertyChanged(nameof(IsMp3));
            UpdateCapacity();
        }
    }
    public bool IsAudio { get => DiscType == DiscType.Audio; set { if (value) DiscType = DiscType.Audio; } }
    public bool IsMp3 { get => DiscType == DiscType.Mp3; set { if (value) DiscType = DiscType.Mp3; } }

    private string _discTitle = "";
    public string DiscTitle { get => _discTitle; set { if (Set(ref _discTitle, value ?? "")) IsDirty = true; } }

    // Felder zum gemeinsamen Setzen für mehrere Titel
    private string _batchArtist = "", _batchAlbum = "", _batchYear = "", _batchGenre = "";
    public string BatchArtist { get => _batchArtist; set => Set(ref _batchArtist, value ?? ""); }
    public string BatchAlbum { get => _batchAlbum; set => Set(ref _batchAlbum, value ?? ""); }
    public string BatchYear { get => _batchYear; set => Set(ref _batchYear, value ?? ""); }
    public string BatchGenre { get => _batchGenre; set => Set(ref _batchGenre, value ?? ""); }

    /// <summary>Setzt die ausgefüllten Felder bei allen übergebenen Titeln. Leere Felder bleiben unverändert.</summary>
    public int ApplyBatch(IEnumerable<Track> targets)
    {
        int n = 0;
        foreach (var t in targets)
        {
            if (BatchArtist.Trim().Length > 0) t.Artist = BatchArtist.Trim();
            if (BatchAlbum.Trim().Length > 0) t.Album = BatchAlbum.Trim();
            if (BatchYear.Trim().Length > 0) t.Year = BatchYear.Trim();
            if (BatchGenre.Trim().Length > 0) t.Genre = BatchGenre.Trim();
            n++;
        }
        return n;
    }

    public bool HasBatchValues =>
        (BatchArtist + BatchAlbum + BatchYear + BatchGenre).Trim().Length > 0;

    // ------------------------------------------------------------ Laufwerk

    public ObservableCollection<DriveEntry> Drives { get; } = [];

    private DriveEntry? _selectedDrive;
    public DriveEntry? SelectedDrive { get => _selectedDrive; set => Set(ref _selectedDrive, value); }

    private MediaInfo? _media;
    public MediaInfo? Media
    {
        get => _media;
        set
        {
            if (!Set(ref _media, value)) return;
            OnPropertyChanged(nameof(MediaText));
            OnPropertyChanged(nameof(CanErase));
            UpdateSpeeds();
            UpdateCapacity();
        }
    }

    public string MediaText => SelectedDrive == null
        ? (DriveError != null ? "Brennersuche fehlgeschlagen: " + DriveError
           : Drives.Count == 0 ? "Kein CD-Brenner gefunden" : "")
        : Media?.Message ?? "Wird geprüft …";

    private string? _driveError;
    public string? DriveError
    {
        get => _driveError;
        set { _driveError = value; OnPropertyChanged(nameof(MediaText)); }
    }

    public bool CanErase => Media is { IsRewritable: true } and { State: MediaState.Blank or MediaState.NotBlank };

    public ObservableCollection<SpeedOption> Speeds { get; } = [];

    private SpeedOption _selectedSpeed;
    public SpeedOption SelectedSpeed { get => _selectedSpeed; set => Set(ref _selectedSpeed, value ?? MaxSpeed); }

    private void UpdateSpeeds()
    {
        int keep = SelectedSpeed.SectorsPerSecond;
        var wanted = new List<SpeedOption> { MaxSpeed };
        if (Media != null)
            wanted.AddRange(Media.WriteSpeedsSectors.Select(s =>
                new SpeedOption(s, $"{Math.Round(s / (double)Media.SpeedDivisor)}x")));
        if (wanted.SequenceEqual(Speeds)) return;
        Speeds.Clear();
        foreach (var s in wanted) Speeds.Add(s);
        SelectedSpeed = Speeds.FirstOrDefault(s => s.SectorsPerSecond == keep) ?? MaxSpeed;
    }

    private bool _ejectWhenDone = true;
    public bool EjectWhenDone { get => _ejectWhenDone; set => Set(ref _ejectWhenDone, value); }

    // ------------------------------------------------------------ Kapazität

    private double _capacityPercent;
    private string _capacityText = "";
    private bool _isOverCapacity;
    public double CapacityPercent { get => _capacityPercent; private set => Set(ref _capacityPercent, value); }
    public string CapacityText { get => _capacityText; private set => Set(ref _capacityText, value); }
    public bool IsOverCapacity { get => _isOverCapacity; private set => Set(ref _isOverCapacity, value); }

    /// <summary>Freier Platz auf der eingelegten leeren CD, sonst die Größe eines 80-Min-Rohlings.</summary>
    public long AvailableSectors => Media is { State: MediaState.Blank, FreeSectors: > 0 }
        ? Media.FreeSectors
        : CdLimits.Default80MinSectors;

    public long RequiredSectors => IsAudio
        ? CdLimits.AudioDiscSectors(Tracks.Select(t => t.Duration))
        : CdLimits.DataDiscSectors(Tracks.Select(t => t.FileSize));

    public void UpdateCapacity()
    {
        long used = Tracks.Count == 0 ? 0 : RequiredSectors;
        long cap = AvailableSectors;
        CapacityPercent = Math.Min(100, used * 100.0 / cap);
        IsOverCapacity = used > cap || (IsAudio && Tracks.Count > CdLimits.MaxAudioTracks);

        string titles = Tracks.Count == 1 ? "1 Titel" : $"{Tracks.Count} Titel";
        CapacityText = IsAudio
            ? $"{titles}  ·  {CdLimits.FormatMinutes(used)} von {CdLimits.FormatMinutes(cap)} Min. belegt"
            : $"{titles}  ·  {CdLimits.FormatMegabytes(used)} von {CdLimits.FormatMegabytes(cap)} belegt";
        if (IsAudio && Tracks.Count > CdLimits.MaxAudioTracks)
            CapacityText += $"  ·  max. {CdLimits.MaxAudioTracks} Titel!";
        else if (used > cap)
            CapacityText += "  ·  passt nicht auf die CD!";
    }

    // ------------------------------------------------------------ Projekt

    private string? _projectPath;
    public string? ProjectPath
    {
        get => _projectPath;
        set { if (Set(ref _projectPath, value)) OnPropertyChanged(nameof(WindowTitle)); }
    }

    private bool _isDirty;
    public bool IsDirty
    {
        get => _isDirty;
        set { if (Set(ref _isDirty, value)) OnPropertyChanged(nameof(WindowTitle)); }
    }

    public string WindowTitle =>
        $"{(ProjectPath == null ? "Neue CD" : Path.GetFileNameWithoutExtension(ProjectPath))}{(IsDirty && HasTracks ? " *" : "")} – CD-Brenner";

    public ProjectFile ToProject() => new()
    {
        DiscType = DiscType,
        DiscTitle = DiscTitle,
        Tracks = Tracks.Select(t => new ProjectTrack
        {
            Path = t.FilePath, Title = t.Title, Artist = t.Artist, Album = t.Album, Year = t.Year, Genre = t.Genre,
        }).ToList(),
    };

    /// <summary>Übernimmt geladene Projektdaten. Gibt die Anzahl fehlender Dateien zurück.</summary>
    public int ApplyProject(ProjectFile p, IReadOnlyList<Track> tracks, string path)
    {
        Tracks.Clear();
        Insert(tracks, 0);
        DiscType = p.DiscType;
        DiscTitle = p.DiscTitle;
        ProjectPath = path;
        IsDirty = false;
        return tracks.Count(t => t.IsMissing);
    }

    /// <summary>Liest die Dateien eines Projekts ein (auf einem Hintergrund-Thread aufrufbar).</summary>
    public static List<Track> LoadProjectTracks(ProjectFile p)
    {
        var list = new List<Track>();
        foreach (var pt in p.Tracks)
        {
            var t = File.Exists(pt.Path) ? Track.Load(pt.Path) : new Track { FilePath = pt.Path, IsMissing = true };
            t.Title = pt.Title; t.Artist = pt.Artist; t.Album = pt.Album; t.Year = pt.Year; t.Genre = pt.Genre;
            list.Add(t);
        }
        return list;
    }

    public void Reset()
    {
        Tracks.Clear();
        DiscTitle = "";
        BatchArtist = BatchAlbum = BatchYear = BatchGenre = "";
        ProjectPath = null;
        IsDirty = false;
    }

    // ------------------------------------------------------------ Fortschritt

    private bool _isBusy;
    private string _busyText = "";
    private double? _busyFraction;
    private bool _canCancel;
    public bool IsBusy { get => _isBusy; set => Set(ref _isBusy, value); }
    public string BusyText { get => _busyText; set => Set(ref _busyText, value); }
    public bool CanCancel { get => _canCancel; set => Set(ref _canCancel, value); }
    public double? BusyFraction
    {
        get => _busyFraction;
        set
        {
            if (!Set(ref _busyFraction, value)) return;
            OnPropertyChanged(nameof(BusyPercent));
            OnPropertyChanged(nameof(BusyIndeterminate));
            OnPropertyChanged(nameof(BusyPercentText));
        }
    }
    public double BusyPercent => (BusyFraction ?? 0) * 100;
    public bool BusyIndeterminate => BusyFraction == null;
    public string BusyPercentText => BusyFraction is double f ? $"{f * 100:0} %" : "";

    // ------------------------------------------------------------ INotifyPropertyChanged

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    private bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(name);
        if (name is nameof(BatchArtist) or nameof(BatchAlbum) or nameof(BatchYear) or nameof(BatchGenre))
            OnPropertyChanged(nameof(HasBatchValues));
        if (name is nameof(SelectedDrive)) OnPropertyChanged(nameof(MediaText));
        return true;
    }
}
