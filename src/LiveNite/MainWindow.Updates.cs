using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.Storage.Pickers;

namespace LiveNite;

public sealed partial class MainWindow
{
    private bool checkingUpdates;
    private bool AvailableForUpdate => !closing && session == null && !IsBusy;

    private void RenderUpdates()
    {
        var version = App.Updates.CurrentVersion?.ToString() ?? typeof(App).Assembly.GetName().Version?.ToString(3);
        var installed = App.Updates.IsInstalled;
        var actions = new StackPanel { Spacing = 8 };
        actions.Children.Add(Action("Check for updates", async (_, _) => await CheckUpdatesAsync(true),
            enabled: installed && AvailableForUpdate));
        actions.Children.Add(Action("What's new", async (_, _) => await ShowChangesAsync([Changelog.All[0]])));
        if (installed && !File.Exists(store.CatalogPath))
            actions.Children.Add(Action("Bring over old library", async (_, _) =>
            {
                if (!AvailableForUpdate) return;
                await OfferMigrationAsync(true);
                if (File.Exists(store.CatalogPath) && !closing)
                {
                    loaded = false;
                    InitializeLibrary(this, new RoutedEventArgs());
                }
            }, enabled: AvailableForUpdate));
        Page.Children.Add(Card($"LiveNite {version}",
            Text(!installed ? "Use LiveNite Setup to enable automatic updates."
                : session != null ? "End this session to install updates." : "LiveNite checks for updates when it opens.", quiet: true), actions));
    }

    private async Task OfferMigrationAsync(bool manual = false)
    {
        if (!App.Updates.IsInstalled || !AvailableForUpdate || File.Exists(store.CatalogPath)) return;
        var done = Path.Combine(components.DataDirectory, "welcome.txt");
        if (!manual && File.Exists(done)) return;
        try
        {
            var dialog = new ContentDialog
            {
                XamlRoot = Page.XamlRoot, Title = "Already using LiveNite?",
                Content = "Select your old LiveNite folder to copy your library, locker and settings. Your game files stay where they are. This replaces any existing local locker and preferences.",
                PrimaryButtonText = "Choose old folder", CloseButtonText = "Skip", DefaultButton = ContentDialogButton.Primary
            };
            if (await dialog.ShowAsync() == ContentDialogResult.Primary && !closing)
            {
                var picker = new FolderPicker(AppWindow.Id) { Title = "Choose your old LiveNite folder", CommitButtonText = "Bring over library" };
                var folder = await picker.PickSingleFolderAsync();
                if (folder == null || !AvailableForUpdate) return;
                await RunAsync("Bringing over your library", async _ =>
                {
                    await Task.Run(() => App.Personal.Import(folder.Path));
                    components.Load();
                }, canCancel: false);
            }
            File.WriteAllText(done, "1");
        }
        catch (Exception ex) { ShowNotice("Could not bring over your library", ex.Message, InfoBarSeverity.Warning); }
    }

    private async Task CheckUpdatesAsync(bool manual)
    {
        if (checkingUpdates || !AvailableForUpdate || !App.Updates.IsInstalled) return;
        checkingUpdates = true;
        try
        {
            if (manual) ShowNotice("Checking for updates", "Contacting GitHub Releases…", InfoBarSeverity.Informational);
            var manager = App.Updates;
            var update = await manager.CheckForUpdatesAsync().WaitAsync(TimeSpan.FromSeconds(25));
            if (!AvailableForUpdate) return;
            if (update == null)
            {
                if (manual) ShowNotice("No updates available", $"LiveNite {manager.CurrentVersion} is installed.", InfoBarSeverity.Success);
                return;
            }
            var asset = update.TargetFullRelease;
            if (asset.PackageId != "LiveNite" || asset.SHA256?.Length != 64)
                throw new InvalidDataException("The release does not contain a matching LiveNite package.");
            var notes = asset.NotesMarkdown?.Trim();
            if (notes?.Length > 800) notes = notes[..800] + "…";
            var dialog = new ContentDialog
            {
                XamlRoot = Page.XamlRoot, Title = $"LiveNite {asset.Version} is available",
                Content = (string.IsNullOrWhiteSpace(notes) ? "" : notes + "\n\n") +
                    "LiveNite will download the update and restart. Your builds, locker and settings will stay in place.",
                PrimaryButtonText = "Install update", CloseButtonText = "Not now",
                DefaultButton = ContentDialogButton.Close
            };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary || !AvailableForUpdate) return;
            await RunAsync("Downloading LiveNite", async token =>
            {
                var progress = new Progress<int>(percent =>
                {
                    if (closing || !IsBusy || token.IsCancellationRequested) return;
                    WorkLabel.Text = $"Downloading LiveNite {asset.Version}  ·  {percent}%";
                    Gauge.IsIndeterminate = false;
                    Gauge.Value = percent;
                });
                await manager.DownloadUpdatesAsync(update, ((IProgress<int>)progress).Report, token);
                token.ThrowIfCancellationRequested();
                if (closing || session != null) return;
                manager.ApplyUpdatesAndRestart(asset);
            });
        }
        catch (Exception ex)
        {
            if (manual) ShowNotice("Could not check for updates", "Try again later. " + ex.Message, InfoBarSeverity.Warning);
            else System.Diagnostics.Debug.WriteLine(ex.Message);
        }
        finally { checkingUpdates = false; }
    }
}