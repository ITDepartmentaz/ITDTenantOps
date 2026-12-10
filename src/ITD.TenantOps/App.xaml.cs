using System.Windows;
using System.Windows.Threading;
using ITD.TenantOps.Core.Config;
using ITD.TenantOps.Infrastructure;
using ITD.TenantOps.Views;

namespace ITD.TenantOps;

public partial class App : Application
{
    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnUnhandled;
        GridText.Register();

        // --data <folder>: keep settings, token cache and log in another folder (testing, portable use)
        var i = Array.FindIndex(e.Args, a => a.Equals("--data", StringComparison.OrdinalIgnoreCase));
        var dataFolder = i >= 0 && i + 1 < e.Args.Length ? Path.GetFullPath(e.Args[i + 1]) : null;
        var services = new AppServices(new ConfigStore(dataFolder));
        try
        {
            await services.InitializeAuthAsync();
        }
        catch (Exception ex)
        {
            Dialogs.Error(ex);
        }

        if (!services.Config.IsComplete)
        {
            var wizard = new WizardWindow();
            if (wizard.ShowDialog() != true)
            {
                Shutdown();
                return;
            }
        }

        var main = new MainWindow();
        MainWindow = main;
        ShutdownMode = ShutdownMode.OnMainWindowClose;
        main.Show();
    }

    private static void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        try
        {
            var folder = AppServices.Current.Store.LogFolder;
            Directory.CreateDirectory(folder);
            File.AppendAllText(Path.Combine(folder, "errors.log"), $"{DateTime.Now:O} {e.Exception}{Environment.NewLine}{Environment.NewLine}");
        }
        catch (Exception)
        {
            // logging must never hide the original error
        }
        Dialogs.Error(e.Exception);
        e.Handled = true;
    }
}
