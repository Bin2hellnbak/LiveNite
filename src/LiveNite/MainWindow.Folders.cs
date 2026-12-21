using LiveNite.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;

namespace LiveNite;

public sealed partial class MainWindow
{
    // Builds found by the last check that cannot be added. They are never saved to the library.
    private readonly List<BuildReport> rejected = [];

    private Border FolderBar()
    {
        var path = scans.Root;
        bool found = path != null && Directory.Exists(path);
        var icon = new FontIcon { Glyph = path != null && !found ? "" : "", FontSize = 20 };
        if (!highContrast) icon.Foreground = path != null && !found ? Paint(255, 200, 112) : Paint(201, 188, 255);

        var detail = Text(path == null ? "Choose the folder that holds your Fortnite builds and LiveNite will add them for you."
            : found ? path : path + "\nThis folder can't be found. Reconnect the drive or choose the folder again.", quiet: true);
        if (found)
        {
            detail.MaxLines = 1;
            detail.TextTrimming = TextTrimming.CharacterEllipsis;
        }
        if (path != null) ToolTipService.SetToolTip(detail, path);
        var label = new StackPanel
        {
            Spacing = 2, VerticalAlignment = VerticalAlignment.Center,
            Children = { Text("Builds folder", role: TextRole.Strong), detail }
        };

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        if (found)
            buttons.Children.Add(Action("Check for new builds", async (_, _) =>
                await RunAsync("Checking for new builds", token => ScanFolder(path!, token)), enabled: session == null));
        else
            buttons.Children.Add(Action("Choose folder", ChooseFolder, primary: true, enabled: session == null));
        if (path != null) buttons.Children.Add(FolderMenu(path, found));

        var layout = new Grid { ColumnSpacing = 14 };
        layout.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        layout.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        layout.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        layout.RowDefinitions.Add(new() { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new() { Height = GridLength.Auto });
        Grid.SetColumn(label, 1);
        layout.Children.Add(icon);
        layout.Children.Add(label);
        layout.Children.Add(buttons);
        layout.SizeChanged += (_, e) =>
        {
            bool small = e.NewSize.Width < 560;
            Grid.SetRow(buttons, small ? 1 : 0);
            Grid.SetColumn(buttons, small ? 1 : 2);
            buttons.Margin = new Thickness(0, small ? 10 : 0, 0, 0);
        };
        return Panel(layout, attention: false);
    }

    private Button FolderMenu(string path, bool found)
    {
        var menu = new MenuFlyout();
        void Add(string text, string glyph, RoutedEventHandler click)
        {
            var item = new MenuFlyoutItem { Text = text, Icon = new FontIcon { Glyph = glyph } };
            item.Click += click;
            menu.Items.Add(item);
        }
        if (found)
        {
            Add("Change folder", "", ChooseFolder);
            Add("Open in File Explorer", "", (_, _) => OpenFolder(path));
        }
        Add("Forget this folder", "", async (_, _) => await RunAsync("Updating library", _ =>
        {
            SaveScan(scans with { Root = null });
            rejected.Clear();
            return Task.CompletedTask;
        }, canCancel: false));
        var more = new Button
        {
            Content = new FontIcon { Glyph = "", FontSize = 16 }, Flyout = menu,
            VerticalAlignment = VerticalAlignment.Stretch, IsEnabled = session == null && !IsBusy
        };
        AutomationProperties.SetName(more, "More folder options");
        ToolTipService.SetToolTip(more, "More folder options");
        return more;
    }

    private Border? FolderProblems()
    {
        var problems = library.Values.Where(b => !b.LayoutMatched && b.LibraryVersion == null)
            .Concat(rejected.Where(b => !library.ContainsKey(b.Root))).ToArray();
        if (problems.Length == 0) return null;

        var heading = Text(problems.Length == 1 ? "1 build needs attention" : $"{problems.Length} builds need attention", role: TextRole.Subtitle);
        AutomationProperties.SetHeadingLevel(heading, AutomationHeadingLevel.Level2);
        var icon = new FontIcon { Glyph = "", FontSize = 20 };
        if (!highContrast) icon.Foreground = Paint(255, 200, 112);
        var body = new StackPanel
        {
            Spacing = 16,
            Children = { new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { icon, heading } } }
        };
        foreach (var build in problems)
        {
            var name = build.Profile?.Identity.DisplayName ?? Path.GetFileName(build.Root);
            var location = Text(build.Root, quiet: true);
            location.FontSize = 12;
            location.IsTextSelectionEnabled = true;
            bool exists = Directory.Exists(build.Root);
            var first = exists
                ? Action("Check again", (_, _) => Recheck(build), enabled: session == null)
                : Action("Find folder", (_, _) => ImportBuild(build.Profile?.Identity.Version, build.Root), enabled: session == null);
            AutomationProperties.SetName(first, (exists ? "Check again: " : "Find folder for ") + name);
            var remove = Action("Remove", (_, _) => Forget(build), enabled: session == null);
            AutomationProperties.SetName(remove, $"Remove {name} from library");
            ToolTipService.SetToolTip(remove, "Remove this from LiveNite. Your files stay on disk.");
            var actions = exists
                ? ActionRow(first, Action("Open folder", (_, _) => OpenFolder(build.Root)), remove)
                : ActionRow(first, remove);
            body.Children.Add(new StackPanel
            {
                Spacing = 5,
                Children = { Text(name, role: TextRole.Strong), Text(Problem(build, exists)), location, actions }
            });
        }
        return Panel(body, attention: true);
    }

