using System.Windows;

namespace CdBrenner;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += (_, args) =>
        {
            MessageBox.Show(args.Exception.Message, "Unerwarteter Fehler", MessageBoxButton.OK, MessageBoxImage.Error);
            args.Handled = true;
        };
        try { Core.Imapi.Burner.CleanupOldTempFiles(); } catch { }

        var window = new MainWindow();
        window.Show();
        if (e.Args.Length > 0 && File.Exists(e.Args[0]))
            window.OpenProjectFile(e.Args[0]);
    }
}
