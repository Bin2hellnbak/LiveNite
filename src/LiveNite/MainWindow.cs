using System.Runtime.InteropServices;
using System.Text;
using LiveNite.Backend;
using LiveNite.Backend.PrivateServer;
using LiveNite.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.Windows.Storage.Pickers;
using Windows.ApplicationModel.DataTransfer;

namespace LiveNite;

public sealed partial class MainWindow : Window
{
    private readonly BuildProfile defaultProfile = BuildProfile.LoadFortnite45();
    private BuildProfile profile => report?.Profile ?? defaultProfile;
    private bool LocalCatalog => LegacyBuilds.IsLocal(profile.Identity);
    private bool HasTrigger => profile.Event.Key != null;
    private bool CalendarEvent => VersionFacts.FromCalendar;
    private VersionInfo VersionFacts => Versions.For(profile.Identity);
    private bool SeasonX => profile.Identity == RecordedCatalog.SeasonX;
    private readonly LibraryStore store = new(App.Home);
    private readonly BuildInspector inspector;
    private IReadOnlyList<string> folders = [];
    private readonly Dictionary<string, BuildReport> library = new(StringComparer.OrdinalIgnoreCase);
    private BuildReport? report;
    private string? selectedFolder;
    private CancellationTokenSource? operation;
    private bool closing;
    private bool loaded;
    private readonly bool highContrast = new Windows.UI.ViewManagement.AccessibilitySettings().HighContrast;
    private readonly Grid root = new();
    private readonly NavigationView Navigation = new();
    private readonly NavigationViewItem LibraryItem = NavItem("Library", "Library", "\uE8F1");
    private readonly NavigationViewItem DiagnosticsItem = NavItem("Diagnostics", "Diagnostics", "\uE946");
    private readonly InfoBar Notice = new() { IsOpen = false };
    private readonly Grid WorkStatus = new() { Visibility = Visibility.Collapsed };
    private readonly TextBlock WorkLabel = new() { TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly ProgressBar Gauge = new() { Margin = new Thickness(0, 8, 0, 0) };
    private readonly Button CancelButton = new() { Content = "Cancel" };
    private readonly ScrollViewer Scroller = new();
    private readonly StackPanel Page = new() { Margin = new Thickness(28, 24, 28, 36), Spacing = 18, MaxWidth = 1120 };

    private bool IsBusy => operation is not null;
    private bool ReportIsSelected => report is not null
        && string.Equals(report.Root, selectedFolder, StringComparison.OrdinalIgnoreCase);

    public MainWindow(RuntimeComponentStore components)
    {
        this.components = components;
        inspector = new BuildInspector(defaultProfile)
        {
            Recorded = new(App.Home),
            CacheDirectory = Path.Combine(App.Home, "Data", "Verification")
        };
        host = new LocalSessionHost(inspector, [], build => new PrivateServerAdapter(components, build));
        discoveryTimer = DispatcherQueue.CreateTimer();
        discoveryTimer.Interval = TimeSpan.FromSeconds(1);
        discoveryTimer.Tick += (_, _) => UpdateDiscovery();
        statusTimer = DispatcherQueue.CreateTimer();
        statusTimer.Interval = TimeSpan.FromSeconds(1);
        statusTimer.Tick += PollSession;
        Title = $"LiveNite {App.Updates.CurrentVersion?.ToString() ?? typeof(App).Assembly.GetName().Version?.ToString(3)}";
        var icon = Path.Combine(AppContext.BaseDirectory, "Assets", "LiveNite.ico");
        if (File.Exists(icon)) AppWindow.SetIcon(icon);
        SystemBackdrop = new MicaBackdrop();
        var titleBar = CreateShell();
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(titleBar);
        // AppWindow uses physical pixels. Preserve the intended size in XAML units.
        var hwnd = Microsoft.UI.Win32Interop.GetWindowFromWindowId(AppWindow.Id);
        if (!RestorePlacement(hwnd)) CenterWindow(hwnd);
        AppWindow.Closing += CloseAsync;
        Navigation.Loaded += InitializeLibrary;
        KeepScrollPosition();
    }

    // First start: a comfortable size in the middle of the screen.
    private void CenterWindow(nint hwnd)
    {
        var scale = GetDpiForWindow(hwnd) / 96.0;
        var workArea = Microsoft.UI.Windowing.DisplayArea.GetFromWindowId(AppWindow.Id,
            Microsoft.UI.Windowing.DisplayAreaFallback.Nearest).WorkArea;
        var width = Math.Min(workArea.Width, (int)Math.Round(1120 * scale));
        var height = Math.Min(workArea.Height, (int)Math.Round(790 * scale));
        AppWindow.MoveAndResize(new Windows.Graphics.RectInt32(
            workArea.X + (workArea.Width - width) / 2, workArea.Y + (workArea.Height - height) / 2, width, height));
    }

    // Returning to the app gives focus back to the last control, which would scroll the page to it.
    // Ignore only that request, so moving through the page with the keyboard still scrolls.
    private void KeepScrollPosition()
    {
        bool returning = false;
        var settle = DispatcherQueue.CreateTimer();
        settle.Interval = TimeSpan.FromMilliseconds(250);
        settle.IsRepeating = false;
        settle.Tick += (_, _) =>
        {
            returning = false;
            Scroller.BringIntoViewOnFocusChange = true;
        };
        Page.BringIntoViewRequested += (_, args) => args.Handled |= returning;
        Activated += (_, args) =>
        {
            settle.Stop();
            if (args.WindowActivationState == WindowActivationState.Deactivated)
            {
                returning = true;
                Scroller.BringIntoViewOnFocusChange = false;
            }
            else settle.Start();
        };
    }

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(nint window);

    private Grid CreateShell()
    {
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(48) });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var titleBar = new Grid { Margin = new Thickness(16, 0, 144, 0) };
        titleBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        titleBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        titleBar.Children.Add(new Image
        {
            Width = 24,
            Height = 24,
            Source = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage(new Uri("ms-appx:///Assets/LiveNite.png"))
        });
        var appName = Text(Title, role: TextRole.Strong);
        appName.VerticalAlignment = VerticalAlignment.Center;
        appName.Margin = new Thickness(10, 0, 0, 0);
        Grid.SetColumn(appName, 1);
        titleBar.Children.Add(appName);

