using LiveNite.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace LiveNite;

public sealed partial class MainWindow
{
    // A link is an exact version lookup. Preserve the normal search settings when returning.
    private string? linkedVersion;

    private void RenderLibrary()
    {
        var title = Text("Library", role: TextRole.Title);
        AutomationProperties.SetHeadingLevel(title, AutomationHeadingLevel.Level1);
        var add = Action("Add a build", Import, enabled: session == null);
        ToolTipService.SetToolTip(add, "Choose a single Fortnite folder from anywhere on this PC");
        var tools = (FrameworkElement)ActionRow(add);
        tools.VerticalAlignment = VerticalAlignment.Center;
        var top = new Grid { RowSpacing = 8, Children = { title, tools } };
        top.RowDefinitions.Add(new() { Height = GridLength.Auto });
        top.RowDefinitions.Add(new() { Height = GridLength.Auto });
        top.SizeChanged += (_, e) =>
        {
            var small = e.NewSize.Width < 430;
            Grid.SetRow(tools, small ? 1 : 0);
            tools.HorizontalAlignment = small ? HorizontalAlignment.Left : HorizontalAlignment.Right;
        };
        Page.Children.Add(top);
        Page.Children.Add(FolderBar());
        var problems = FolderProblems();
        if (problems != null) Page.Children.Add(problems);
        var search = new TextBox { PlaceholderText = "Search versions and events", Text = linkedVersion ?? libraryQuery };
        var installed = new CheckBox { Content = "Installed", IsChecked = linkedVersion == null && libraryInstalledOnly, MinWidth = 0 };
        var filters = new Grid { ColumnSpacing = 14 };
        filters.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        filters.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        Grid.SetColumn(installed, 1);
        filters.Children.Add(search);
        filters.Children.Add(installed);
        Page.Children.Add(filters);
        var versions = new StackPanel { Spacing = 12 };
        var rows = new List<(string Version, string Query, bool Local, Grid Row)>();
        var catalog = LiveEvent.Catalog.GroupBy(e => e.Version).ToDictionary(g => g.Key, g => g.ToArray());
        string? VersionOf(BuildReport b) => b.Profile?.Identity.Version ?? b.LibraryVersion;
        var local = library.Values.Where(b => VersionOf(b) != null).GroupBy(b => VersionOf(b)!).ToDictionary(g => g.Key, g => g.ToArray());
        foreach (var v in catalog.Keys.Union(local.Keys).OrderByDescending(local.ContainsKey).ThenBy(v => Version.Parse(v)))
        {
            LiveEvent[] events = catalog.GetValueOrDefault(v) ?? [];
            var builds = local.GetValueOrDefault(v) ?? [];
            void Add(BuildReport? build)
            {
                var card = VersionRow(v, events, build, builds.Length > 1);
                rows.Add((v, v + " " + string.Join(" ", events.Select(e => e.Name)), build != null, card));
                versions.Children.Add(card);
            }
            foreach (var b in builds) Add(b);
            if (builds.Length == 0) Add(null);
        }
        var empty = Text("No matching builds.", quiet: true);
        versions.Children.Add(empty);
        void Filter()
        {
            var any = false;
            foreach (var item in rows)
            {
                bool show = (installed.IsChecked != true || item.Local) && (linkedVersion != null
                    ? item.Version == linkedVersion
                    : item.Query.Contains(libraryQuery.Trim(), StringComparison.OrdinalIgnoreCase));
                item.Row.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
                any |= show;
            }
            if (problems != null) problems.Visibility = linkedVersion == null ? Visibility.Visible : Visibility.Collapsed;
            empty.Visibility = any ? Visibility.Collapsed : Visibility.Visible;
        }
        search.TextChanged += (_, _) =>
        {
            if (search.Text == linkedVersion) return;
            linkedVersion = null;
            libraryQuery = search.Text;
            libraryInstalledOnly = installed.IsChecked == true;
            Filter();
        };
        installed.Click += (_, _) => { libraryInstalledOnly = installed.IsChecked == true; Filter(); };
        Filter();
        Page.Children.Add(versions);
    }

