using LiveNite.Backend;
using LiveNite.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace LiveNite;

public sealed partial class MainWindow
{
    private MatchPlaylist playlist;
    private int minimumPlayers = 1;
    private MatchRules rules = new();
    private bool confirming;

    private NumberBox Amount(string label, int current, int min, int max, bool enabled, Action<int> update)
    {
        var input = new NumberBox
        {
            Header = label, Minimum = min, Maximum = max, Value = current,
            SmallChange = 1, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline,
            HorizontalAlignment = HorizontalAlignment.Left, IsEnabled = enabled && !IsBusy
        };
        input.ValueChanged += (_, change) =>
        {
            int value = double.IsFinite(change.NewValue)
                ? (int)Math.Round(Math.Clamp(change.NewValue, min, max)) : current;
            if (change.NewValue != value) input.Value = value;
            update(value);
        };
        return input;
    }

    private TextBlock? playlistSummary;
    private TextBlock? eventSummary;

    // Marshmello, Risky Reels and The Device only play in their own playlist. The other playlists are normal matches.
    private string? EventPlaylist => VersionFacts.Playlist;
    private bool HasEventPlaylist => EventPlaylist != null;
    private bool EventBlocked(MatchPlaylist value) => HasEventPlaylist && value != MatchPlaylist.EventTeams;

    private string PlaylistLabel(MatchPlaylist value)
        => value != MatchPlaylist.EventTeams ? value.ToString() : EventPlaylist ?? "50v50";

    private TextBlock PlaylistText(string value = "")
    {
        var text = Text(value, role: TextRole.Subtitle);
        text.FontSize = 28;
        if (!highContrast) text.Foreground = Paint(201, 188, 255);
        return text;
    }

    private void UpdateSetupSummary()
    {
        if (playlistSummary == null || eventSummary == null) return;
        playlistSummary.Text = PlaylistLabel(playlist);
        eventSummary.Text = $"{profile.Event.Name} starts {eventDelayMinutes:0.#} minutes after {(VersionFacts.TimerFromCalendar ? "you start" : "the first player joins")}.";
        eventSummary.Visibility = HasTrigger && scheduleEvent && !EventBlocked(playlist) ? Visibility.Visible : Visibility.Collapsed;
    }

    // Reads the running match, not the choice on the setup card.
    private StackPanel ActivePlaylist(RuntimeSnapshot current)
    {
        if (current.Mode == SessionMode.JoinMatch) return Fact("Playlist", "Chosen by the host");
        var block = new StackPanel { Spacing = 2, Children = { Text("Playlist", quiet: true),
            PlaylistText(PlaylistLabel(current.HostPanel?.Setup?.Playlist ?? playlist)) } };
        if (current.Phase != MatchPhase.Ended)
            block.Children.Add(Text("Locked for this session. To change it, end the session and start again.", quiet: true));
        return block;
    }

