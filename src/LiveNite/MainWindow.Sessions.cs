using LiveNite.Backend;
using LiveNite.Backend.Fortnite45;
using LiveNite.Backend.PrivateServer;
using LiveNite.Core;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace LiveNite;

// Event data, LAN and session pages. Session state shown here is always read back from the runtime.
public sealed partial class MainWindow
{
    private readonly LocalSessionHost host;
    private readonly RuntimeComponentStore components;
    private bool scheduleEvent => components.Settings.EventTimer;
    private double eventDelayMinutes => components.Settings.EventTimerMinutes;
    private string hostAddress = "";
    private readonly DispatcherQueueTimer statusTimer;
    private TextBlock? matchClock;
    private RuntimeSnapshot? session;
    private bool polling;
    private double triggerDelaySeconds;
    private GeodeSequence? eventData;
    private string? eventDataRoot;

    private void RenderRocketTimeline()
    {
        if (eventData is not { } data || eventDataRoot != selectedFolder)
        {
            Page.Children.Add(Card("Original event data",
                Text("Read the rocket launch timeline directly from your imported build."),
                Action("Read event data", ReadEventData)));
            return;
        }

        Page.Children.Add(Card("Original event data",
            Fact("World", data.World),
            Fact("Sequence", data.SequenceActor),
            Fact("Sequence length", SequenceTime(data.Playback.End, data)),
            Fact("Sound sections", data.AudioSections.Count.ToString()),
            Fact("Particle tracks", data.ParticleTracks.ToString()),
            Fact("Calendar flags", string.Join(", ", data.CalendarFlags.Select(flag => flag.Split('_')[^1])))));

        var timeline = data.Keys.Select(key => Fact(SequenceTime(key.Tick, data), key.Name)).ToArray();
        Page.Children.Add(Card("Sequence timeline",
            [Text("Positions within the original sequence. They are not match times.", quiet: true), .. timeline]));
    }

    private static string SequenceTime(int tick, GeodeSequence data)
        => TimeSpan.FromSeconds((double)tick / data.TicksPerSecond).ToString(@"m\:ss\.fff");

    private async void ReadEventData(object sender, Microsoft.UI.Xaml.RoutedEventArgs args)
    {
        if (selectedFolder is not { } root)
        {
            return;
        }

        await RunAsync("Reading the original event data", async (token) =>
        {
            var data = await Task.Run(() => GeodeSequence.Read(root), token);
            eventData = data;
            eventDataRoot = root;
        }, canCancel: false);
    }

    private void RenderLan()
    {
        Heading("Multiplayer", "Private matches on LAN and Radmin VPN");
        if (session is { Mode: SessionMode.JoinMatch } joined)
        {
            Page.Children.Add(Card("Joined match", Fact("Status", joined.Detail ?? PhaseLabel(joined.Phase)),
                Action("Manage session", (_, _) => NavigateTo("Sessions"))));
            return;
        }

        if (session is { Mode: SessionMode.PrivateMatch } current)
        {
            Page.Children.Add(Card(current.ServerOnly ? "Server only" : "Private match",
                Text(current.Phase is MatchPhase.Starting or MatchPhase.Ended
                    ? "This match is not accepting players."
                    : "The runtime is ready for players using the same verified build."),
                ActivePlaylist(current),
                Fact("Match", PhaseLabel(current.Phase)),
                Fact("Address for other players", LanAddresses()),
                Text("For Radmin, share the Radmin VPN address. Friends can choose Join in Multiplayer or enter the address manually. "
                    + "Use different player names. Once both players are in Fortnite, use Friends to invite them to your party. Lobby invites are experimental.", quiet: true),
                Fact("Build catalog", current.Build.CatalogSha256),
                Action("Manage session", (_, _) => NavigateTo("Sessions"))));
            return;
        }

        bool available = session is null && CanStart(SessionMode.PrivateMatch);
        Page.Children.Add(Card("Host a private match",
            session is not null ? Text("End the current session before hosting a private match.")
                : StartProblem(SessionMode.PrivateMatch),
            Text($"Playlist: {PlaylistLabel(session?.HostPanel?.Setup?.Playlist ?? playlist)}" + (session is null ? ". Change it in Play before you host." : ""), role: TextRole.Strong),
            Text("Hosting shares your player name and match status on LAN and connected Radmin networks.", quiet: true),
            ActionRow(
                Action("Host private match", (_, _) => StartSession(SessionMode.PrivateMatch), primary: true, enabled: available),
                Action("Run server only", (_, _) => StartSession(SessionMode.PrivateMatch, serverOnly: true), enabled: available)),
            Text("Run server only hosts without opening Fortnite on this PC, so you can join from another one. Both PCs need LiveNite and the same Fortnite build.", quiet: true)));

        if (session is null)
        {
            BrowseLan();
            var address = new TextBox
            {
                Header = "Host's IPv4 address",
                PlaceholderText = "192.168.1.20",
                Text = hostAddress,
                IsEnabled = !IsBusy
            };
            address.TextChanged += (_, _) => hostAddress = address.Text.Trim();
            Page.Children.Add(Card("Join by IP", StartProblem(SessionMode.JoinMatch), address,
                Text("Use a different player name from the host. You can change yours in Profile. Join the same build, then check Friends in Fortnite for party invites.", quiet: true),
                Action("Join match", (_, _) => StartSession(SessionMode.JoinMatch), enabled: CanStart(SessionMode.JoinMatch))));
            RenderFilm();
        }
    }

