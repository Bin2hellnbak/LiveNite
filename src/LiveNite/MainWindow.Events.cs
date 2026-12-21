using LiveNite.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.UI;

namespace LiveNite;

public sealed partial class MainWindow
{
    private string eventQuery = "";
    private bool installedOnly;
    private EventStatus? statusFilter;
    private static readonly (string Label, EventStatus? Status)[] StatusChoices =
        [("All", null), ("Perfectly works", EventStatus.PerfectlyWorks), ("Mostly works", EventStatus.MostlyWorks),
         ("Partly works", EventStatus.PartlyWorks), ("Barely works", EventStatus.BarelyWorks),
         ("Broken", EventStatus.Broken), ("Unknown", EventStatus.Unknown)];
    private (LiveEvent Entry, double Top)? eventAnchor;

    // Prefer the selected folder, then the most recently used healthy copy.
    private BuildReport? EventBuild(LiveEvent entry)
    {
        return folders.Select(folder => library.GetValueOrDefault(folder))
            .Where(build => build?.Profile?.Identity.Version == entry.Version)
            .OrderByDescending(build => build!.LayoutMatched)
            .ThenByDescending(build => build!.Root == selectedFolder)
            .FirstOrDefault() ?? library.Values.FirstOrDefault(b => b.LibraryVersion == entry.Version);
    }

    private bool IsCurrentEvent(LiveEvent entry) =>
        ReportIsSelected && report?.Profile?.Identity.Version == entry.Version;

    private void RenderEvents()
    {
        Heading("Live events", session != null ? "End your session to switch events."
            : "Select an installed event to switch Fortnite versions.");

        var search = new TextBox { PlaceholderText = "Search by event or version", Text = eventQuery };
        AutomationProperties.SetName(search, "Search by event or version");
        var installed = new CheckBox { Content = "Installed", IsChecked = installedOnly, MinWidth = 0 };
        var status = new ComboBox
        {
            ItemsSource = StatusChoices.Select(choice => choice.Label).ToArray(),
            SelectedIndex = Array.FindIndex(StatusChoices, choice => choice.Status == statusFilter),
            MinWidth = 150, VerticalAlignment = VerticalAlignment.Center
        };
        AutomationProperties.SetName(status, "Filter by event status");
        var count = Text("", quiet: true);
        count.VerticalAlignment = VerticalAlignment.Center;
        var filters = new Grid { ColumnSpacing = 16, RowSpacing = 6 };
        filters.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        filters.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        filters.RowDefinitions.Add(new() { Height = GridLength.Auto });
        filters.RowDefinitions.Add(new() { Height = GridLength.Auto });
        var options = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16, Children = { count, status, installed } };
        Grid.SetColumn(options, 1);
        filters.Children.Add(search);
        filters.Children.Add(options);
        filters.SizeChanged += (_, args) =>
        {
            bool compact = args.NewSize.Width < 600;
            Grid.SetColumnSpan(search, compact ? 2 : 1);
            Grid.SetColumn(options, compact ? 0 : 1);
            Grid.SetRow(options, compact ? 1 : 0);
        };
        Page.Children.Add(filters);

        var list = new StackPanel { Spacing = 12 };
        Page.Children.Add(list);
        var rows = new List<(LiveEvent Entry, Grid Card, bool Installed)>();
        foreach (var entry in LiveEvent.Catalog)
        {
            var build = EventBuild(entry);
            var card = EventRow(entry, build);
            rows.Add((entry, card, build?.LayoutMatched == true || build?.LibraryVersion != null));
            list.Children.Add(card);
        }
        var empty = Text("No matching events. Try a different name or version, or clear the filters.", quiet: true);
        list.Children.Add(empty);

        void Filter()
        {
            var query = eventQuery.Trim();
            int matches = 0;
            foreach (var row in rows)
            {
                bool visible = (!installedOnly || row.Installed) && (statusFilter == null || row.Entry.Status == statusFilter)
                    && row.Entry.Matches(query);
                row.Card.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
                if (visible) matches++;
            }
            count.Text = matches == 1 ? "1 event" : $"{matches} events";
            empty.Visibility = matches == 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        search.TextChanged += (_, _) => { eventQuery = search.Text; Filter(); };
        installed.Click += (_, _) => { installedOnly = installed.IsChecked == true; Filter(); };
        status.SelectionChanged += (_, _) =>
        {
            if (status.SelectedIndex < 0) return;
            statusFilter = StatusChoices[status.SelectedIndex].Status;
            Filter();
        };
        Filter();
    }