    private static string Problem(BuildReport build, bool exists)
    {
        if (!exists) return "This folder can't be found. It may have been moved, renamed or be on a drive that isn't connected.";
        if (!File.Exists(Path.Combine(build.Root, RecordedCatalog.Client)))
            return "Fortnite isn't in this folder. Choose the folder that contains Engine and FortniteGame.";
        var bad = build.Files.Where(f => f.State is not (FileCheckState.SizeMatched or FileCheckState.HashMatched or FileCheckState.CachedMatch))
            .Select(f => Path.GetFileName(f.Expected.Path)).ToArray();
        if (build.Profile != null && bad.Length > 0)
            return $"{(bad.Length == 1 ? "A game file is" : $"{bad.Length} game files are")} missing, changed or unreadable: "
                + string.Join(", ", bad.Take(3)) + (bad.Length > 3 ? $" and {bad.Length - 3} more" : "") + ".";
        // The general client message describes choosing a folder, which is not the problem here.
        return build.Files.Count > 0 || build.Error == null
            ? "LiveNite can't recognize this version. The build may be incomplete or unsupported." : build.Error;
    }

    private async void Recheck(BuildReport build) => await RunAsync("Checking " + Path.GetFileName(build.Root), async token =>
    {
        var item = await inspector.ReadAsync(build.Root, token);
        if (item.LayoutMatched || item.LibraryVersion != null)
        {
            folders = await store.RememberAsync(item.Root, token);
            rejected.RemoveAll(b => SameFolder(b.Root, build.Root));
            library[item.Root] = item;
            if (item.LayoutMatched && (report?.LayoutMatched != true || SameFolder(selectedFolder, item.Root))) SelectBuild(item);
            ShowNotice("Build fixed", $"Fortnite {item.Profile?.Identity.Version ?? item.LibraryVersion} is in your library.", InfoBarSeverity.Success);
            return;
        }
        if (library.ContainsKey(build.Root)) library[build.Root] = item;
        else if (rejected.FindIndex(b => SameFolder(b.Root, build.Root)) is >= 0 and var index) rejected[index] = item;
        if (SameFolder(report?.Root, item.Root)) report = item;
        ShowNotice("Still not working", Problem(item, Directory.Exists(item.Root)), InfoBarSeverity.Warning);
    });

    private void OpenFolder(string path)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true }); }
        catch (Exception ex) { ShowNotice("Could not open the folder", ex.Message, InfoBarSeverity.Error); }
    }

    private static bool SameFolder(string? left, string? right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

    private Border Panel(UIElement content, bool attention) => new()
    {
        CornerRadius = new CornerRadius(12), Padding = new Thickness(18, 14, 18, 14), BorderThickness = new Thickness(1),
        BorderBrush = highContrast ? null : attention ? Paint(133, 101, 48) : Paint(66, 63, 78),
        Background = highContrast ? null : attention ? Paint(43, 36, 28) : Paint(32, 31, 39),
        Child = content
    };
}
