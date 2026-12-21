using System.Text.RegularExpressions;
using LiveNite.Backend.PrivateServer;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace LiveNite;

// The player's name, their quest setting and a read-only view of the locker LiveNite carries between versions.
public sealed partial class MainWindow
{
    private LockerStore Lockers => new(components.DataDirectory);
    private DateTime lockerShown;

    private void RenderProfile()
    {
        Heading("Profile", "Your name, settings and locker, used in every version you play.");

        var player = new TextBox
        {
            Text = components.Settings.PlayerName,
            MaxLength = 16,
            MaxWidth = 360,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            IsEnabled = !IsBusy && session is null
        };
        AutomationProperties.SetName(player, "Player name");
        player.LostFocus += (_, _) => SavePlayerName(player.Text);
        player.KeyDown += (_, key) =>
        {
            if (key.Key != Windows.System.VirtualKey.Enter) return;
            key.Handled = true;
            SavePlayerName(player.Text);
        };
        var nameBox = new Grid { Children = { player } };
        nameBox.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star), MaxWidth = 360 });
        Page.Children.Add(Card("Player name", nameBox,
            Text(session is null ? "Up to 16 letters and numbers. Friends need a different name from yours to join the same match."
                : "End your session to change your name.", quiet: true)));

        var hideQuests = new ToggleSwitch
        {
            IsOn = components.Settings.HideQuestObjects,
            IsEnabled = !IsBusy
        };
        AutomationProperties.SetName(hideQuests, "Hide quest objects");
        hideQuests.Toggled += (_, _) =>
        {
            if (hideQuests.IsOn == components.Settings.HideQuestObjects) return;
            try { components.SetHideQuestObjects(hideQuests.IsOn); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                hideQuests.IsOn = components.Settings.HideQuestObjects;
                ShowNotice("Quest setting was not saved", ex.Message, InfoBarSeverity.Warning);
            }
        };
        Page.Children.Add(Card("Hide quest objects", hideQuests,
            Text("Marks season quests as done, so the things you find or use for them should not appear. Each player chooses this for themselves. Changes apply the next time you start or join a match.", quiet: true)));

        lockerShown = File.GetLastWriteTimeUtc(Lockers.FilePath);
        var locker = Lockers.Load();
        if (locker is null || locker.Slots.Count == 0)
        {
            Page.Children.Add(Card("Locker",
                Text("Nothing saved yet", role: TextRole.Strong),
                Text("Pick your skin and other items in Fortnite's own locker. LiveNite saves them, shows them here and equips them in every version you play.", quiet: true)));
            Page.Children.Add(GameSettingsCard());
            return;
        }

        string Equipped(string slot, string none = "None") => locker[slot] is { Length: > 0 } item ? ItemName(item) : none;
        string? First(string slot, int count) => Enumerable.Range(0, count).Select(index => locker[slot + index]).FirstOrDefault(item => item is { Length: > 0 });
        string Row(string slot, int count)
        {
            var names = Enumerable.Range(0, count).Select(index => locker[slot + index]).OfType<string>()
                .Where(item => item.Length > 0).Select(ItemName).Distinct().ToArray();
            return names.Length == 0 ? "None" : string.Join(", ", names);
        }
        Page.Children.Add(Card("Locker",
            Text("Change these in Fortnite's own locker. If a version doesn't have an item, LiveNite keeps it saved for the versions that do.", quiet: true),
            LockerTiles(
                ("", "Outfit", Equipped("Character", "Default"), PictureOf(locker["Character"])),
                ("", "Back bling", Equipped("Backpack"), PictureOf(locker["Backpack"])),
                ("", "Pickaxe", Equipped("Pickaxe", "Default"), PictureOf(locker["Pickaxe"])),
                ("", "Glider", Equipped("Glider", "Default"), PictureOf(locker["Glider"])),
                ("", "Contrail", Equipped("SkyDiveContrail"), PictureOf(locker["SkyDiveContrail"])),
                ("", "Music", Equipped("MusicPack", "Default"), PictureOf(locker["MusicPack"])),
                ("", "Loading screen", Equipped("LoadingScreen"), PictureOf(locker["LoadingScreen"])),
                ("", "Emotes", Row("Dance", Locker.Emotes), PictureOf(First("Dance", Locker.Emotes))),
                ("", "Wraps", Row("ItemWrap", Locker.Wraps), PictureOf(First("ItemWrap", Locker.Wraps))),
                ("", "Banner", Equipped(Locker.BannerIcon, "Default"), PictureOf(locker[Locker.BannerIcon], banner: true)))));
        Page.Children.Add(GameSettingsCard());
    }

    // One set of game settings for every version, starting from Fortnite's standard values.
    private Border GameSettingsCard()
    {
        var values = new Dictionary<string, double>(components.Settings.Game);
        var keys = new Dictionary<string, string>(components.Settings.Keys);
        var resets = new List<Action>();
        Button? restore = null;
        void Refresh()
        {
            if (restore is not null)
                restore.IsEnabled = !IsDefault(values, GameSettings.DefaultValues()) || !IsDefault(keys, GameSettings.DefaultKeys());
        }
        void Store()
        {
            try { components.SetGame(new(values)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                ShowNotice("Game settings were not saved", ex.Message, InfoBarSeverity.Warning);
            }
            Refresh();
        }
        void StoreKeys()
        {
            try { components.SetKeys(new(keys)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                ShowNotice("Key bindings were not saved", ex.Message, InfoBarSeverity.Warning);
            }
            Refresh();
        }

        var groups = new StackPanel { Spacing = 18 };
        foreach (var group in GameSettings.Catalog.GroupBy(setting => setting.Group))
        {
            var rows = new StackPanel { Spacing = 8 };
            rows.Children.Add(Text(group.Key, role: TextRole.Strong));
            foreach (var setting in group)
            {
                FrameworkElement control;
                var reset = ResetButton(setting.Label);
                void Mark() => reset.IsEnabled = values.GetValueOrDefault(setting.Key, setting.Default) != setting.Default;
                if (setting.Kind == GameSettingKind.Toggle)
                {
                    var choice = new ToggleSwitch
                    {
                        IsOn = values.GetValueOrDefault(setting.Key, setting.Default) != 0,
                        MinWidth = 0, Width = 150, OnContent = "On", OffContent = "Off"
                    };
                    choice.Toggled += (_, _) =>
                    {
                        values[setting.Key] = choice.IsOn ? 1 : 0;
                        Store();
                        Mark();
                    };
                    resets.Add(() => choice.IsOn = setting.Default != 0);
                    control = choice;
                }
                else
                {
                    bool percent = setting.Kind == GameSettingKind.Percent;
                    var number = new NumberBox
                    {
                        Width = 150, Minimum = setting.Min, Maximum = setting.Max,
                        SmallChange = percent ? 1 : 0.001, LargeChange = percent ? 10 : 0.01,
                        SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact,
                        ValidationMode = NumberBoxValidationMode.InvalidInputOverwritten,
                        Value = GameSettings.ToPage(setting, values.GetValueOrDefault(setting.Key, setting.Default))
                    };
                    number.ValueChanged += (_, args) =>
                    {
                        // An emptied box goes back to the last value rather than leaving the setting blank.
                        if (double.IsNaN(args.NewValue))
                        {
                            number.Value = GameSettings.ToPage(setting, values.GetValueOrDefault(setting.Key, setting.Default));
                            return;
                        }
                        values[setting.Key] = GameSettings.ToFile(setting, Math.Clamp(args.NewValue, setting.Min, setting.Max));
                        Store();
                        Mark();
                    };
                    resets.Add(() => number.Value = GameSettings.ToPage(setting, setting.Default));
                    control = number;
                }
                var undo = resets[^1];
                reset.Click += (_, _) => undo();
                Mark();
                AutomationProperties.SetName(control, setting.Label);
                rows.Children.Add(SettingRow(setting.Label + (setting.Kind == GameSettingKind.Percent ? " (%)" : ""), control, reset));
            }
            groups.Children.Add(rows);
        }

        foreach (var group in GameSettings.Keys.GroupBy(key => key.Group))
        {
            var rows = new StackPanel { Spacing = 8 };
            rows.Children.Add(Text(group.Key, role: TextRole.Strong));
            foreach (var key in group)
            {
                var reset = ResetButton(key.Label);
                void Mark() => reset.IsEnabled = keys.GetValueOrDefault(key.Id, key.Default) != key.Default;
                var (button, set) = KeyButton(key.Label, keys.GetValueOrDefault(key.Id, key.Default), chosen =>
                {
                    if (chosen == key.Default.Split(',')[0]) keys[key.Id] = key.Default;
                    else
                    {
                        // Keep the second key, such as the arrow keys for movement.
                        var second = keys.GetValueOrDefault(key.Id, key.Default).Split(',').Skip(1).FirstOrDefault();
                        keys[key.Id] = second is null || second == chosen ? chosen : chosen + "," + second;
                    }
                    StoreKeys();
                    Mark();
                });
                void Undo() => set(key.Default.Split(',')[0]);
                resets.Add(Undo);
                reset.Click += (_, _) => Undo();
                Mark();
                rows.Children.Add(SettingRow(key.Label, button, reset));
            }
            groups.Children.Add(rows);
        }

        restore = Action("Restore default settings", async (_, _) =>
        {
            var dialog = new ContentDialog
            {
                XamlRoot = Page.XamlRoot,
                Title = "Restore default settings?",
                Content = "Every setting and key goes back to Fortnite's standard value. This applies the next time you start Fortnite.",
                PrimaryButtonText = "Restore", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Close
            };
            if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
            foreach (var undo in resets) undo();
        });
        restore.HorizontalAlignment = HorizontalAlignment.Left;
        Refresh();
        return Card("Game settings",
            Text("Used in every version. LiveNite applies them each time you start Fortnite, so changes you make inside the game last until you close it. " +
                "To change a key, click it and press the new key, mouse button or scroll wheel. The arrow next to a setting puts back Fortnite's standard value. " +
                "Versions without a setting skip it.", quiet: true),
            groups, restore);
    }

    private static Button ResetButton(string label)
    {
        var reset = new Button
        {
            Content = new FontIcon { Glyph = "\uE72C", FontSize = 14 },
            Padding = new Thickness(8), VerticalAlignment = VerticalAlignment.Center,
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), BorderThickness = new Thickness(0)
        };
        AutomationProperties.SetName(reset, $"Reset {label} to standard");
        ToolTipService.SetToolTip(reset, "Reset to Fortnite's standard value");
        return reset;
    }

    private Grid SettingRow(string text, FrameworkElement control, Button reset)
    {
        var label = Text(text);
        label.VerticalAlignment = VerticalAlignment.Center;
        control.HorizontalAlignment = HorizontalAlignment.Right;
        Grid.SetColumn(reset, 1);
        Grid.SetColumn(control, 2);
        var row = new Grid { ColumnSpacing = 8, Children = { label, reset, control } };
        row.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        return row;
    }

    private static bool IsDefault<T>(Dictionary<string, T> current, Dictionary<string, T> defaults) =>
        defaults.All(pair => current.TryGetValue(pair.Key, out var value) && EqualityComparer<T>.Default.Equals(value, pair.Value));

    // Click, then press a key, mouse button or scroll. Esc cancels. The returned action sets a key from outside.
    private (Button Button, Action<string> Set) KeyButton(string label, string stored, Action<string> changed)
    {
        string current = stored.Split(',')[0];
        bool listening = false;
        var button = new Button { Width = 150, HorizontalContentAlignment = HorizontalAlignment.Center };
        AutomationProperties.SetName(button, label + " key");
        ToolTipService.SetToolTip(button, "Click, then press a key, mouse button or scroll wheel. Esc cancels.");
        void Show() => button.Content = listening ? "Press a key…" : KeyLabel(current);
        void Finish(string? key)
        {
            listening = false;
            if (key is not null)
            {
                current = key;
                changed(key);
            }
            Show();
        }
        Show();
        button.Click += (_, _) =>
        {
            if (listening) Finish("LeftMouseButton");
            else { listening = true; Show(); }
        };
        button.LostFocus += (_, _) => { if (listening) Finish(null); };
        button.PreviewKeyDown += (_, args) =>
        {
            if (!listening) return;
            args.Handled = true;
            if (args.Key == Windows.System.VirtualKey.Escape) Finish(null);
            else if (KeyName(args.Key) is { } name) Finish(name);
        };
        button.AddHandler(UIElement.PointerPressedEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler((_, args) =>
        {
            if (!listening) return;
            var point = args.GetCurrentPoint(button).Properties;
            string? name = point.IsRightButtonPressed ? "RightMouseButton" : point.IsMiddleButtonPressed ? "MiddleMouseButton"
                : point.IsXButton1Pressed ? "ThumbMouseButton" : point.IsXButton2Pressed ? "ThumbMouseButton2" : null;
            if (name is null) return;
            args.Handled = true;
            Finish(name);
        }), handledEventsToo: true);
        button.PointerWheelChanged += (_, args) =>
        {
            if (!listening) return;
            args.Handled = true;
            Finish(args.GetCurrentPoint(button).Properties.MouseWheelDelta > 0 ? "MouseScrollUp" : "MouseScrollDown");
        };
        return (button, key => Finish(key));
    }
    private static readonly string[] Digits = ["Zero", "One", "Two", "Three", "Four", "Five", "Six", "Seven", "Eight", "Nine"];

    // Windows key codes to the names Fortnite saves.
    private static string? KeyName(Windows.System.VirtualKey key)
    {
        int code = (int)key;
        if (code is >= 'A' and <= 'Z') return ((char)code).ToString();
        if (code is >= '0' and <= '9') return Digits[code - '0'];
        if (code is >= 0x60 and <= 0x69) return "NumPad" + Digits[code - 0x60];
        if (code is >= 0x70 and <= 0x7B) return "F" + (code - 0x6F);
        return code switch
        {
            0x20 => "SpaceBar", 0x0D => "Enter", 0x09 => "Tab", 0x08 => "BackSpace", 0x14 => "CapsLock",
            0x10 or 0xA0 => "LeftShift", 0xA1 => "RightShift", 0x11 or 0xA2 => "LeftControl", 0xA3 => "RightControl",
            0x12 or 0xA4 => "LeftAlt", 0xA5 => "RightAlt",
            0x26 => "Up", 0x28 => "Down", 0x25 => "Left", 0x27 => "Right",
            0x2D => "Insert", 0x2E => "Delete", 0x24 => "Home", 0x23 => "End", 0x21 => "PageUp", 0x22 => "PageDown",
            0x6A => "Multiply", 0x6B => "Add", 0x6D => "Subtract", 0x6E => "Decimal", 0x6F => "Divide", 0x90 => "NumLock",
            0xBA => "Semicolon", 0xBB => "Equals", 0xBC => "Comma", 0xBD => "Hyphen", 0xBE => "Period", 0xBF => "Slash",
            0xC0 => "Tilde", 0xDB => "LeftBracket", 0xDC => "Backslash", 0xDD => "RightBracket", 0xDE => "Apostrophe",
            _ => null
        };
    }

    private static string KeyLabel(string name)
    {
        int digit = Array.IndexOf(Digits, name);
        if (digit >= 0) return digit.ToString();
        if (name.StartsWith("NumPad") && Array.IndexOf(Digits, name[6..]) is var pad and >= 0) return "Num " + pad;
        return name switch
        {
            "LeftMouseButton" => "Left click", "RightMouseButton" => "Right click", "MiddleMouseButton" => "Middle click",
            "ThumbMouseButton" => "Mouse 4", "ThumbMouseButton2" => "Mouse 5",
            "MouseScrollUp" => "Scroll up", "MouseScrollDown" => "Scroll down", "SpaceBar" => "Space",
            "Equals" => "=", "Hyphen" => "-", "Comma" => ",", "Period" => ".", "Slash" => "/", "Semicolon" => ";",
            "Tilde" => "`", "LeftBracket" => "[", "RightBracket" => "]", "Backslash" => "\\", "Apostrophe" => "'",
            _ => Regex.Replace(name, "(?<=[a-z])(?=[A-Z])", " ")
        };
    }

    private void SavePlayerName(string name)
    {
        if (name == components.Settings.PlayerName) return;
        try
        {
            components.SetPlayerName(name);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ShowNotice("Player name was not saved", ex.Message, InfoBarSeverity.Warning);
        }
    }

    // Show in-game changes while the page is open, without redrawing it when nothing changed.
    private void RefreshLocker()
    {
        if ((Navigation.SelectedItem as NavigationViewItem)?.Tag is "Profile"
            && File.GetLastWriteTimeUtc(Lockers.FilePath) != lockerShown) Render();
    }

    private Grid LockerTiles(params (string Glyph, string Label, string Value, string? Picture)[] items)
    {
        var grid = new Grid { ColumnSpacing = 10, RowSpacing = 10 };
        foreach (var (glyph, label, value, picture) in items)
        {
            var icon = TileIcon(glyph, picture);            var name = Text(value, role: TextRole.Strong);
            var words = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center, Children = { Text(label, quiet: true), name } };
            Grid.SetColumn(words, 1);
            var row = new Grid { ColumnSpacing = 14, Children = { icon, words } };
            row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
            var tile = new Border
            {
                CornerRadius = new CornerRadius(10), Padding = new Thickness(16, 12, 16, 12), BorderThickness = new Thickness(1),
                BorderBrush = highContrast ? null : Paint(66, 63, 78), Background = highContrast ? null : Paint(41, 39, 51), Child = row
            };
            AutomationProperties.SetName(tile, $"{label}: {value}");
            grid.Children.Add(tile);
        }

        int shown = 0;
        void Arrange(double width)
        {
            int columns = width < 460 ? 1 : width < 760 ? 2 : 3;
            if (columns == shown) return;
            shown = columns;
            grid.ColumnDefinitions.Clear();
            grid.RowDefinitions.Clear();
            for (int column = 0; column < columns; column++)
                grid.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
            for (int row = 0; row * columns < items.Length; row++)
                grid.RowDefinitions.Add(new() { Height = GridLength.Auto });
            for (int index = 0; index < items.Length; index++)
            {
                var tile = (FrameworkElement)grid.Children[index];
                Grid.SetColumn(tile, index % columns);
                Grid.SetRow(tile, index / columns);
            }
        }
        Arrange(900);
        grid.SizeChanged += (_, args) => Arrange(args.NewSize.Width);
        return grid;
    }

    // Saved items only carry Fortnite's internal names, such as CID_035_Athena_Commando_M_Medieval.
    private static string ItemName(string item)
    {
        var id = item[(item.IndexOf(':') + 1)..];
        var words = id.Split('_', StringSplitOptions.RemoveEmptyEntries)
            .Where(word => !word.All(char.IsAsciiDigit) && word.Length > 1 && word.ToUpperInvariant() is not ("CID" or "BID" or "EID" or "LSID"
                or "ID" or "ATHENA" or "COMMANDO" or "PICKAXE" or "GLIDER" or "WRAP" or "MUSICPACK" or "TRAILS"))
            .Select(word => Regex.Replace(word, "(?<=[a-z])(?=[A-Z0-9])|(?<=[A-Z])(?=[A-Z][a-z])", " "));
        var name = string.Join(' ', words);
        return name.Length == 0 ? id.Replace('_', ' ') : char.ToUpperInvariant(name[0]) + name[1..];
    }
}
