using System.Collections.Concurrent;
using System.Net.Http;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace LiveNite;

// Item pictures come from fortnite-api.com the first time they are shown and are kept in the data folder,
// so LiveNite itself stays small and each picture is downloaded only once.
public sealed partial class MainWindow
{
    private static readonly HttpClient Pictures = CreatePictureClient();
    private static readonly ConcurrentDictionary<string, Task<string?>> PictureLoads = new(StringComparer.OrdinalIgnoreCase);

    private static HttpClient CreatePictureClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("LiveNite");
        return client;
    }

    // "cosmetics/br/cid_089_athena_commando_m_retrogrey" or "banners/StandardBanner22".
    private static string? PictureOf(string? item, bool banner = false)
    {
        if (item is not { Length: > 0 }) return null;
        var id = item[(item.IndexOf(':') + 1)..].ToLowerInvariant();
        if (id.Length == 0 || id.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '_' or '-'))) return null;
        return banner ? $"banners/{id}" : $"cosmetics/br/{id}";
    }

    // A missing picture or no internet leaves the tile's icon in place; it is tried again next time LiveNite opens.
    private static Task<string?> LoadPicture(string picture) => PictureLoads.GetOrAdd(picture, async key =>
    {
        var file = Path.Combine(App.Home, "Data", "Pictures", key.Replace('/', '_') + ".png");
        if (File.Exists(file)) return file;
        try
        {
            var bytes = await Pictures.GetByteArrayAsync($"https://fortnite-api.com/images/{key}/smallicon.png");
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            var temporary = file + ".part";
            await File.WriteAllBytesAsync(temporary, bytes);
            File.Move(temporary, file, overwrite: true);
            return file;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    });

    private FrameworkElement TileIcon(string glyph, string? picture)
    {
        var icon = new FontIcon { Glyph = glyph, FontSize = 20 };
        if (!highContrast) icon.Foreground = Paint(201, 188, 255);
        var box = new Grid { Width = 52, Height = 52, VerticalAlignment = VerticalAlignment.Center, Children = { icon } };
        if (picture is null) return box;
        var image = new Microsoft.UI.Xaml.Controls.Image { Stretch = Microsoft.UI.Xaml.Media.Stretch.UniformToFill };
        var frame = new Border { CornerRadius = new CornerRadius(8), Child = image, Visibility = Visibility.Collapsed };
        box.Children.Add(frame);
        _ = ShowPicture();
        return box;

        async Task ShowPicture()
        {
            if (await LoadPicture(picture) is not { } file) return;
            image.ImageOpened += (_, _) => { frame.Visibility = Visibility.Visible; icon.Visibility = Visibility.Collapsed; };
            image.Source = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage(new Uri(file));
        }
    }
}
