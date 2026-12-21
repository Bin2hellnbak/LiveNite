using LiveNite.Backend.PrivateServer;
using LiveNite.Core;
using Microsoft.UI.Xaml;

namespace LiveNite;

public partial class App : Application
{
    private MainWindow? window;
    internal static readonly Velopack.UpdateManager Updates = new(
        new Velopack.Sources.GithubSource("https://github.com/Bin2hellnbak/LiveNite", null, false));
    internal static string Home => Updates.IsInstalled
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LiveNiteData")
        : AppContext.BaseDirectory;
    internal static UserData Personal => new(Home);

    public App()
    {
        UnhandledException += (_, args) => RecordFailure(args.Exception);
        try
        {
            InitializeComponent();
        }
        catch (Exception ex)
        {
            RecordFailure(ex);
            throw;
        }
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        try
        {
            if (Updates.IsInstalled)
                Personal.Prepare(Path.Combine(AppContext.BaseDirectory, "Defaults"), Updates.CurrentVersion!.ToString());
            var components = new RuntimeComponentStore(Home, Updates.IsInstalled
                ? Path.Combine(AppContext.BaseDirectory, "Defaults", "runtime.json") : null);
            components.Load();
            window = new MainWindow(components);
            window.Activate();
        }
        catch (Exception ex)
        {
            RecordFailure(ex);
            throw;
        }
    }

    internal static void RecordFailure(Exception error)
    {
        try
        {
            var folder = Path.Combine(Home, "Data");
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "last-error.txt"), $"{DateTimeOffset.Now:O}{Environment.NewLine}{error}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Debug.WriteLine(error);
        }
    }
}
