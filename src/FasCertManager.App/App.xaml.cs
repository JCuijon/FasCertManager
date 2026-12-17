using Microsoft.UI.Xaml;

namespace FasCertManager.App;

public partial class App : Application
{
    public static MainWindow? MainWindow { get; private set; }

    public App()
    {
        InitializeComponent();
        UnhandledException += (_, e) =>
        {
            // never crash silently: write the error next to the data files
            try
            {
                var paths = new FasCertManager.Core.AppPaths();
                paths.EnsureDir();
                File.AppendAllText(Path.Combine(paths.DataDir, "error.log"), $"{DateTime.Now:s} {e.Exception}\n\n");
            }
            catch { }
            e.Handled = true;
        };
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        MainWindow = new MainWindow(Environment.GetCommandLineArgs().Skip(1).ToArray());
        MainWindow.Activate();
    }
}