    private static StackPanel RowActions() => new()
    {
        Orientation = Orientation.Horizontal, Spacing = 8,
        Margin = new Thickness(0, 7, 0, 0), HorizontalAlignment = HorizontalAlignment.Left
    };

    private Button LibraryAction(string label, string icon, RoutedEventHandler click, bool enabled = true)
    {
        var button = Action(label, click, enabled: enabled);
        var text = Text(label, role: TextRole.Strong);
        text.FontSize = 13;
        button.Content = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 7,
            Children = { new FontIcon { Glyph = icon, FontSize = 13 }, text }
        };
        button.Padding = new Thickness(10, 5, 10, 5);
        button.CornerRadius = new CornerRadius(8);
        return button;
    }

    private Button RemoveButton(BuildReport build)
    {
        var button = LibraryAction("Remove", "\uE74D", (_, _) => Forget(build), session == null);
        AutomationProperties.SetName(button, "Remove " + (build.Profile?.Identity.DisplayName ?? build.Root) + " from library");
        ToolTipService.SetToolTip(button, $"Remove {build.Root} from LiveNite. Your files stay on disk.");
        return button;
    }

    private static Uri? VersionArt(string version)
    {
        if (!int.TryParse(version.Split('.')[0], out int major) || major < 1) return null;
        var file = System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "Versions", $"{major}.jpg");
        return File.Exists(file) ? new Uri(file) : null;
    }

    private Grid VersionRow(string number, LiveEvent[] events, BuildReport? build, bool multiple)
    {
        var version = "Fortnite " + number;
        var entry = events.FirstOrDefault();
        var title = entry == null ? "No live event" : string.Join("  ·  ", events.Select(e => e.Name));
        bool selected = build != null && build.Root == selectedFolder;
        bool listed = build?.LibraryVersion != null;
        string state = build == null ? "Import" : listed ? "Installed" : selected ? "Selected" : "Select";
        var actions = RowActions();
        if (entry != null)
        {
            var view = LibraryAction(events.Length > 1 ? "View events" : "View event", "\uE8A7", (_, _) =>
            {
                eventQuery = events.Length > 1 ? number : entry.Name;
                installedOnly = false;
                NavigateTo("Events");
            });
            AutomationProperties.SetName(view, "View event for " + version);
            actions.Children.Add(view);
        }
        if (build == null)
        {
            var uri = BuildDiscovery.Download(number);
            bool exact = BuildDiscovery.HasDownload(number);
            var download = LibraryAction("Download", "\uE896", (_, _) =>
            {
                try
                {
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
                }
                catch (Exception ex) { ShowNotice("Could not open browser", ex.Message, InfoBarSeverity.Error); }
            });
            AutomationProperties.SetName(download, "Download " + version);
            ToolTipService.SetToolTip(download, exact ? "Open " + version + " on FortForge" : "Look for " + version + " on FortForge");
            actions.Children.Insert(0, download);
            if (!exact) title += "\nNo direct link on FortForge yet";
        }
        else actions.Children.Add(RemoveButton(build));
        if (listed) title += "\nLibrary only · Play unavailable";
        if (build?.PendingCatalog == true) title += "\nFull archive check on first play";
        var category = build == null ? "NOT INSTALLED" : "INSTALLED";
        if (number == "4.5" || number == "10.40") category += number == "4.5" ? "   /   SEASON 4" : "   /   SEASON X";
        var art = VersionArt(number) ?? (entry == null ? null : EventArt(entry));
        var row = CatalogRow(category, version, title, art, selected, state, build, multiple || listed, entry, !listed, actions);
        AutomationProperties.SetName(row, $"{version}, {title}, {state}" + (multiple ? ", " + build?.Root : ""));
        AutomationProperties.SetAutomationId(row, "Version-" + number);
        ToolTipService.SetToolTip(row, build?.Root ?? $"Import your {version} folder");
        row.Click += (_, _) =>
        {
            if (build == null) ImportBuild(number);
            else if (!listed && (!selected || !build.LayoutMatched)) SwitchBuild(build.Root);
        };

        return WithRowActions(row);
    }

    private StackPanel StatusBadge(EventStatus status)
    {
        var (label, red, green, blue) = status switch
        {
            EventStatus.PerfectlyWorks => ("Perfectly works", (byte)76, (byte)201, (byte)120),
            EventStatus.MostlyWorks => ("Mostly works", (byte)172, (byte)208, (byte)84),
            EventStatus.PartlyWorks => ("Partly works", (byte)240, (byte)190, (byte)64),
            EventStatus.BarelyWorks => ("Barely works", (byte)240, (byte)138, (byte)72),
            EventStatus.Broken => ("Broken", (byte)232, (byte)88, (byte)88),
            _ => ("Unknown", (byte)150, (byte)149, (byte)164)
        };
        var dot = new Microsoft.UI.Xaml.Shapes.Ellipse { Width = 10, Height = 10, VerticalAlignment = VerticalAlignment.Center };
        dot.Fill = highContrast ? new SolidColorBrush(Microsoft.UI.Colors.Gray) : Paint(red, green, blue);
        var text = Text(label, role: TextRole.Strong);
        text.FontSize = 13;
        if (!highContrast) text.Foreground = Paint(red, green, blue);
        var badge = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7, Children = { dot, text } };
        AutomationProperties.SetName(badge, "Event status: " + label);
        return badge;
    }

    // The action buttons remain clickable even when the card cannot be selected.
    private static Grid WithRowActions(Button row)
    {
        var content = (Grid)row.Content;
        row.Content = null;
        row.VerticalAlignment = VerticalAlignment.Stretch;
        content.Margin = new Thickness(12, 12, 20, 12);
        return new Grid { Children = { row, content } };
    }

    private Button CatalogRow(string category, string title, string subtitle, Uri? art,
        bool selected, string state, BuildReport? build = null, bool multiple = false, LiveEvent? entry = null, bool available = true, StackPanel? actions = null)
    {
        var thumbnail = new Border
        {
            Width = 240, Height = 135, CornerRadius = new CornerRadius(9),
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center,
            Background = art == null ? null : new ImageBrush
            {
                ImageSource = new BitmapImage(art) { DecodePixelWidth = 640 },
                Stretch = Stretch.UniformToFill, AlignmentX = AlignmentX.Center, AlignmentY = AlignmentY.Center
            }
        };
        if (art == null && entry != null) thumbnail.Child = EventPlaceholder(entry);
        if (art == null && entry == null)
        {
            thumbnail.Background = Paint(46, 39, 68);
            thumbnail.Child = new FontIcon { Glyph = "\uE7FC", FontSize = 34 };
        }
        var caption = Text(category, role: TextRole.Strong);
        caption.FontSize = 11;
        caption.CharacterSpacing = 90;
        if (!highContrast) caption.Foreground = selected ? Paint(201, 188, 255) : Paint(176, 175, 196);
        var version = Text(title, role: TextRole.Subtitle);
        version.FontSize = 26;
        var details = new StackPanel
        {
            Spacing = 4, VerticalAlignment = VerticalAlignment.Center,
            Children = { caption, version, Text(subtitle, quiet: true) }
        };
        if (build is { LayoutMatched: false, LibraryVersion: null }) details.Children.Add(Text("Needs attention", role: TextRole.Strong));
        if (multiple && build != null)
        {
            var path = Text(build.Root, quiet: true);
            path.FontSize = 12;
            path.MaxLines = 1;
            path.TextTrimming = TextTrimming.CharacterEllipsis;
            details.Children.Add(path);
        }

        if (actions != null)
        {
            thumbnail.IsHitTestVisible = false;
            foreach (var item in details.Children) item.IsHitTestVisible = false;
            details.Children.Add(actions);
            details.SizeChanged += (_, args) =>
                actions.Orientation = args.NewSize.Width < 270 ? Orientation.Vertical : Orientation.Horizontal;
        }

        var glyph = new FontIcon { Glyph = selected ? "\uE73E" : state == "Import" ? "\uE710" : "\uE76C", FontSize = 13 };
        if (!available) glyph.Visibility = Visibility.Collapsed;
        var label = Text(state, quiet: !available, role: available ? TextRole.Strong : TextRole.Body);
        var tag = new Border
        {
            Padding = available ? new Thickness(13, 7, 13, 7) : new Thickness(4, 7, 4, 7), CornerRadius = new CornerRadius(18),
            VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Left,
            Child = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7, Children = { glyph, label } }
        };
        if (!highContrast)
        {
            if (available) tag.Background = selected ? Paint(196, 179, 255) : Paint(56, 54, 70);
            if (selected) glyph.Foreground = label.Foreground = Paint(34, 22, 65);
        }
        var layout = new Grid { ColumnSpacing = 20 };
        layout.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        layout.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        layout.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        layout.RowDefinitions.Add(new() { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new() { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new() { Height = GridLength.Auto });
        layout.Children.Add(thumbnail);
        layout.Children.Add(details);
        if (actions != null) tag.IsHitTestVisible = false;
        layout.Children.Add(tag);
        Grid.SetColumn(details, 1);
        Grid.SetColumn(tag, 2);
        var row = new Button
        {
            Content = layout, HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(10, 10, 18, 10), CornerRadius = new CornerRadius(15),
            BorderThickness = new Thickness(selected ? 2 : 1), IsEnabled = available && !IsBusy && session == null
        };
        if (!highContrast)
        {
            row.Background = selected ? Paint(46, 39, 68) : Paint(32, 31, 41);
            row.BorderBrush = selected ? Paint(181, 157, 255) : Paint(68, 65, 81);

            // Keep WinUI's button states opaque so the card never fades through white.
            row.Resources["ButtonBackgroundPointerOver"] = selected ? Paint(53, 45, 77) : Paint(40, 38, 51);
            row.Resources["ButtonBorderBrushPointerOver"] = selected ? Paint(199, 181, 255) : Paint(103, 95, 132);
            row.Resources["ButtonBackgroundPressed"] = selected ? Paint(41, 35, 60) : Paint(29, 28, 37);
            row.Resources["ButtonBorderBrushPressed"] = row.BorderBrush;
            row.Resources["ButtonForegroundDisabled"] = Paint(242, 241, 249);
            row.Resources["ButtonBackgroundDisabled"] = row.Background;
            row.Resources["ButtonBorderBrushDisabled"] = row.BorderBrush;
        }
        // Stack the art above the title on narrow windows and at high display scaling.
        row.SizeChanged += (_, args) =>
        {
            var width = args.NewSize.Width;
            bool compact = width < (actions == null ? 520 : 590);
            bool tiny = width < 360;
            layout.ColumnSpacing = compact ? 8 : 20;
            details.Margin = compact ? new Thickness(0, 10, 0, 0) : new Thickness(0);
            tag.Margin = compact ? new Thickness(0, 10, 0, 0) : new Thickness(0);
            thumbnail.Width = compact ? Math.Max(1, width - 34) : width < 665 ? 172 : 240;
            thumbnail.Height = thumbnail.Width * 9 / 16;
            version.FontSize = width < 665 ? 21 : entry != null ? 23 : 26;
            Grid.SetColumnSpan(thumbnail, compact ? 3 : 1);
            Grid.SetColumn(details, compact ? 0 : 1);
            Grid.SetColumnSpan(details, tiny ? 3 : compact ? 2 : 1);
            Grid.SetRow(details, compact ? 1 : 0);
            Grid.SetRow(tag, tiny ? 2 : compact ? 1 : 0);
            Grid.SetColumn(tag, tiny ? 0 : 2);
            Grid.SetColumnSpan(tag, tiny ? 3 : 1);
        };
        return row;
    }
}