    private static string LanAddresses()
    {
        var addresses = LanInterface.Active().Select(n => (n.Radmin ? "Radmin VPN  ·  " : "LAN  ·  ") + n.Local);
        return string.Join("\n", addresses.DefaultIfEmpty("No active LAN or Radmin connection"));
    }
    private void RenderSessions()
    {
        RenderPlayHeader();
        if (session is not { } current)
        {
            playlistSummary = PlaylistText();
            eventSummary = Text("", quiet: true);
            UpdateSetupSummary();
            Page.Children.Add(Card("Start a match",
                new StackPanel { Spacing = 2, Children = { Text("Playlist", quiet: true), playlistSummary, eventSummary } },
                StartProblem(SessionMode.Standalone),
                ActionRow(
                    Action("Play alone", (_, _) => StartSession(SessionMode.Standalone),
                        primary: true, enabled: CanStart(SessionMode.Standalone)),
                    Action("Host private match", (_, _) => StartSession(SessionMode.PrivateMatch),
                        enabled: CanStart(SessionMode.PrivateMatch)),
                    Action("Run server only", (_, _) => StartSession(SessionMode.PrivateMatch, serverOnly: true),
                        enabled: CanStart(SessionMode.PrivateMatch))),
                Text("Run server only hosts without opening Fortnite on this PC, so you can join from another one.", quiet: true)));
            RenderMatchSetup();
            RenderFilm();
            return;
        }

        matchClock = Text(ClockLabel(current));
        matchClock.Visibility = current.MatchId is null ? Visibility.Collapsed : Visibility.Visible;
        Page.Children.Add(Card(current.Mode switch
            {
                SessionMode.PrivateMatch => current.ServerOnly ? "Server only" : "Private match",
                SessionMode.JoinMatch => "Joined match",
                _ => "Playing alone"
            },
            ActivePlaylist(current),
            Fact("Status", current.HostPanel is { Ready: true } && !current.ServerOnly ? "Connected to the match server" : current.Detail ?? PhaseLabel(current.Phase)),
            Fact("Build", $"{current.Build.Identity.DisplayName} · {current.Build.Identity.BuildLabel}"),
            Fact("Match", current.HostPanel is { Ready: true } ? "Player connected" : PhaseLabel(current.Phase)),
            current.ServerOnly ? Fact("Address for other players", LanAddresses()) : new StackPanel { Visibility = Visibility.Collapsed },
            matchClock,
            ActionRow(
                Action("Refresh", RefreshSession),
                Action("End session", EndSession))));
        if (current.Mode != SessionMode.JoinMatch && current.Phase != MatchPhase.Ended && current.HostPanel is { } panel)
        {
            RenderControls(current, panel);
            return;
        }

        if (!HasTrigger) return;
        var state = current.Events.SingleOrDefault(item => item.Key == profile.Event.Key);
        if (state is null)
        {
            Page.Children.Add(Card(profile.Event.Name, Text(current.Mode == SessionMode.JoinMatch
                ? "The host chooses when this event starts." : "This event is not scheduled for this session.")));
            return;
        }

        if (state.Controls == EventControls.None)
        {
            Page.Children.Add(Card(profile.Event.Name, Fact("Status", state.Stage ?? state.Phase.ToString()),
                Text(profile.Event.RuntimeRequirement, quiet: true)));
            return;
        }

        bool inMatch = current.Phase == MatchPhase.InProgress;
        bool canTrigger = inMatch && state.Phase == EventPhase.Ready && state.Controls.HasFlag(EventControls.Trigger);
        bool canReset = inMatch && state.Phase is EventPhase.Completed or EventPhase.Failed
            && state.Controls.HasFlag(EventControls.Reset);
        var delay = new NumberBox
        {
            Header = "Start delay in seconds",
            Minimum = 0,
            Maximum = 3600,
            Value = triggerDelaySeconds,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline,
            HorizontalAlignment = Microsoft.UI.Xaml.HorizontalAlignment.Left,
            IsEnabled = canTrigger && !IsBusy
        };
        delay.ValueChanged += (_, change) => triggerDelaySeconds = double.IsFinite(change.NewValue) ? change.NewValue : 0;
        Page.Children.Add(Card(profile.Event.Name,
            Fact("Status", state.Stage is null ? state.Phase.ToString() : $"{state.Phase} · {state.Stage}"),
            delay,
            ActionRow(
                Action("Trigger event", (_, _) => ControlEvent(EventAction.Trigger), primary: true, enabled: canTrigger),
                Action("Reset event", (_, _) => ControlEvent(EventAction.Reset), enabled: canReset))));
    }