    private void RenderMatchSetup()
    {
        var choice = new ComboBox
        {
            Header = "Playlist", ItemsSource = Enum.GetValues<MatchPlaylist>()
                .Where(item => VersionFacts.TeamPlaylist || HasEventPlaylist || item != MatchPlaylist.EventTeams).Select(PlaylistLabel).ToArray(),
            SelectedIndex = (int)playlist, MinWidth = 220, IsEnabled = !IsBusy
        };
        var eventNote = Text("");
        Action? playlistChanged = null;
        void ShowEventNote() => eventNote.Text = EventBlocked(playlist)
            ? $"{profile.Event.Name} won't play in {PlaylistLabel(playlist)}. Choose {EventPlaylist} to watch it."
            : $"{profile.Event.Name} only plays in this playlist. Everyone joins one of two big teams.";
        choice.SelectionChanged += (_, _) =>
        {
            if (choice.SelectedIndex < 0) return;
            playlist = (MatchPlaylist)choice.SelectedIndex;
            ShowEventNote();
            playlistChanged?.Invoke();
            UpdateSetupSummary();
        };
        var items = new List<UIElement>
        {
            Text("These lock once the session starts. To change them later, end the session and start again."),
            choice,
            Amount("Players needed to begin warmup · private matches only", minimumPlayers, 1, 100, true, value => minimumPlayers = value)
        };
        if (HasEventPlaylist)
        {
            ShowEventNote();
            items.Insert(2, eventNote);
        }
        if (HasTrigger)
        {
            var delay = new NumberBox
            {
                Header = VersionFacts.TimerFromCalendar ? "Minutes after you start" : "Minutes after the first player joins",
                Minimum = 1, Maximum = 240, Value = eventDelayMinutes,
                SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline,
                HorizontalAlignment = HorizontalAlignment.Left, IsEnabled = scheduleEvent && !IsBusy && !EventBlocked(playlist)
            };
            delay.ValueChanged += (_, change) =>
            {
                if (!double.IsFinite(change.NewValue)) { delay.Value = eventDelayMinutes; return; }
                if (SaveEventTimer(scheduleEvent, change.NewValue)) UpdateSetupSummary();
                else delay.Value = eventDelayMinutes;
            };
            var schedule = new ToggleSwitch
            {
                Header = $"Start {profile.Event.Name} on a timer",
                IsOn = scheduleEvent, IsEnabled = !IsBusy && !EventBlocked(playlist)
            };
            playlistChanged = () =>
            {
                schedule.IsEnabled = !IsBusy && !EventBlocked(playlist);
                delay.IsEnabled = schedule.IsEnabled && scheduleEvent;
            };
            schedule.Toggled += (_, _) =>
            {
                if (schedule.IsOn == scheduleEvent) return;
                if (!SaveEventTimer(schedule.IsOn, eventDelayMinutes)) { schedule.IsOn = scheduleEvent; return; }
                delay.IsEnabled = scheduleEvent;
                UpdateSetupSummary();
            };
            items.Add(schedule);
            items.Add(delay);
            items.Add(Text(CalendarEvent
                ? "Leave the timer off to start the event yourself. Be in the match before the timer ends to watch it."
                : !VersionFacts.TimerFromCalendar
                ? "Leave the timer off to start the event yourself. Starting it early cancels the timer for that round."
                : "Leave the timer off to start the event yourself. The timer keeps running if you start it early.", quiet: true));
        }
        items.Add(Fact("Playing as", components.Settings.PlayerName));
        items.Add(Action("Change name in Profile", (_, _) => NavigateTo("Profile")));
        Page.Children.Add(Card("Set before you start", items.ToArray()));
        RenderRules(null);
    }

    // Each player chooses their own video, so this is shown to the host and to players who join.
    private void RenderFilm()
    {
        if (!VersionFacts.ShowsFilm) return;
        var film = components.Settings.EventFilm;
        bool found = film != null && File.Exists(film);
        var items = new List<UIElement>
        {
            Text("The film was streamed live by Epic and is not in the game. Choose a video and it plays on the big screen when the film starts."),
            Fact("Video", film == null ? "None. The big screen stays black."
                : found ? Path.GetFileName(film) : $"{Path.GetFileName(film)} was not found. Choose it again.")
        };
        var choose = Action(film == null ? "Choose video" : "Change video", ChooseFilm, enabled: !IsBusy);
        items.Add(film == null ? ActionRow(choose)
            : ActionRow(choose, Action("Remove", (_, _) => SaveFilm(null), enabled: !IsBusy)));
        items.Add(Text("Use an MP4 made with H.264. The screen shows about the first 65 seconds. Only you see your video, so friends choose their own.", quiet: true));
        Page.Children.Add(Card("Big screen film", items.ToArray()));
    }

    private async void ChooseFilm(object sender, RoutedEventArgs e)
    {
        try
        {
            if (await PickVideoAsync() is { } path) SaveFilm(path);
        }
        catch (Exception ex) { ShowNotice("The video could not be chosen", ex.Message, InfoBarSeverity.Warning); }
    }

