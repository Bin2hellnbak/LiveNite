using System.Runtime.InteropServices;
using LiveNite.Backend.PrivateServer;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;

namespace LiveNite;

// Lets someone send a match log when they need help, without hunting for a hidden folder.
public sealed partial class MainWindow
{
    private SessionLogs Logs => new(components.DataDirectory);

    private void RenderLogs()
    {
        bool any = Logs.Latest is not null;
        if (Logs.LastReport() is { } last)
            Page.Children.Add(Card("Last match", [Text(last.Title, quiet: true), .. last.Lines.Select(ReportRow)]));
        Page.Children.Add(Card("Logs",
            Text(any ? "If a match goes wrong, copy its log and send it to whoever is helping you."
                : "Nothing here yet. LiveNite saves a log each time you start a match."),
            ActionRow(
                Action("Copy latest log", CopyLog, enabled: any),
                Action("Open logs folder", OpenLogs, enabled: any)),
            Text("The copy hides player names, IP addresses and your Windows name. Files in the folder are the originals. LiveNite keeps the last 10 matches.", quiet: true)));
    }

    private Grid ReportRow(ReportLine line)
    {
        var (glyph, name, red, green, blue) = line.Level switch
        {
            ReportLevel.Good => ("\uE73E", "Worked", (byte)76, (byte)201, (byte)120),
            ReportLevel.Problem => ("\uE7BA", "Problem", (byte)240, (byte)138, (byte)72),
            _ => ("\uE946", "Note", (byte)150, (byte)149, (byte)164)
        };
        var icon = new FontIcon { Glyph = glyph, FontSize = 15, Margin = new Thickness(0, 2, 0, 0), VerticalAlignment = VerticalAlignment.Top };
        if (!highContrast) icon.Foreground = Paint(red, green, blue);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(icon, name);
        var text = Text(line.Text);
        Grid.SetColumn(text, 1);
        return new Grid
        {
            ColumnSpacing = 11,
            ColumnDefinitions = { new ColumnDefinition { Width = GridLength.Auto }, new ColumnDefinition() },
            Children = { icon, text }
        };
    }

    private async void CopyLog(object sender, RoutedEventArgs args)
        => await RunAsync("Copying the latest log", async _ =>
        {
            var name = components.Settings.PlayerName;
            if (await Task.Run(() => Logs.Share(name)) is not { } path) return;
            try
            {
                var data = new DataPackage { RequestedOperation = DataPackageOperation.Copy };
                data.SetStorageItems([await StorageFile.GetFileFromPathAsync(path)]);
                Clipboard.SetContent(data);
                Clipboard.Flush();
                ShowNotice("Log copied", "Paste it into a chat or a folder.", InfoBarSeverity.Success);
            }
            catch (COMException ex)
            {
                ShowNotice("Clipboard unavailable", ex.Message, InfoBarSeverity.Warning);
            }
        }, canCancel: false);

    private void OpenLogs(object sender, RoutedEventArgs args)
    {
        if (Logs.Latest is not { } path) return;
        try { System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{path}\""); }
        catch (Exception ex) { ShowNotice("Could not open the folder", ex.Message, InfoBarSeverity.Error); }
    }
}