    private bool CanStart(SessionMode mode) => ReportIsSelected
        && components.Missing(mode).Count == 0
        && host.Assess(report!) is { Readiness: BuildReadiness.Ready } inspection
        && inspection.Runtimes.Count(runtime => runtime.Modes.Contains(mode)) == 1;

    // Only takes up space when something is stopping a match from starting.
    private TextBlock StartProblem(SessionMode mode)
    {
        var text = Text(StartStatus(mode));
        if (CanStart(mode)) text.Visibility = Visibility.Collapsed;
        return text;
    }

    private string StartStatus(SessionMode mode)
    {
        if (!ReportIsSelected)
        {
            return "Select a playable Fortnite build in Library first.";
        }

        return host.Assess(report!).Readiness switch
        {
            BuildReadiness.Ready when CanStart(mode) =>
                "Ready to start.",
            BuildReadiness.Ready when components.Missing(mode) is { Count: > 0 } missing =>
                $"LiveNite is missing its {string.Join(" and ", missing.Select(RuntimeComponentStore.Label))}. Check Windows Security protection history before reinstalling.",
            BuildReadiness.Ready => "The configured game runtime does not support this session type.",
            BuildReadiness.RuntimeUnavailable =>
                "Your build is recognised, but no compatible game runtime is configured, so a match cannot start.",
            _ => "The selected build is incomplete or changed. See Diagnostics."
        };
    }

    private async void StartSession(SessionMode mode, LanGame? target = null, bool serverOnly = false)
    {
        if (selectedFolder is not { } root)
        {
            return;
        }

        await RunAsync("Checking the client and changed game files", async (token) =>
        {
            if (report is { PendingCatalog: true } pending) await CompleteCatalog(pending, token);
            if (target?.JoinMismatch(report?.Profile) is string mismatch)
                throw new InvalidDataException(mismatch);
            var setup = mode == SessionMode.JoinMatch ? null
                : new MatchSetup(playlist, mode == SessionMode.Standalone ? 1 : minimumPlayers, rules with { NoStorm = components.Settings.NoStorm });
            var options = new SessionOptions(components.Settings.PlayerName, hostAddress,
                HasTrigger && scheduleEvent && setup != null && !EventBlocked(setup.Playlist) ? TimeSpan.FromMinutes(eventDelayMinutes) : null, setup)
                { ServerOnly = serverOnly, HostPlaylist = target?.Playlist };
            session = await host.StartAsync(new StartSessionRequest(root, mode, Options: options), VerificationProgress(token), token);
            statusTimer.Start();
            ShowNotice("Session started", PhaseLabel(session.Phase), InfoBarSeverity.Success);
        });
        if (session is not null && !closing)
        {
            NavigateTo("Sessions");
        }
    }

    private async void RefreshSession(object sender, Microsoft.UI.Xaml.RoutedEventArgs args)
        => await RunAsync("Reading the session", async (token) =>
        {
            session = await host.StatusAsync(token);
            if (session is not null)
            {
                statusTimer.Start();
            }
        }, canCancel: false);

    private async void EndSession(object sender, Microsoft.UI.Xaml.RoutedEventArgs args)
    {
        if (session is not { } current)
        {
            return;
        }

        await RunAsync("Ending the session", async (token) =>
        {
            statusTimer.Stop();
            await host.StopAsync(current.SessionId, token);
            session = null;
            ShowNotice("Session ended", "The game runtime has closed.", InfoBarSeverity.Informational);
        }, canCancel: false);
    }

