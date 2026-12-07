using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using CdBrenner.Core;
using CdBrenner.Core.Imapi;
using Microsoft.Win32;

namespace CdBrenner;

public partial class MainWindow : Window
{
    private const string TrackDragFormat = "CdBrenner.Track";

    private readonly MainViewModel _vm = new();
    private readonly DispatcherTimer _mediaTimer = new() { Interval = TimeSpan.FromSeconds(4) };
    private CancellationTokenSource? _cts;
    private bool _refreshing;
    private Point _dragStart;
    private Track? _dragTrack;

    public MainWindow()
    {
        InitializeComponent();
        DataContext = _vm;
        Loaded += async (_, _) => await RefreshDrivesAsync();
        _mediaTimer.Tick += async (_, _) =>
        {
            if (IsActive && !_vm.IsBusy) await RefreshMediaAsync();
        };
        _mediaTimer.Start();
    }

    // ================================================================ Titel hinzufügen / bearbeiten

    private async void Add_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "MP3-Dateien hinzufügen",
            Filter = "MP3-Dateien (*.mp3)|*.mp3",
            Multiselect = true,
        };
        if (dlg.ShowDialog(this) == true)
            await AddFilesAsync(dlg.FileNames, InsertIndexForAdd());
    }

    /// <summary>Neue Titel kommen hinter die Auswahl, sonst ans Ende.</summary>
    private int InsertIndexForAdd() =>
        TrackGrid.SelectedItems.Count > 0
            ? TrackGrid.SelectedItems.Cast<Track>().Max(_vm.Tracks.IndexOf) + 1
            : _vm.Tracks.Count;

    private async Task AddFilesAsync(IEnumerable<string> paths, int index)
    {
        var files = ExpandMp3Paths(paths);
        if (files.Count == 0)
        {
            MessageBox.Show(this, "Es wurden keine MP3-Dateien gefunden.", "Hinzufügen", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        Mouse.OverrideCursor = Cursors.Wait;
        try
        {
            var tracks = await Task.Run(() => files.Select(Track.Load).ToList());
            _vm.Insert(tracks, index);
            TrackGrid.SelectedItems.Clear();
            foreach (var t in tracks) TrackGrid.SelectedItems.Add(t);
            TrackGrid.ScrollIntoView(tracks[^1]);
        }
        finally
        {
            Mouse.OverrideCursor = null;
        }
    }

    /// <summary>Dateien direkt, Ordner mit allen enthaltenen MP3s (nach Name sortiert).</summary>
    private static List<string> ExpandMp3Paths(IEnumerable<string> paths)
    {
        var result = new List<string>();
        foreach (var p in paths)
        {
            if (Directory.Exists(p))
                result.AddRange(Directory.EnumerateFiles(p, "*.mp3", SearchOption.AllDirectories)
                    .Order(StringComparer.CurrentCultureIgnoreCase));
            else if (File.Exists(p) && p.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase))
                result.Add(p);
        }
        return result;
    }

    private List<Track> SelectedTracks() => TrackGrid.SelectedItems.Cast<Track>().ToList();

    private void Remove_Click(object sender, RoutedEventArgs e) => RemoveSelected();

    private void RemoveSelected()
    {
        var selected = SelectedTracks();
        if (selected.Count == 0) return;
        int first = selected.Min(_vm.Tracks.IndexOf);
        foreach (var t in selected) _vm.Tracks.Remove(t);
        if (_vm.Tracks.Count > 0) TrackGrid.SelectedItem = _vm.Tracks[Math.Min(first, _vm.Tracks.Count - 1)];
    }

    private void Up_Click(object sender, RoutedEventArgs e) => MoveSelection(-1);
    private void Down_Click(object sender, RoutedEventArgs e) => MoveSelection(+1);

    private void MoveSelection(int delta)
    {
        CommitGridEdit();
        var selected = SelectedTracks();
        _vm.MoveSelected(selected, delta);
        TrackGrid.SelectedItems.Clear();
        foreach (var t in selected) TrackGrid.SelectedItems.Add(t);
        if (selected.Count > 0) TrackGrid.ScrollIntoView(selected[0]);
    }

    private void ApplyBatch_Click(object sender, RoutedEventArgs e)
    {
        CommitGridEdit();
        var targets = SelectedTracks();
        if (targets.Count == 0) targets = _vm.Tracks.ToList();
        if (targets.Count == 0) return;
        _vm.ApplyBatch(targets);
    }

    private void CommitGridEdit()
    {
        TrackGrid.CommitEdit(DataGridEditingUnit.Cell, true);
        TrackGrid.CommitEdit(DataGridEditingUnit.Row, true);
    }

    // ================================================================ Ziehen & Ablegen

    private void Window_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(TrackDragFormat) ? DragDropEffects.Move
                  : e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy
                  : DragDropEffects.None;
        e.Handled = true;
    }

    private async void Window_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] paths)
        {
            // Eine einzelne Projektdatei wird geöffnet statt hinzugefügt.
            if (paths.Length == 1 && paths[0].EndsWith(ProjectFile.Extension, StringComparison.OrdinalIgnoreCase))
            {
                if (ConfirmDiscardChanges()) OpenProjectFile(paths[0]);
                return;
            }
            await AddFilesAsync(paths, _vm.Tracks.Count);
        }
    }

    private async void Grid_Drop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        var row = FindParent<DataGridRow>(e.OriginalSource as DependencyObject);
        int index = row?.Item is Track target ? _vm.Tracks.IndexOf(target) : _vm.Tracks.Count;
        // In der unteren Hälfte einer Zeile: dahinter einfügen.
        if (row != null && e.GetPosition(row).Y > row.ActualHeight / 2) index++;

        if (e.Data.GetData(TrackDragFormat) is Track dragged)
        {
            _vm.MoveTo(dragged, index);
            TrackGrid.SelectedItem = dragged;
        }
        else if (e.Data.GetData(DataFormats.FileDrop) is string[] paths)
        {
            await AddFilesAsync(paths, index);
        }
    }

    private void Grid_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _dragTrack = null;
        var source = e.OriginalSource as DependencyObject;
        if (FindParent<TextBox>(source) != null) return; // Feld wird gerade bearbeitet
        if (FindParent<DataGridRow>(source)?.Item is Track t)
        {
            _dragTrack = t;
            _dragStart = e.GetPosition(TrackGrid);
        }
    }

    private void Grid_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (_dragTrack == null || e.LeftButton != MouseButtonState.Pressed) return;
        var delta = e.GetPosition(TrackGrid) - _dragStart;
        if (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance) return;

        var track = _dragTrack;
        _dragTrack = null;
        CommitGridEdit();
        DragDrop.DoDragDrop(TrackGrid, new DataObject(TrackDragFormat, track), DragDropEffects.Move);
    }

    private static T? FindParent<T>(DependencyObject? d) where T : DependencyObject
    {
        while (d != null && d is not T)
            d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
        return d as T;
    }

    // ================================================================ Tastatur

    private async void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_vm.IsBusy) return;
        bool ctrl = Keyboard.Modifiers == ModifierKeys.Control;
        bool editingText = Keyboard.FocusedElement is TextBox;

        if (ctrl && e.Key == Key.S) { e.Handled = true; Save(saveAs: false); }
        else if (ctrl && e.Key == Key.O) { e.Handled = true; Open_Click(this, e); }
        else if (ctrl && e.Key == Key.N) { e.Handled = true; New_Click(this, e); }
        else if (e.Key == Key.Delete && !editingText && TrackGrid.IsKeyboardFocusWithin) { e.Handled = true; RemoveSelected(); }
        else if (Keyboard.Modifiers == ModifierKeys.Alt && e.SystemKey == Key.Up) { e.Handled = true; MoveSelection(-1); }
        else if (Keyboard.Modifiers == ModifierKeys.Alt && e.SystemKey == Key.Down) { e.Handled = true; MoveSelection(+1); }
        else if (e.Key == Key.F5) { e.Handled = true; await RefreshDrivesAsync(); }
    }

    // ================================================================ Projekt

    private void New_Click(object sender, RoutedEventArgs e)
    {
        if (ConfirmDiscardChanges()) _vm.Reset();
    }

    private void Open_Click(object sender, RoutedEventArgs e)
    {
        if (!ConfirmDiscardChanges()) return;
        var dlg = new OpenFileDialog
        {
            Title = "Zusammenstellung öffnen",
            Filter = $"CD-Brenner-Projekt (*{ProjectFile.Extension})|*{ProjectFile.Extension}",
        };
        if (dlg.ShowDialog(this) == true) OpenProjectFile(dlg.FileName);
    }

    public async void OpenProjectFile(string path)
    {
        try
        {
            Mouse.OverrideCursor = Cursors.Wait;
            var project = ProjectFile.Load(path);
            var tracks = await Task.Run(() => MainViewModel.LoadProjectTracks(project));
            int missing = _vm.ApplyProject(project, tracks, path);
            Mouse.OverrideCursor = null;
            if (missing > 0)
                MessageBox.Show(this,
                    $"{missing} Datei(en) wurden nicht gefunden und sind rot markiert.\nBitte entfernen oder neu hinzufügen, bevor Sie brennen.",
                    "Dateien fehlen", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch (Exception ex)
        {
            Mouse.OverrideCursor = null;
            MessageBox.Show(this, $"Die Datei konnte nicht geöffnet werden:\n{ex.Message}", "Öffnen", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void Save_Click(object sender, RoutedEventArgs e) => Save(saveAs: false);

    private bool Save(bool saveAs)
    {
        CommitGridEdit();
        string? path = saveAs ? null : _vm.ProjectPath;
        if (path == null)
        {
            var dlg = new SaveFileDialog
            {
                Title = "Zusammenstellung speichern",
                Filter = $"CD-Brenner-Projekt (*{ProjectFile.Extension})|*{ProjectFile.Extension}",
                FileName = string.IsNullOrWhiteSpace(_vm.DiscTitle) ? "Meine CD" : _vm.DiscTitle,
            };
            if (dlg.ShowDialog(this) != true) return false;
            path = dlg.FileName;
        }
        try
        {
            _vm.ToProject().Save(path);
            _vm.ProjectPath = path;
            _vm.IsDirty = false;
            return true;
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Speichern fehlgeschlagen:\n{ex.Message}", "Speichern", MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }
    }

    /// <summary>Fragt bei ungespeicherten Änderungen nach. false = Vorgang abbrechen.</summary>
    private bool ConfirmDiscardChanges()
    {
        CommitGridEdit();
        if (!_vm.IsDirty || !_vm.HasTracks) return true;
        var answer = MessageBox.Show(this, "Möchten Sie die Änderungen an der Zusammenstellung speichern?",
            "CD-Brenner", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
        return answer switch
        {
            MessageBoxResult.Yes => Save(saveAs: false),
            MessageBoxResult.No => true,
            _ => false,
        };
    }

    private void Window_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_vm.IsBusy)
        {
            MessageBox.Show(this, "Bitte warten Sie, bis der Vorgang abgeschlossen ist.", "CD-Brenner", MessageBoxButton.OK, MessageBoxImage.Information);
            e.Cancel = true;
            return;
        }
        if (!ConfirmDiscardChanges()) e.Cancel = true;
    }

    // ================================================================ Laufwerk

    private async void RefreshDrives_Click(object sender, RoutedEventArgs e) => await RefreshDrivesAsync();

    private async Task RefreshDrivesAsync()
    {
        string? keep = _vm.SelectedDrive?.UniqueId;
        List<DriveEntry> drives;
        string? error = null;
        try { drives = await Task.Run(Drives.GetBurners); }
        catch (Exception ex) { drives = []; error = ex.Message; }

        _vm.Drives.Clear();
        foreach (var d in drives) _vm.Drives.Add(d);
        _vm.SelectedDrive = drives.FirstOrDefault(d => d.UniqueId == keep) ?? drives.FirstOrDefault();
        _vm.DriveError = error;
        await RefreshMediaAsync();
    }

    private async void Drive_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        _vm.Media = null;
        await RefreshMediaAsync();
    }

    private async Task<MediaInfo?> RefreshMediaAsync()
    {
        var drive = _vm.SelectedDrive;
        if (drive == null) { _vm.Media = null; return null; }
        if (_refreshing) return _vm.Media;
        _refreshing = true;
        try
        {
            var info = await Task.Run(() => Drives.GetMediaInfo(drive.UniqueId));
            if (_vm.SelectedDrive == drive) _vm.Media = info;
            return info;
        }
        catch (Exception ex)
        {
            var info = new MediaInfo(MediaState.Unsupported, "", false, 0, 75, [], "Laufwerk nicht bereit: " + ex.Message);
            _vm.Media = info;
            return info;
        }
        finally { _refreshing = false; }
    }

    // ================================================================ Brennen

    private async void Burn_Click(object sender, RoutedEventArgs e)
    {
        CommitGridEdit();

        if (!_vm.HasTracks) { Info("Bitte zuerst MP3-Dateien hinzufügen."); return; }
        if (_vm.Tracks.Any(t => t.IsMissing)) { Info("Einige Dateien fehlen (rot markiert). Bitte entfernen Sie diese zuerst."); return; }
        if (_vm.IsAudio && _vm.Tracks.Count > CdLimits.MaxAudioTracks)
        { Info($"Eine Audio-CD kann höchstens {CdLimits.MaxAudioTracks} Titel enthalten."); return; }
        if (_vm.SelectedDrive is not { } drive) { Info("Es wurde kein CD-Brenner gefunden. Bitte Laufwerk anschließen und auf ↻ klicken."); return; }

        var media = await RefreshMediaAsync();
        if (media == null) return;

        if (media.State == MediaState.NotBlank && media.IsRewritable)
        {
            var answer = MessageBox.Show(this, "Die eingelegte CD-RW ist nicht leer.\n\nSoll sie gelöscht und danach gebrannt werden? Alle Daten darauf gehen verloren.",
                "CD-RW löschen?", MessageBoxButton.OKCancel, MessageBoxImage.Warning);
            if (answer != MessageBoxResult.OK) return;
            if (!await RunBusyAsync((p, _) => Burner.EraseRewritable(drive.UniqueId, p), cancellable: false, "CD-RW wird gelöscht …")) return;
            media = await RefreshMediaAsync();
            if (media == null) return;
        }

        if (media.State != MediaState.Blank) { Info(media.Message); return; }
        if (_vm.IsAudio && media.TypeName is not ("CD-R" or "CD-RW"))
        { Info("Audio-CDs können nur auf CD-R oder CD-RW gebrannt werden."); return; }

        long needed = _vm.RequiredSectors;
        if (needed > media.FreeSectors)
        {
            Info(_vm.IsAudio
                ? $"Die Titel passen nicht auf die CD ({CdLimits.FormatMinutes(needed)} von {CdLimits.FormatMinutes(media.FreeSectors)} Min.).\nBitte Titel entfernen oder eine MP3-CD brennen."
                : $"Die Dateien passen nicht auf die CD ({CdLimits.FormatMegabytes(needed)} von {CdLimits.FormatMegabytes(media.FreeSectors)}).");
            return;
        }

        var tracks = _vm.Tracks.ToList();
        var options = new BurnOptions
        {
            RecorderId = drive.UniqueId,
            WriteSpeedSectors = _vm.SelectedSpeed.SectorsPerSecond,
            EjectWhenDone = _vm.EjectWhenDone,
            DiscTitle = string.IsNullOrWhiteSpace(_vm.DiscTitle) ? "MP3-CD" : _vm.DiscTitle,
        };
        bool audio = _vm.IsAudio;

        bool ok = await RunBusyAsync((p, ct) =>
        {
            if (audio) Burner.BurnAudio(tracks, options, p, ct);
            else Burner.BurnMp3(tracks, options, p, ct);
        }, cancellable: true, "Vorbereitung …");

        if (ok)
            MessageBox.Show(this, "Die CD wurde erfolgreich gebrannt.", "Fertig", MessageBoxButton.OK, MessageBoxImage.Information);
        await RefreshMediaAsync();
    }

    private async void Erase_Click(object sender, RoutedEventArgs e)
    {
        if (_vm.SelectedDrive is not { } drive) return;
        var answer = MessageBox.Show(this, "Die eingelegte CD-RW wird gelöscht. Alle Daten darauf gehen verloren.\n\nFortfahren?",
            "CD-RW löschen", MessageBoxButton.OKCancel, MessageBoxImage.Warning);
        if (answer != MessageBoxResult.OK) return;
        if (await RunBusyAsync((p, _) => Burner.EraseRewritable(drive.UniqueId, p), cancellable: false, "CD-RW wird gelöscht …"))
            MessageBox.Show(this, "Die CD-RW wurde gelöscht.", "Fertig", MessageBoxButton.OK, MessageBoxImage.Information);
        await RefreshMediaAsync();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        if (_cts == null || _cts.IsCancellationRequested) return;
        var answer = MessageBox.Show(this, "Brennvorgang wirklich abbrechen?\nEine CD-R ist danach in der Regel unbrauchbar.",
            "Abbrechen", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (answer == MessageBoxResult.Yes)
        {
            _vm.BusyText = "Wird abgebrochen …";
            _vm.CanCancel = false;
            _cts.Cancel();
        }
    }

    /// <summary>Führt einen Brenn-/Löschvorgang im Hintergrund aus und zeigt den Fortschritt. true = erfolgreich.</summary>
    private async Task<bool> RunBusyAsync(Action<IProgress<BurnProgress>, CancellationToken> work, bool cancellable, string initialText)
    {
        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        var progress = new Progress<BurnProgress>(p =>
        {
            if (token.IsCancellationRequested) return;
            _vm.BusyText = p.Text;
            _vm.BusyFraction = p.Fraction;
        });

        _vm.BusyText = initialText;
        _vm.BusyFraction = null;
        _vm.CanCancel = cancellable;
        _vm.IsBusy = true;
        _mediaTimer.Stop();
        KeepAwake(true);
        try
        {
            await Task.Run(() => work(progress, token), CancellationToken.None);
            return true;
        }
        catch (OperationCanceledException)
        {
            MessageBox.Show(this, "Der Vorgang wurde abgebrochen.", "Abgebrochen", MessageBoxButton.OK, MessageBoxImage.Information);
            return false;
        }
        catch (COMException ex)
        {
            MessageBox.Show(this, $"Fehler beim Brennen:\n{ex.Message}\n\n(Fehlercode 0x{ex.HResult:X8})", "Fehler", MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Fehler", MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }
        finally
        {
            KeepAwake(false);
            _vm.IsBusy = false;
            _vm.CanCancel = false;
            _cts.Dispose();
            _cts = null;
            _mediaTimer.Start();
        }
    }

    private void Info(string message) =>
        MessageBox.Show(this, message, "CD-Brenner", MessageBoxButton.OK, MessageBoxImage.Information);

    // Verhindert Energiesparmodus während des Brennens.
    [DllImport("kernel32.dll")]
    private static extern uint SetThreadExecutionState(uint flags);

    private static void KeepAwake(bool on)
    {
        const uint ES_CONTINUOUS = 0x80000000, ES_SYSTEM_REQUIRED = 0x00000001;
        SetThreadExecutionState(on ? ES_CONTINUOUS | ES_SYSTEM_REQUIRED : ES_CONTINUOUS);
    }
}