        Navigation.IsBackButtonVisible = NavigationViewBackButtonVisible.Collapsed;
        Navigation.IsSettingsVisible = false;
        Navigation.OpenPaneLength = 212;
        Navigation.CompactModeThresholdWidth = 680;
        Navigation.ExpandedModeThresholdWidth = 1040;
        Navigation.MenuItems.Add(LibraryItem);
        Navigation.MenuItems.Add(NavItem("Live events", "Events", "\uE7F4"));
        Navigation.MenuItems.Add(NavItem("Profile", "Profile", "\uE77B"));
        Navigation.MenuItems.Add(NavItem("Multiplayer", "Lan", "\uE968"));
        Navigation.MenuItems.Add(NavItem("Play", "Sessions", "\uE768"));
        Navigation.FooterMenuItems.Add(DiagnosticsItem);
        Navigation.SelectionChanged += Navigate;

        var content = new Grid();
        content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        content.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Notice.MaxWidth = WorkStatus.MaxWidth = Page.MaxWidth;
        Notice.Margin = new Thickness(28, 16, 28, 0);
        SetupWorkStatus();
        SetupTaskbar();
        Grid.SetRow(WorkStatus, 1);
        Scroller.HorizontalScrollMode = ScrollMode.Disabled;
        Scroller.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
        Scroller.VerticalScrollMode = ScrollMode.Enabled;
        Scroller.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        Scroller.ZoomMode = ZoomMode.Disabled;
        Scroller.Background = Page.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        // Keep the scroll host full width. Let Grid center the capped page once,
        // even when resizing across the navigation pane breakpoints.
        Scroller.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        Scroller.Content = new Grid { Children = { Page } };
        Grid.SetRow(Scroller, 2);
        content.Children.Add(Notice);
        content.Children.Add(WorkStatus);
        content.Children.Add(Scroller);