    private async void PressControl(Guid sessionId, HostAction action, MatchRules? settings = null)
    {
        if (action is HostAction.RestartRound or HostAction.ClearBuilds)
        {
            try
            {
                if (!await ConfirmRoundAction(action) || session?.SessionId != sessionId) return;
            }
            catch (Exception ex)
            {
                if (!closing) ShowNotice("Confirmation unavailable", ex.Message, InfoBarSeverity.Warning);
                return;
            }
        }
        var title = action switch
        {
            HostAction.StartBus => "Bus countdown",
            HostAction.StartEvent => profile.Event.Name,
            HostAction.RestartRound => "Restart match",
            HostAction.ClearBuilds => "Clear player builds",
            HostAction.ApplyRules => "Match rules",
            HostAction.ToggleGlider or HostAction.ToggleRespawn => "Player options",
            _ => "Storm"
        };
        await RunAsync("Sending command to the match server", async token =>
        {
            string result = await host.PressHostControlAsync(sessionId, action, token, settings);
            session = await host.StatusAsync(token);
            ShowNotice(title, result, InfoBarSeverity.Informational);
        }, canCancel: false);
    }

    private async void ControlEvent(EventAction action)
    {
        if (session is not { } current)
        {
            return;
        }

        await RunAsync(action == EventAction.Trigger ? "Triggering the event" : "Resetting the event", async (token) =>
        {
            TimeSpan? at = null;
            if (action == EventAction.Trigger && triggerDelaySeconds > 0)
            {
                var latest = await host.StatusAsync(token) ?? current;
                at = latest.MatchTime + TimeSpan.FromSeconds(triggerDelaySeconds);
            }

            var request = new EventRequest(current.SessionId, Guid.NewGuid(), profile.Event.Key!, action, at);
            try
            {
                await host.ApplyEventAsync(request, token);
            }
            catch (IOException)
            {
                // The runtime deduplicates by operation ID, so a lost reply is safe to ask for again.
                await host.ApplyEventAsync(request, token);
            }

            session = await host.StatusAsync(token);
            ShowNotice(action == EventAction.Trigger ? "Event accepted" : "Event reset",
                "The runtime accepted the command.", InfoBarSeverity.Success);
        }, canCancel: false);
    }

    private Task announcement = Task.CompletedTask;

    private async void PollSession(DispatcherQueueTimer sender, object args)
    {
        if (session is not { } previous || IsBusy || polling || closing)
        {
            return;
        }

        polling = true;
        try
        {
            var latest = await host.StatusAsync();
            if (closing || IsBusy || session?.SessionId != previous.SessionId)
            {
                return;
            }

            if (latest is { Mode: SessionMode.PrivateMatch } && announcement.IsCompleted)
            {
                var player = components.Settings.PlayerName;
                announcement = Task.Run(() => LanDiscovery.Advertise(latest, player));
            }
            session = latest;
            UpdateTaskbar();
            RefreshLocker();
            if (latest is null || latest.Phase != previous.Phase || latest.MatchId != previous.MatchId
                || latest.Detail != previous.Detail || latest.HostPanel != previous.HostPanel || !latest.Events.SequenceEqual(previous.Events))
            {
                if ((Navigation.SelectedItem as NavigationViewItem)?.Tag is "Sessions" or "Lan")
                {
                    Render();
                }
            }
            else if (matchClock is not null)
            {
                matchClock.Text = ClockLabel(latest);
            }
        }
        catch (Exception ex)
        {
            // Adapters are external code and can fail in any way. Keep the session so it can be refreshed or ended.
            if (!closing && session?.SessionId == previous.SessionId)
            {
                statusTimer.Stop();
                session = previous with { Loading = false };
                UpdateTaskbar();
                ShowNotice("Session status unavailable", ex.Message, InfoBarSeverity.Warning);
            }
        }
        finally
        {
            polling = false;
        }
    }

    private async void CloseAsync(Microsoft.UI.Windowing.AppWindow sender, Microsoft.UI.Windowing.AppWindowClosingEventArgs args)
    {
        if (closing)
        {
            return;
        }

        // Hold the window open until the runtime has shut down, but never indefinitely.
        args.Cancel = true;
        closing = true;
        UpdateTaskbar();
        SavePlacement();
        StopBrowsing();
        statusTimer.Stop();
        operation?.Cancel();
        try
        {
            await host.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
        }
        catch (Exception ex)
        {
            App.RecordFailure(ex);
        }

        Close();
    }

    private static string ClockLabel(RuntimeSnapshot snapshot) => $"Match time  {snapshot.MatchTime:hh\\:mm\\:ss}";

    private static string PhaseLabel(MatchPhase phase) => phase switch
    {
        MatchPhase.Starting => "Starting",
        MatchPhase.Waiting => "Waiting for the match to begin",
        MatchPhase.InProgress => "In progress",
        _ => "Ended"
    };

    private StackPanel Fact(string label, string value)
        => new() { Spacing = 2, Children = { Text(label, quiet: true), Text(value) } };
}
