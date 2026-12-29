using System.Windows;

namespace InvoiceCreator;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var settings = Settings.Load();
        var errors = Archive.Migrate(settings.Clients.Select(c => c.OutputRoot));
        var window = new MainWindow(settings, openDrive: GoogleDrive.Open);
        window.Show();
        if (errors.Count > 0) window.ShowMessage(string.Join("\n", errors));
        _ = window.CheckMail();
    }
}