        Navigation.Content = content;
        Grid.SetRow(Navigation, 1);
        root.Children.Add(titleBar);
        root.Children.Add(Navigation);
        Content = root;
        return titleBar;
    }

    private void SetupWorkStatus()
    {
        WorkStatus.Margin = new Thickness(28, 14, 28, 0);
        WorkStatus.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        WorkStatus.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        WorkStatus.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        WorkStatus.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        WorkLabel.VerticalAlignment = VerticalAlignment.Center;
        AutomationProperties.SetLiveSetting(WorkLabel, AutomationLiveSetting.Polite);
        AutomationProperties.SetName(Gauge, "File verification progress");
        Grid.SetColumn(CancelButton, 1);
        Grid.SetRow(Gauge, 1);
        Grid.SetColumnSpan(Gauge, 2);
        CancelButton.Click += CancelWork;
        WorkStatus.Children.Add(WorkLabel);
        WorkStatus.Children.Add(CancelButton);
        WorkStatus.Children.Add(Gauge);
    }

    private static NavigationViewItem NavItem(string label, string section, string icon)
        => new() { Content = label, Tag = section, Icon = new FontIcon { Glyph = icon } };

    private async void InitializeLibrary(object sender, RoutedEventArgs args)
    {
        if (loaded)
        {
            return;
        }

        loaded = true;
        Navigation.SelectedItem = LibraryItem;
        await OfferMigrationAsync();
        await RunAsync("Reading the library", async (token) =>
        {
            folders = await store.LoadAsync(token);
            foreach (var folder in folders)
            {
                var build = await inspector.ReadAsync(folder, token);
                library[folder] = build;
                if (selectedFolder == null && build.LayoutMatched) SelectBuild(build);
            }
            if (File.Exists(ScanFile))
            {
                try
                {
                    var saved = System.Text.Json.JsonSerializer.Deserialize<ScanSettings>(await File.ReadAllTextAsync(ScanFile, token));
                    if (saved is { Ignored: not null }) scans = saved;
                }
                catch (System.Text.Json.JsonException) { ShowNotice("Choose your builds folder again", "Saved scan settings are unreadable.", InfoBarSeverity.Warning); }
            }
        });
        await ShowUpdateChangesAsync();
        if (!closing && App.Updates.IsInstalled) await CheckUpdatesAsync(false);
    }

    private void Navigate(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        eventAnchor = null;
        if (!ReferenceEquals(Navigation.SelectedItem, LibraryItem)) linkedVersion = null;
        if ((Navigation.SelectedItem as NavigationViewItem)?.Tag is not "Events")
        {
            eventQuery = "";
            installedOnly = false;
        }
        Scroller.ChangeView(0, 0, null, disableAnimation: true);
        Render();
    }

    private void Render()
    {
        Page.Children.Clear();
        var section = (Navigation.SelectedItem as NavigationViewItem)?.Tag as string;
        if (section != "Lan" || session != null || IsBusy) StopBrowsing();
        switch (section)
        {
            case "Events":
                RenderEvents();
                break;
            case "Lan":
                RenderLan();
                break;
            case "Sessions":
                RenderSessions();
                break;
            case "Profile":
                RenderProfile();
                break;
            case "Diagnostics":
                RenderDiagnostics();
                break;
            default:
                RenderLibrary();
                break;
        }
    }

    private void RenderDiagnostics()
    {
        Heading("Diagnostics", "Build identity, file integrity, and runtime availability.");
        RenderUpdates();
        RenderLogs();
        if (report is null)
        {
            Page.Children.Add(Card("Installation check", Text("Import a Fortnite folder to inspect its files."),
                Action("Import build", Import, primary: true)));
        }
        else
        {
            Page.Children.Add(Card("Installation check",
                Text(Summary(report), role: TextRole.Strong),
                Text(report.Root, quiet: true),
                Text($"Checked {report.CheckedAt.ToLocalTime():g}", quiet: true),
                ActionRow(
                    Action("Verify archives", Verify, primary: true, enabled: report.Profile is not null),
                    Action("Copy report", CopyReport),
                    Action("Select folder", Import, enabled: session == null))));

            var auditRows = new List<UIElement>();
            foreach (var file in report.Files)
            {
                var prefix = file.State switch
                {
                    FileCheckState.HashMatched => "SHA-256 match",
                    FileCheckState.SizeMatched => "Size match",
                    FileCheckState.Missing => "Missing",
                    FileCheckState.SizeMismatch => "Size mismatch",
                    FileCheckState.HashMismatch => "SHA-256 mismatch",
                    _ => "Unreadable"
                };
                auditRows.Add(new StackPanel
                {
                    Spacing = 3,
                    Children =
                    {
                        Text(Path.GetFileName(file.Expected.Path), role: TextRole.Strong),
                        Text($"{prefix} · {file.Detail}", quiet: true)
                    }
                });
            }

            if (auditRows.Count > 0)
            {
                Page.Children.Add(Card(report.PendingCatalog ? "Files awaiting verification" : LocalCatalog ? "Recorded files" : "Reference files", [.. auditRows]));
            }
        }

        if (ReportIsSelected && report!.LayoutMatched && !LocalCatalog) RenderRocketTimeline();

        Page.Children.Add(Card("Game runtime",
            Text(StartStatus(SessionMode.Standalone)),
            Text(profile.Event.RuntimeRequirement, quiet: true)));
    }

    private sealed record ScanSettings(string? Root, string[] Ignored);
    private ScanSettings scans = new(null, []);
    private string ScanFile => Path.Combine(App.Home, "Data", "build-folder.json");
    private string libraryQuery = "";
    private bool libraryInstalledOnly;

    private void SaveScan(ScanSettings settings)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(ScanFile)!);
        var temp = ScanFile + "." + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllText(temp, System.Text.Json.JsonSerializer.Serialize(settings));
            File.Move(temp, ScanFile, true);
            scans = settings;
        }
        finally { File.Delete(temp); }
    }

    private async Task ScanFolder(string root, CancellationToken token)
    {
        WorkLabel.Text = "Looking for Fortnite builds";
        var paths = await Task.Run(() => BuildDiscovery.Find(root, token).ToList(), token);
        int count = 0;
        rejected.Clear();
        foreach (var path in paths)
        {
            token.ThrowIfCancellationRequested();
            if (scans.Ignored.Contains(path, StringComparer.OrdinalIgnoreCase)) continue;
            bool known = library.TryGetValue(path, out var previous);
            if (previous?.LayoutMatched == true) continue;
            WorkLabel.Text = "Reading " + Path.GetFileName(path);
            var item = await inspector.ReadAsync(path, token);
            if (item.LibraryVersion == null && !item.LayoutMatched)
            {
                if (known) library[path] = item;
                else rejected.Add(item);
                continue;
            }
            folders = await store.RememberAsync(item.Root, token);
            library[item.Root] = item;
            if (item.LayoutMatched && (report?.LayoutMatched != true || selectedFolder == item.Root)) SelectBuild(item);
            if (!known) count++;
        }
        libraryQuery = "";
        libraryInstalledOnly = false;
        if (paths.Count == 0)
            ShowNotice("No Fortnite builds found", "Choose the folder that contains your build folders.", InfoBarSeverity.Warning);
        else if (rejected.Count > 0)
            ShowNotice(rejected.Count == 1 ? "1 build could not be added" : $"{rejected.Count} builds could not be added",
                (count == 0 ? "" : count == 1 ? "1 new build was added. " : $"{count} new builds were added. ") + "See what needs attention below.",
                InfoBarSeverity.Warning);
        else
            ShowNotice(count == 0 ? "No new builds" : count == 1 ? "1 new build added" : $"{count} new builds added",
                count == 0 ? "Your library is up to date." : "You can select them in your library.",
                count == 0 ? InfoBarSeverity.Informational : InfoBarSeverity.Success);
    }

    private async void ChooseFolder(object sender, RoutedEventArgs args)
    {
        await RunAsync("Choosing a builds folder", async token =>
        {
            var folder = await PickFolderAsync("Choose the folder containing your Fortnite builds", "Use this folder");
            if (folder == null) return;
            token.ThrowIfCancellationRequested();
            SaveScan(new(folder, scans.Ignored));
            await ScanFolder(folder, token);
        });
    }

    private void Import(object sender, RoutedEventArgs args) => ImportBuild();
    private async void ImportBuild(string? expected = null, string? replaces = null)
    {
        await RunAsync("Selecting a game folder", async token =>
        {
            var picked = await PickFolderAsync(expected == null ? "Select a Fortnite build" : $"Select Fortnite {expected}", "Select build");
            if (picked == null) return;
            WorkLabel.Text = "Reading build information";
            var item = await inspector.ReadAsync(picked, token);
            var version = item.Profile?.Identity.Version ?? item.LibraryVersion;
            if (!item.LayoutMatched && item.LibraryVersion == null)
            {
                ShowNotice("Build could not be imported", item.Error ?? Summary(item), InfoBarSeverity.Warning);
                return;
            }
            if (expected != null && version != expected)
            {
                ShowNotice("Different version", $"This folder contains Fortnite {version}. Choose Fortnite {expected}.", InfoBarSeverity.Warning);
                return;
            }
            folders = await store.RememberAsync(item.Root, token);
            if (scans.Ignored.Contains(item.Root, StringComparer.OrdinalIgnoreCase))
                SaveScan(scans with { Ignored = scans.Ignored.Where(x => !x.Equals(item.Root, StringComparison.OrdinalIgnoreCase)).ToArray() });
            library[item.Root] = item;
            rejected.RemoveAll(b => SameFolder(b.Root, item.Root));
            if (replaces != null && !SameFolder(replaces, item.Root))
            {
                folders = await store.ForgetAsync(replaces, token);
                library.Remove(replaces);
                rejected.RemoveAll(b => SameFolder(b.Root, replaces));
            }
            if (item.LayoutMatched) SelectBuild(item);
            libraryQuery = "";
            ShowNotice($"Fortnite {version} imported", item.LibraryVersion != null ? "Saved in Library. This build cannot be played in LiveNite yet."
                : item.PendingCatalog ? "Full archive verification runs on first play." : "Ready to select in Play.", InfoBarSeverity.Success);
        });
    }

    private async Task CompleteCatalog(BuildReport current, CancellationToken token)
    {
        WorkLabel.Text = $"Recording the {current.Profile!.Identity.Version} archives for first play";
        var complete = await inspector.ImportAsync(current.Root, VerificationProgress(token), token);
        if (!complete.LayoutMatched || complete.Profile?.Identity != current.Profile.Identity)
            throw new InvalidDataException(complete.Error ?? "The game folder has changed. Import it again.");
        library[current.Root] = report = complete;
    }

    private void SelectBuild(BuildReport? build)
    {
        selectedFolder = build?.Root;
        report = build;
        playlist = build?.Profile is { } chosen && Versions.For(chosen.Identity).Playlist != null ? MatchPlaylist.EventTeams : MatchPlaylist.Solo;
        eventData = null;
        eventDataRoot = null;
    }

    private async void SwitchBuild(string folder)
    {
        if (IsBusy || session != null) return;
        await RunAsync("Checking the selected build", async token =>
        {
            var build = await inspector.ReadAsync(folder, token);
            folders = await store.RememberAsync(folder, token);
            library[folder] = build;
            SelectBuild(build);
            if (!build.LayoutMatched) ShowNotice("Check this build", Summary(build), InfoBarSeverity.Warning);
        });
    }

    private async void Forget(BuildReport build)
    {
        if (session != null || IsBusy || closing) return;
        var root = build.Root;
        var dialog = new ContentDialog
        {
            XamlRoot = Page.XamlRoot,
            Title = $"Remove {build.Profile?.Identity.DisplayName ?? "this folder"} from LiveNite?",
            Content = $"Your game files will stay on disk. You can import this folder again.\n\n{root}",
            PrimaryButtonText = "Remove", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Close
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary || session != null || closing || IsBusy) return;

        await RunAsync("Updating the library", async (token) =>
        {
            folders = await store.ForgetAsync(root, token);
            library.Remove(root);
            rejected.RemoveAll(b => SameFolder(b.Root, root));
            if (scans.Root != null && !scans.Ignored.Contains(root, StringComparer.OrdinalIgnoreCase))
                SaveScan(scans with { Ignored = [.. scans.Ignored, root] });
            if (string.Equals(root, selectedFolder, StringComparison.OrdinalIgnoreCase))
                SelectBuild(folders.Select(folder => library.GetValueOrDefault(folder))
                    .FirstOrDefault(candidate => candidate?.LayoutMatched == true)
                    ?? folders.Select(folder => library.GetValueOrDefault(folder)).FirstOrDefault(b => b?.Profile != null));

            ShowNotice("Build removed", "Removed the folder reference from the library.", InfoBarSeverity.Informational);
        }, canCancel: false);
    }

    private async void Verify(object sender, RoutedEventArgs args)
    {
        if (report is not { Profile: not null } current)
        {
            return;
        }

        await RunAsync("Starting SHA-256 verification", async (token) =>
        {
            if (current.PendingCatalog)
            {
                await CompleteCatalog(current, token);
                ShowNotice("Verification complete", "Recorded the first local archive hashes.", InfoBarSeverity.Success);
                return;
            }
            report = await inspector.InspectAsync(current.Root, verifyArchives: true, VerificationProgress(token), token);
            library[current.Root] = report;
            var success = report.CatalogVerified;
            ShowNotice(success ? "Verification complete" : "Verification found a difference", Summary(report),
                success ? InfoBarSeverity.Success : InfoBarSeverity.Warning);
        });
    }

    private Progress<ScanProgress> VerificationProgress(CancellationToken token) => new(update =>
    {
        if (closing || token.IsCancellationRequested || !IsBusy)
        {
            return;
        }

        WorkLabel.Text = $"Checking {Path.GetFileName(update.FilePath)}";
        Gauge.IsIndeterminate = false;
        Gauge.Value = update.Percent;
    });

    private void CopyReport(object sender, RoutedEventArgs args)
    {
        if (report is not { } current)
        {
            return;
        }

        var details = new StringBuilder("LiveNite installation report");
        details.AppendLine().AppendLine(current.CheckedAt.ToString("O")).AppendLine(current.Root)
            .AppendLine(Summary(current));
        foreach (var file in current.Files)
        {
            details.AppendLine().AppendLine(file.Expected.Path)
                .AppendLine($"  {file.State}: {file.Detail}")
                .AppendLine($"  Reference: {file.Expected.Bytes} bytes, SHA-256 {file.Expected.Sha256}");
        }

        details.AppendLine().AppendLine(profile.Event.RuntimeRequirement);
        try
        {
            var data = new DataPackage();
            data.SetText(details.ToString());
            Clipboard.SetContent(data);
            Clipboard.Flush();
            ShowNotice("Report copied", "The installation report is on the clipboard.", InfoBarSeverity.Success);
        }
        catch (COMException ex)
        {
            ShowNotice("Clipboard unavailable", ex.Message, InfoBarSeverity.Warning);
        }
    }

    private async Task RunAsync(string label, Func<CancellationToken, Task> action, bool canCancel = true)
    {
        if (IsBusy || closing)
        {
            return;
        }

        using var cancellation = new CancellationTokenSource();
        operation = cancellation;
        Notice.IsOpen = false;
        WorkLabel.Text = label;
        Gauge.Value = 0;
        Gauge.IsIndeterminate = true;
        CancelButton.Visibility = canCancel ? Visibility.Visible : Visibility.Collapsed;
        WorkStatus.Visibility = Visibility.Visible;
        UpdateTaskbar();
        Render();
        try
        {
            await action(cancellation.Token);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            if (!closing)
            {
                ShowNotice("Cancelled", "The operation was stopped before it finished.", InfoBarSeverity.Informational);
            }
        }
        catch (Exception ex)
        {
            // Every caller is an event handler, so anything escaping here would end the app.
            if (!closing)
            {
                ShowNotice("Operation could not finish", ex.Message, InfoBarSeverity.Error);
            }
        }
        finally
        {
            operation = null;
            UpdateTaskbar();
            if (!closing)
            {
                WorkStatus.Visibility = Visibility.Collapsed;
                Render();
            }
        }
    }

    private void CancelWork(object sender, RoutedEventArgs args) => operation?.Cancel();

    private void NavigateTo(string page)
    {
        Navigation.SelectedItem = Navigation.MenuItems.OfType<NavigationViewItem>()
            .Single(item => item.Tag is string tag && tag == page);
    }

    private void ShowNotice(string title, string message, InfoBarSeverity severity)
    {
        if (closing)
        {
            return;
        }

        Notice.Title = title;
        Notice.Message = message;
        Notice.Severity = severity;
        Notice.IsOpen = true;
    }

    private static string Summary(BuildReport result)
    {
        if (result.Error is not null)
        {
            return result.Error;
        }

        if (result.PendingCatalog) return $"{result.Profile!.Identity.Version} · Archive checksums will be recorded before first play. Choose Verify to run the check now.";
        if (result.Profile != null && LegacyBuilds.IsLocal(result.Profile.Identity) && result.LayoutMatched)
            return result.CatalogVerified
                ? $"{result.Profile.Identity.Version} · All {result.Files.Count} files match the saved checksums."
                : $"{result.Profile.Identity.Version} · Client and {result.Files.Count - 1} file sizes checked. Launch checks for changed files.";

        if (result.CatalogVerified)
        {
            return "Client and all six catalogued archives match the reference SHA-256 hashes.";
        }

        return result.LayoutMatched
            ? "Client SHA-256 and six archive sizes match. Launch checks for changed archives."
            : "Client identified. One or more catalogued archives are missing, changed, or unreadable.";
    }

    private void Heading(string title, string subtitle)
    {
        var heading = Text(title, role: TextRole.Title);
        AutomationProperties.SetHeadingLevel(heading, AutomationHeadingLevel.Level1);
        Page.Children.Add(new StackPanel { Spacing = 4, Children = { heading, Text(subtitle, quiet: true) } });
    }

    private enum TextRole { Body, Strong, Title, Subtitle }

    private TextBlock Text(string value, bool quiet = false, TextRole role = TextRole.Body)
    {
        var block = new TextBlock
        {
            Text = value,
            FontSize = role switch
            {
                TextRole.Title => 38,
                TextRole.Subtitle => 21,
                _ => 14
            },
            TextWrapping = TextWrapping.Wrap
        };
        if (role != TextRole.Body)
        {
            block.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
        }
        if (quiet && !highContrast)
        {
            block.Foreground = Paint(194, 192, 207);
        }

        return block;
    }

    private static SolidColorBrush Paint(byte red, byte green, byte blue)
        => new(Windows.UI.Color.FromArgb(255, red, green, blue));

    private Border Card(string title, params UIElement[] elements)
    {
        var heading = Text(title, role: TextRole.Subtitle);
        AutomationProperties.SetHeadingLevel(heading, AutomationHeadingLevel.Level2);
        var body = new StackPanel { Spacing = 11, Children = { heading } };
        foreach (var item in elements)
        {
            body.Children.Add(item);
        }

        return new Border
        {
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(22),
            BorderThickness = new Thickness(1),
            BorderBrush = highContrast ? null : Paint(66, 63, 78),
            Background = highContrast ? null : Paint(32, 31, 39),
            Child = body
        };
    }

    private static UIElement ActionRow(params Button[] buttons)
    {
        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10
        };
        foreach (var button in buttons)
        {
            row.Children.Add(button);
        }

        var container = new Grid { Children = { row } };
        container.SizeChanged += (_, args) =>
            row.Orientation = args.NewSize.Width < 365 ? Orientation.Vertical : Orientation.Horizontal;
        return container;
    }

    private Button Action(string label, RoutedEventHandler handler, bool primary = false, bool enabled = true)
    {
        var button = new Button { Content = label, IsEnabled = enabled && !IsBusy };
        if (primary && !highContrast)
        {
            button.Background = Paint(184, 173, 255);
            button.Foreground = Paint(28, 21, 54);
        }

        button.Click += handler;
        return button;
    }
}
