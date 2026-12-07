using System.Text.Json;
using System.Text.Json.Serialization;

namespace CdBrenner.Core;

public enum DiscType
{
    /// <summary>Normale Audio-CD, läuft in jedem CD-Player.</summary>
    Audio,
    /// <summary>Daten-CD mit MP3-Dateien.</summary>
    Mp3,
}

/// <summary>Gespeicherte Zusammenstellung (*.cdbproj).</summary>
public sealed class ProjectFile
{
    public const string Extension = ".cdbproj";

    public int Version { get; set; } = 1;
    public DiscType DiscType { get; set; } = DiscType.Audio;
    public string DiscTitle { get; set; } = "";
    public List<ProjectTrack> Tracks { get; set; } = [];

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public void Save(string path) => File.WriteAllText(path, JsonSerializer.Serialize(this, Options));

    public static ProjectFile Load(string path) =>
        JsonSerializer.Deserialize<ProjectFile>(File.ReadAllText(path), Options)
        ?? throw new InvalidDataException("Die Projektdatei ist leer oder beschädigt.");
}

public sealed class ProjectTrack
{
    public string Path { get; set; } = "";
    public string Title { get; set; } = "";
    public string Artist { get; set; } = "";
    public string Album { get; set; } = "";
    public string Year { get; set; } = "";
    public string Genre { get; set; } = "";
}