    private void SaveFilm(string? path)
    {
        try { components.SetEventFilm(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ShowNotice("The video was not saved", ex.Message, InfoBarSeverity.Warning);
        }
        Render();
    }

    private void RenderRules(RuntimeSnapshot? current)
    {
        var panel = current?.HostPanel;
        bool enabled = panel == null || panel is { Ready: true, Pending: false };
        CheckBox Rule(string title, bool value, Action<bool> change)
        {
            var field = new CheckBox { Content = title, IsChecked = value, IsEnabled = enabled && !IsBusy };
            field.Click += (_, _) => change(field.IsChecked == true);
            return field;
        }
        var items = new List<UIElement>
        {
            Text(current == null ? "You can change these now or during the match."
                : "You can change these during the match. Press Apply match rules to use your changes."),
            Amount("Bus countdown · seconds · set before the bus starts", rules.BusSeconds, 1, 120, enabled && panel?.BusResult == null,
                value => rules = rules with { BusSeconds = value }),
            Amount("Starting shield · next spawn", rules.StartingShield, 0, 100, enabled,
                value => rules = rules with { StartingShield = value }),
            Amount("Siphon · health and shield per elimination", rules.Siphon, 0, 200, enabled,
                value => rules = rules with { Siphon = value }),
            Rule("Infinite materials", rules.InfiniteMaterials, value => rules = rules with { InfiniteMaterials = value }),
            Rule("Infinite ammo", rules.InfiniteAmmo, value => rules = rules with { InfiniteAmmo = value })
        };
        if (current == null && VersionFacts.Storm != StormRule.AlwaysAway)
        {
            items.Insert(1, StormSwitch(enabled, _ => { }));
            items.Insert(2, Text(EventClearsStorm
                ? $"Turn it off to keep the whole island open. LiveNite remembers this. The storm also leaves by itself when {profile.Event.Name} starts."
                : "Turn it off to keep the whole island open. LiveNite remembers this.", quiet: true));
        }
        if (current != null)
        {
            var applied = panel!.Setup?.Rules ?? new();
            items.Add(Action("Apply match rules", (_, _) => PressControl(current.SessionId, HostAction.ApplyRules, rules with { NoStorm = applied.NoStorm }),
                primary: true, enabled: enabled));
            items.Add(Text($"Applied · {applied.StartingShield} starting shield · {applied.Siphon} siphon · " +
                $"Materials {(applied.InfiniteMaterials ? "unlimited" : "normal")} · Ammo {(applied.InfiniteAmmo ? "unlimited" : "normal")}", quiet: true));
        }
        Page.Children.Add(Card("Match rules", items.ToArray()));
    }

    private void RenderControls(RuntimeSnapshot current, HostPanelStatus panel)
    {
        bool enabled = panel.Ready && !panel.Pending;

        string phase = panel.GamePhase switch
        {
            1 => "Loading", 2 => "Starting island", 3 => "Battle bus",
            4 => "On the island", 5 => "Round ended", _ => "Connected"
        };
        bool blocked = EventBlocked(panel.Setup?.Playlist ?? playlist);
        var calendar = current.Events.SingleOrDefault(item => item.Key == profile.Event.Key)?.Stage;
        var hint = !panel.Connected ? "Connecting to the match server…"
            : panel.Pending ? "Waiting for the server to confirm the last command…"
            : !panel.Ready ? current.ServerOnly ? "Waiting for a player to join from another PC." : "Waiting for a player to join. Press Play in Fortnite."
            : $"{phase}  ·  Players connected: {panel.Players}";
        Page.Children.Add(Card("Match controls", Text(hint),
            ActionRow(
                Action("Start bus countdown", (_, _) => PressControl(current.SessionId, HostAction.StartBus),
                    primary: true, enabled: enabled && panel.BusResult == null && panel.GamePhase is 0 or 2),
                Action(!HasTrigger ? "No event available" : $"Start {profile.Event.Name}", (_, _) => PressControl(current.SessionId, HostAction.StartEvent),
                    enabled: HasTrigger && !blocked && enabled && panel.EventResult == null)),
            Text(panel.BusResult ?? $"Countdown · {panel.Setup?.Rules?.BusSeconds ?? 10} seconds", quiet: true),
            Text(!HasTrigger ? profile.Event.RuntimeRequirement
                : blocked ? $"{profile.Event.Name} only plays in {EventPlaylist}. To watch it, end the session, choose that playlist and start again."
                : CalendarEvent ? panel.EventResult ?? (calendar == null ? $"Start {profile.Event.Name} after joining the island."
                    : $"{calendar}. Starting it now moves it earlier.")
                : calendar == null || !VersionFacts.TimerFromCalendar ? panel.EventResult ?? calendar ?? $"Start {profile.Event.Name} after joining the island."
                : $"{calendar}. Starting it now keeps this time. {panel.EventResult}".TrimEnd(), quiet: true)));
        if (!panel.Connected) return;

        Button Command(string title, HostAction action, bool available = true)
            => Action(title, (_, _) => PressControl(current.SessionId, action), enabled: enabled && available);
        Page.Children.Add(StormCard(current, panel, enabled));
        RenderRules(current);
        if (panel.Glider != null || panel.Respawn != null)
        {
            var buttons = new List<Button>();
            if (panel.Glider is bool glide)
                buttons.Add(Command(glide ? "Disable redeploy" : "Enable redeploy", HostAction.ToggleGlider));
            if (panel.Respawn is bool respawn)
                buttons.Add(Command(respawn ? "Disable respawn" : "Enable respawn", HostAction.ToggleRespawn));
            Page.Children.Add(Card("Player options", ActionRow(buttons.ToArray())));
        }
        Page.Children.Add(Card("Round management",
            Text("These actions affect everyone in this match.", quiet: true),
            ActionRow(Command("Clear player builds", HostAction.ClearBuilds), Command("Restart match", HostAction.RestartRound))));
    }

    private bool EventClearsStorm => VersionFacts.Storm == StormRule.LeavesWithEvent;

    // The timer and its minutes are kept between sessions.
    private bool SaveEventTimer(bool on, double minutes)
    {
        try { components.SetEventTimer(on, minutes); return true; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ShowNotice("Event timer was not saved", ex.Message, InfoBarSeverity.Warning);
            return false;
        }
    }

    private ToggleSwitch StormSwitch(bool enabled, Action<bool> changed)
    {
        var storm = new ToggleSwitch
        {
            Header = "Storm", IsOn = !components.Settings.NoStorm, IsEnabled = enabled && !IsBusy,
            OnContent = "On", OffContent = "Off · the whole island stays open"
        };
        storm.Toggled += (_, _) =>
        {
            if (storm.IsOn == !components.Settings.NoStorm) return;
            try { components.SetNoStorm(!storm.IsOn); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                ShowNotice("Storm setting was not saved", ex.Message, InfoBarSeverity.Warning);
                storm.IsOn = !components.Settings.NoStorm;
                return;
            }
            changed(storm.IsOn);
        };
        return storm;
    }

    private Border StormCard(RuntimeSnapshot current, HostPanelStatus panel, bool enabled)
    {
        if (VersionFacts.Storm == StormRule.AlwaysAway)
            return Card("Storm", Text($"Off for {profile.Event.Name}. The whole island stays open.", quiet: true));
        if (EventClearsStorm && panel.EventResult != null)
            return Card("Storm", Text($"The storm left when {profile.Event.Name} started, so the whole island is open.", quiet: true));

        var applied = panel.Setup?.Rules ?? new();
        var storm = StormSwitch(enabled, on => PressControl(current.SessionId, HostAction.ApplyRules, applied with { NoStorm = !on }));
        var items = new List<UIElement> { storm };
        if (applied.NoStorm)
            items.Add(Text("LiveNite remembers this for your next matches.", quiet: true));
        else
        {
            items.Add(Text("These work once the bus has left.", quiet: true));
            foreach (var (title, action, help) in new[]
            {
                ("Start storm now", HostAction.StartZone, "Starts the first circle straight away."),
                ("Pause or resume", HostAction.PauseZone, "Stops the storm where it is, or lets it carry on."),
                ("Skip to next circle", HostAction.SkipZone, "Moves on to the next circle without waiting."),
                ("Shrink now", HostAction.StartShrink, "Starts shrinking the storm without waiting."),
                ("Finish shrinking", HostAction.SkipShrink, "Shrinks the storm to the circle at once.")
            })
            {
                var button = Action(title, (_, _) => PressControl(current.SessionId, action), enabled: enabled);
                button.Width = 170;
                var words = Text(help, quiet: true);
                words.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetColumn(words, 1);
                var row = new Grid { ColumnSpacing = 14, Children = { button, words } };
                row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
                items.Add(row);
            }
        }
        if (EventClearsStorm)
            items.Add(Text($"The storm leaves by itself when {profile.Event.Name} starts.", quiet: true));
        return Card("Storm", items.ToArray());
    }

    private async Task<bool> ConfirmRoundAction(HostAction action)
    {
        if (confirming) return false;
        confirming = true;
        try
        {
            bool restart = action == HostAction.RestartRound;
            var dialog = new ContentDialog
            {
                XamlRoot = root.XamlRoot, RequestedTheme = root.ActualTheme,
                Title = restart ? "Restart this match?" : "Clear all player builds?",
                Content = restart
                    ? "This ends the round for everyone and reloads the island. Players may need to rejoin." + (!VersionFacts.TimerFromCalendar ? " The event timer resets." : " Scheduled event times stay the same.")
                    : "All player-built structures on the island will be removed. This cannot be undone.",
                PrimaryButtonText = restart ? "Restart match" : "Clear builds",
                CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Close
            };
            return await dialog.ShowAsync() == ContentDialogResult.Primary;
        }
        finally { confirming = false; }
    }
}
