using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.UI;

namespace LiveNite;

public sealed partial class MainWindow
{
    private async Task ShowUpdateChangesAsync()
    {
        if (closing || App.Updates.CurrentVersion?.ToString() is not { } current) return;
        try
        {
            if (App.Personal.ChangesSeen is not { } seen || seen == current) return;
            var changes = Changelog.Between(seen, current);
            if (changes.Length == 0 || await ShowChangesAsync(changes)) App.Personal.ChangesSeen = current;
        }
        // The list shows again next time if it could not be marked as seen.
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    private async Task<bool> ShowChangesAsync(IReadOnlyList<Changelog> entries)
    {
        if (closing || entries.Count == 0) return false;
        var list = new StackPanel { Spacing = 22, Margin = new Thickness(0, 0, 16, 4) };
        foreach (var entry in entries)
        {
            if (entries.Count > 1) list.Children.Add(Text($"LiveNite {entry.Version}", role: TextRole.Subtitle));
            if (entry.Events.Length > 0) list.Children.Add(EventPictures(entry.Events));
            foreach (var group in entry.Groups) list.Children.Add(Changes(group));
        }
        var dialog = new ContentDialog
        {
            XamlRoot = Page.XamlRoot, CloseButtonText = "Got it", DefaultButton = ContentDialogButton.Close,
            Content = new StackPanel
            {
                Spacing = 20,
                Children =
                {
                    ChangesBanner(entries[0].Version),
                    new ScrollViewer
                    {
                        // Leaves room for the banner and the button in a small window.
                        MaxHeight = Math.Clamp(Page.XamlRoot.Size.Height - 340, 160, 460),
                        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                        Content = list
                    }
                }
            }
        };
        dialog.Resources["ContentDialogMaxWidth"] = 680.0;
        dialog.Resources["ContentDialogMaxHeight"] = 900.0;
        AutomationProperties.SetName(dialog, "What's new in LiveNite");
        try { await dialog.ShowAsync(); return !closing; }
        // Windows allows one dialog at a time. The changes are still available in Diagnostics.
        catch (System.Runtime.InteropServices.COMException error) { System.Diagnostics.Debug.WriteLine(error.Message); return false; }
    }

    private Border ChangesBanner(string version)
    {
        var heading = Text("What's new", role: TextRole.Title);
        heading.FontSize = 30;
        AutomationProperties.SetHeadingLevel(heading, AutomationHeadingLevel.Level1);
        var label = Text($"LiveNite {version}");
        label.Opacity = .85;
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { heading, label } };
        Grid.SetColumn(words, 1);
        var row = new Grid { ColumnSpacing = 18 };
        row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        row.Children.Add(new Image { Width = 56, Height = 56, Source = new BitmapImage(new Uri("ms-appx:///Assets/LiveNite.png")) });
        row.Children.Add(words);
        return new Border
        {
            CornerRadius = new CornerRadius(12), Padding = new Thickness(22, 18, 22, 18), Child = row, MinWidth = 440,
            Background = highContrast ? null : new LinearGradientBrush
            {
                StartPoint = new(0, 0), EndPoint = new(1, 1),
                GradientStops =
                {
                    new GradientStop { Offset = 0, Color = Color.FromArgb(255, 58, 42, 122) },
                    new GradientStop { Offset = 1, Color = Color.FromArgb(255, 139, 74, 158) }
                }
            }
        };
    }

    private StackPanel EventPictures(string[] keys)
    {
        // Two or three to a row. One picture keeps to half the width so that it does not fill the window.
        int columns = keys.Length % 3 == 0 ? 3 : 2;
        var row = new Grid { ColumnSpacing = 12, RowSpacing = 16 };
        for (int i = 0; i < columns; ++i) row.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        foreach (var entry in keys.Select(key => LiveEvent.Catalog.First(item => item.Key == key)))
        {
            var picture = new Border
            {
                CornerRadius = new CornerRadius(9),
                Background = EventArt(entry) is not { } art ? null : new ImageBrush
                {
                    ImageSource = new BitmapImage(art) { DecodePixelWidth = 480 }, Stretch = Stretch.UniformToFill
                }
            };
            // Every event picture is 16 by 9, so this shape shows all of it.
            picture.SizeChanged += (_, size) => picture.Height = Math.Round(size.NewSize.Width * 9 / 16);
            var name = Text(entry.Name, role: TextRole.Strong);
            name.Margin = new Thickness(0, 8, 0, 0);
            var card = new StackPanel { Children = { picture, name, Text($"Fortnite {entry.Version}", quiet: true) } };
            if (row.Children.Count % columns == 0) row.RowDefinitions.Add(new() { Height = GridLength.Auto });
            Grid.SetColumn(card, row.Children.Count % columns);
            Grid.SetRow(card, row.Children.Count / columns);
            row.Children.Add(card);
        }
        return new StackPanel { Spacing = 12, Children = { ChangesHeading(keys.Length == 1 ? "New working event" : "New working events", "\uE735"), row } };
    }

    private StackPanel Changes(ChangeGroup group)
    {
        var list = new StackPanel { Spacing = 12, Children = { ChangesHeading(group.Title, group.Glyph) } };
        foreach (var change in group.Changes)
        {
            var words = new StackPanel { Spacing = 2, Margin = new Thickness(44, 0, 0, 0) };
            words.Children.Add(Text(change.Title, role: change.Detail.Length > 0 ? TextRole.Strong : TextRole.Body));
            if (change.Detail.Length > 0) words.Children.Add(Text(change.Detail, quiet: true));
            list.Children.Add(words);
        }
        return list;
    }

    private StackPanel ChangesHeading(string title, string glyph)
    {
        var icon = new FontIcon { Glyph = glyph, FontSize = 16 };
        if (!highContrast) icon.Foreground = Paint(184, 173, 255);
        var tile = new Border
        {
            Width = 32, Height = 32, CornerRadius = new CornerRadius(8), Child = icon,
            Background = highContrast ? null : Paint(54, 48, 84)
        };
        var heading = Text(title, role: TextRole.Strong);
        heading.FontSize = 17;
        heading.VerticalAlignment = VerticalAlignment.Center;
        AutomationProperties.SetHeadingLevel(heading, AutomationHeadingLevel.Level2);
        return new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Children = { tile, heading } };
    }
}