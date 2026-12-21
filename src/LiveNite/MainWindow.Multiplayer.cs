using LiveNite.Backend;
using LiveNite.Core;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace LiveNite;

public sealed partial class MainWindow
{
    private readonly LanDiscovery discovery = new();
    private readonly DispatcherQueueTimer discoveryTimer;
    private StackPanel? nearby;

    private LanState shownState;
    private long nextListen;

    private void StopBrowsing()
    {
        discoveryTimer.Stop();
        discovery.Dispose();
        nearby = null;
    }

    private void UpdateDiscovery()
    {
        bool changed = discovery.Poll();
        // Another program can hold the port. Keep trying so nobody has to press a button.
        if (!discovery.Listening && Environment.TickCount64 >= nextListen) Listen();
        if (changed || discovery.State != shownState) ShowNearby();
    }

    private void Listen()
    {
        nextListen = Environment.TickCount64 + 4000;
        discovery.Listen();
    }

    private void BrowseLan()
    {
        nearby = new StackPanel { Spacing = 14 };
        Page.Children.Add(Card("Nearby games",
            Text("Games hosted on your network appear here by themselves.", quiet: true), nearby));
        if (!IsBusy)
        {
            Listen();
            discoveryTimer.Start();
        }
        ShowNearby();
    }

    private Grid NearbyMessage()
    {
        var (glyph, title, detail) = IsBusy ? ("\uE916", "One moment", "Nearby games will appear when LiveNite is ready.")
            : discovery.State switch
            {
                LanState.Unavailable => ("\uE7BA", "Nearby games are unavailable",
                    "Another app, or a second copy of LiveNite, may be in the way. LiveNite will keep trying. You can still join by IP below."),
                LanState.Offline => ("\uF384", "You are not connected to a network",
                    "Connect to Wi-Fi, Ethernet or your VPN. Games will appear here once you are online."),
                LanState.Radmin => ("\uE7FC", "No games right now",
                    "When a friend hosts, their game will show up here. On Radmin VPN, make sure you are both in the same Radmin network, or join by IP below."),
                _ => ("\uE7FC", "No games right now",
                    "When someone on your network hosts, their game will show up here. If it does not appear, join by IP below.")
            };
        var icon = new FontIcon { Glyph = glyph, FontSize = 24, VerticalAlignment = VerticalAlignment.Center };
        if (!highContrast)
            icon.Foreground = !IsBusy && discovery.State is (LanState.Unavailable or LanState.Offline) ? Paint(255, 200, 112) : Paint(201, 188, 255);
        var words = new StackPanel { Spacing = 3, Children = { Text(title, role: TextRole.Strong), Text(detail, quiet: true) } };
        Grid.SetColumn(words, 1);
        var message = new Grid { ColumnSpacing = 16, Margin = new Thickness(0, 4, 0, 4), Children = { icon, words } };
        message.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        message.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        return message;
    }

    private void ShowNearby()
    {
        if (nearby == null) return;
        shownState = discovery.State;
        nearby.Children.Clear();
        if (!discovery.Games.Any())
        {
            nearby.Children.Add(NearbyMessage());
            return;
        }
        foreach (var game in discovery.Games)
        {
            var evt = LiveEvent.Catalog.FirstOrDefault(e => e.Version == game.Version);
            var players = game.Players < 0 ? "Player count unavailable" : game.Players == 1 ? "1 player" : $"{game.Players} players";
            var reason = game.JoinMismatch(report?.Profile)
                ?? (!CanStart(SessionMode.JoinMatch) ? StartStatus(SessionMode.JoinMatch)
                    : game.Joinable ? null : game.Status == "Round ended" ? "The round has ended." : "The host is starting the server.");
            var body = new StackPanel { Spacing = 4 };
            body.Children.Add(Text($"{game.Name}  ·  {game.Address}", role: TextRole.Strong));
            body.Children.Add(Text($"Fortnite {game.Version}  ·  {evt?.Name ?? "Unknown event"}"));
            body.Children.Add(Text($"{players}  ·  {game.Status}", quiet: true));
            if (reason != null) body.Children.Add(Text(reason, quiet: true));
            var join = Action("Join", (_, _) =>
            {
                discovery.Poll();
                if (!discovery.Games.Contains(game) || IsBusy || session != null ||
                    game.JoinMismatch(report?.Profile) != null ||
                    !CanStart(SessionMode.JoinMatch) || !game.Joinable) { ShowNearby(); return; }
                hostAddress = game.Address;
                StartSession(SessionMode.JoinMatch, game);
            }, primary: reason == null, enabled: reason == null);
            var line = new Grid { ColumnSpacing = 12 };
            line.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
            line.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            Grid.SetColumn(join, 1);
            line.Children.Add(body);
            line.Children.Add(join);
            nearby.Children.Add(line);
        }
    }