    private Grid EventRow(LiveEvent entry, BuildReport? build)
    {
        bool installed = build?.LayoutMatched == true;
        bool selected = installed && IsCurrentEvent(entry);
        string state = build == null ? "Not installed" : build.LibraryVersion != null ? "Library only" : !installed ? "Needs attention" :
            selected ? "Selected" : "Select";
        var caption = $"FORTNITE {entry.Version}   ·   {entry.DateLabel.ToUpperInvariant()}";
        var view = LibraryAction("View version", "\uE8A7", (_, _) =>
        {
            linkedVersion = entry.Version;
            NavigateTo("Library");
        });
        AutomationProperties.SetName(view, $"View Fortnite {entry.Version} in Library");
        AutomationProperties.SetAutomationId(view, "ViewVersion-" + entry.Key);
        ToolTipService.SetToolTip(view, $"Show Fortnite {entry.Version} in Library");
        var actions = RowActions();
        actions.Children.Add(view);
        var row = CatalogRow(caption, entry.Name, entry.Description, EventArt(entry),
            selected, state, entry: entry, available: installed, actions: actions);
        var card = WithRowActions(row);
        var status = StatusBadge(entry.Status);
        status.HorizontalAlignment = HorizontalAlignment.Right;
        status.VerticalAlignment = VerticalAlignment.Top;
        status.Margin = new Thickness(0, 16, 22, 0);
        status.IsHitTestVisible = false;
        card.Children.Add(status);
        AutomationProperties.SetName(row, $"{entry.Name}, Fortnite {entry.Version}, {state}, event status {StatusChoices.First(choice => choice.Status == entry.Status).Label}");
        AutomationProperties.SetHelpText(row, $"{entry.DateLabel}. {entry.Description}");
        AutomationProperties.SetAutomationId(row, "Event-" + entry.Key);
        if (!installed) return card;

        // Keep the clicked event visible when changing builds redraws the list.
        if (!IsBusy && eventAnchor is { } anchor && anchor.Entry == entry)
        {
            eventAnchor = null;
            row.Loaded += (_, _) => DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                if (!row.IsLoaded || row.ActualHeight == 0) return;
                double top = row.TransformToVisual(Scroller).TransformPoint(default).Y;
                double target = Math.Clamp(anchor.Top, 0, Math.Max(0, Scroller.ViewportHeight - row.ActualHeight));
                row.Focus(FocusState.Programmatic);
                Scroller.ChangeView(null, Math.Clamp(Scroller.VerticalOffset + top - target, 0, Scroller.ScrollableHeight),
                    null, disableAnimation: true);
            });
        }
        if (selected) return card;
        ToolTipService.SetToolTip(row, $"Select Fortnite {entry.Version}");
        row.Click += (_, _) =>
        {
            if (session != null || IsBusy) return;
            eventAnchor = (entry, row.TransformToVisual(Scroller).TransformPoint(default).Y);
            SwitchBuild(build!.Root);
        };
        return card;
    }

    private static Uri? EventArt(LiveEvent entry)
    {
        foreach (var ext in new[] { ".jpg", ".png", ".jpeg" })
        {
            var file = System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "Events", entry.Key + ext);
            if (File.Exists(file)) return new Uri(file);
        }
        return entry.Version switch
        {
            "4.5" => new Uri("ms-appx:///Assets/Season4.png"),
            "10.40" => new Uri("ms-appx:///Assets/SeasonX.jpg"),
            _ => null
        };
    }

    // Temporary artwork uses native shapes so it scales with the Library cards.
    private UIElement EventPlaceholder(LiveEvent entry)
    {
        var (start, end) = (Array.IndexOf(LiveEvent.Catalog, entry) % 5) switch
        {
            0 => (0x422880, 0xB7457F),
            1 => (0x193566, 0x437CC4),
            2 => (0x392269, 0x8552C7),
            3 => (0x114754, 0x248E9D),
            _ => (0x582547, 0xB65B53)
        };
        static Color Shade(int rgb) => Color.FromArgb(255, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
        var canvas = new Grid
        {
            Width = 240, Height = 135,
            Clip = new RectangleGeometry { Rect = new Windows.Foundation.Rect(0, 0, 240, 135) },
            Background = new LinearGradientBrush
            {
                StartPoint = new(0, 1), EndPoint = new(1, 0),
                GradientStops = {
                    new GradientStop { Offset = 0, Color = Shade(start) },
                    new GradientStop { Offset = 1, Color = Shade(end) }
                }
            }
        };
        var ink = Paint(245, 243, 255);
        foreach (double size in new double[] { 84, 121, 177, 248 })
            canvas.Children.Add(new Ellipse
            {
                Width = size, Height = size, Stroke = ink, StrokeThickness = size == 84 ? 1.6 : 1,
                Opacity = size == 84 ? .53 : .18, VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(-100)
            });
        var glyph = entry.Key switch
        {
            "showtime" or "astronomical" or "rift-tour" or "daft-punk" or "remix-prelude" or "remix-finale" => "\uE8D6",
            "cube-sinking" or "pandoras-box" => "\uF158",
            "zero-hour" or "out-of-time" => "\uE823",
            _ when entry.Key.StartsWith("new-year-") => "\uE735",
            _ => "\uE787"
        };
        canvas.Children.Add(new FontIcon { Glyph = glyph, FontSize = 32, Foreground = ink });
        return new Viewbox { Stretch = Stretch.UniformToFill, Child = canvas };
    }
}