    private void RenderPlayHeader()
    {
        if (report?.Profile is not { } build || !ReportIsSelected)
        {
            Heading("Play", "Choose a build in your Library to get started.");
            Page.Children.Add(Action("Open library", (_, _) => Navigation.SelectedItem = LibraryItem));
            return;
        }
        var evt = LiveEvent.Catalog.FirstOrDefault(e => e.Version == build.Identity.Version)
            ?? LiveEvent.Catalog.FirstOrDefault(e => e.Key == build.Event.Key)
            ?? new LiveEvent(build.Identity.Version, "Standard match", "standard", "No live event", "");
        var season = int.Parse(build.Identity.Version.Split('.')[0]);
        var title = Text("Play", role: TextRole.Title);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetHeadingLevel(title,
            Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level1);
        Page.Children.Add(title);
        Border Tile(string heading, string name, string info, Uri? image, UIElement? corner = null)
        {
            var art = new Border { Height = 144, CornerRadius = new CornerRadius(11, 11, 0, 0) };
            art.SizeChanged += (_, size) => art.Height = Math.Max(1, size.NewSize.Width * 9 / 16);
            if (image == null) art.Child = EventPlaceholder(evt);
            else art.Background = new ImageBrush { ImageSource = new BitmapImage(image) { DecodePixelWidth = 960 }, Stretch = Stretch.UniformToFill };
            var overline = Text(heading, quiet: true, role: TextRole.Strong);
            overline.FontSize = 11;
            overline.CharacterSpacing = 90;
            if (!highContrast) overline.Foreground = Paint(201, 188, 255);
            var top = new Grid { Children = { overline } };
            if (corner != null)
            {
                if (corner is FrameworkElement placed) { placed.HorizontalAlignment = HorizontalAlignment.Right; placed.VerticalAlignment = VerticalAlignment.Center; }
                top.Children.Add(corner);
            }
            var details = new StackPanel { Margin = new Thickness(16, 12, 16, 14), Spacing = 3,
                Children = { top, Text(name, role: TextRole.Subtitle), Text(info, quiet: true) } };
            return new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12),
                Background = highContrast ? null : Paint(32, 31, 41), BorderBrush = highContrast ? null : Paint(68, 65, 81),
                Child = new StackPanel { Children = { art, details } } };
        }
        var version = Tile("SELECTED BUILD", build.Identity.DisplayName,
            season switch
            {
                _ when SeasonX => $"Chapter 1  ·  Season X  ·  {build.Identity.BuildLabel}",
                <= 10 => $"Chapter 1  ·  Season {season}  ·  {build.Identity.BuildLabel}",
                <= 18 => $"Chapter 2  ·  Season {season - 10}  ·  {build.Identity.BuildLabel}",
                <= 22 => $"Chapter 3  ·  Season {season - 18}  ·  {build.Identity.BuildLabel}",
                <= 27 => $"Chapter 4  ·  Season {season - 22}  ·  {build.Identity.BuildLabel}",
                _ => build.Identity.BuildLabel
            },
            VersionArt(build.Identity.Version));
        // A build with no event of its own has nothing to rate.
        bool listed = LiveEvent.Catalog.Contains(evt);
        var live = Tile("LIVE EVENT", evt.Name, HasTrigger ? evt.DateLabel : "Standard matches only", EventArt(evt), listed ? StatusBadge(evt.Status) : null);
        var pair = new Grid { ColumnSpacing = 14, Children = { version, live } };
        pair.ColumnDefinitions.Add(new()); pair.ColumnDefinitions.Add(new());
        pair.RowDefinitions.Add(new() { Height = GridLength.Auto });
        pair.RowDefinitions.Add(new() { Height = GridLength.Auto });
        Grid.SetColumn(live, 1);
        pair.SizeChanged += (_, args) =>
        {
            bool narrow = args.NewSize.Width < 610;
            pair.RowSpacing = narrow ? 14 : 0;
            Grid.SetColumnSpan(version, narrow ? 2 : 1);
            Grid.SetColumnSpan(live, narrow ? 2 : 1);
            Grid.SetColumn(live, narrow ? 0 : 1);
            Grid.SetRow(live, narrow ? 1 : 0);
        };
        Page.Children.Add(pair);
    }
}
