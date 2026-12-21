using System.Text.Json;

namespace LiveNite.Core;

public sealed class LibraryStore(string applicationDirectory)
{
    private readonly string basePath = Path.GetFullPath(applicationDirectory);

    public string CatalogPath => Path.Combine(basePath, "Data", "library.json");

    public async Task<IReadOnlyList<string>> LoadAsync(CancellationToken token = default)
    {
        try
        {
            await using var stream = new FileStream(CatalogPath, FileMode.Open, FileAccess.Read,
                FileShare.Read | FileShare.Delete, 4096, FileOptions.Asynchronous);
            var paths = await JsonSerializer.DeserializeAsync<string[]>(stream, cancellationToken: token)
                ?? throw new JsonException("The library file is empty.");
            return paths.Select(path => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path, basePath)))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException)
        {
            throw new InvalidDataException(
                "The saved library is damaged. Import a build to start a new one. The damaged file will be kept.", ex);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return [];
        }
    }

    public Task<IReadOnlyList<string>> RememberAsync(string root, CancellationToken token = default)
        => SaveAsync(root, add: true, token);

    public Task<IReadOnlyList<string>> ForgetAsync(string root, CancellationToken token = default)
        => SaveAsync(root, add: false, token);

    private async Task<IReadOnlyList<string>> SaveAsync(string root, bool add, CancellationToken token)
    {
        var source = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        var dataDirectory = Path.GetDirectoryName(CatalogPath)!;
        Directory.CreateDirectory(dataDirectory);
        using var catalogLock = await AcquireLockAsync(Path.Combine(dataDirectory, "library.lock"), token);
        IReadOnlyList<string> saved;
        try
        {
            saved = await LoadAsync(token);
        }
        catch (InvalidDataException)
        {
            File.Move(CatalogPath, Path.Combine(dataDirectory, $"library-damaged-{Guid.NewGuid():N}.json"));
            saved = [];
        }

        var paths = saved
            .Where(path => !path.Equals(source, StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (add)
        {
            paths.Insert(0, source);
        }

        var temporaryPath = Path.Combine(dataDirectory, $"library-{Guid.NewGuid():N}.tmp");
        try
        {
            await using (var stream = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write,
                FileShare.None, 4096, FileOptions.Asynchronous))
            {
                await JsonSerializer.SerializeAsync(stream, paths.Select(PortablePath),
                    new JsonSerializerOptions { WriteIndented = true }, token);
                await stream.FlushAsync(token);
            }

            token.ThrowIfCancellationRequested();
            File.Move(temporaryPath, CatalogPath, overwrite: true);
            return paths;
        }
        finally
        {
            File.Delete(temporaryPath);
        }
    }

    // Builds live wherever the user keeps them. Only one inside the app folder moves along with it.
    private string PortablePath(string path)
    {
        var relative = Path.GetRelativePath(basePath, path);
        return Path.IsPathRooted(relative) || relative == ".." || relative.StartsWith(@"..\") || relative.StartsWith("../")
            ? path : relative;
    }

    private static async Task<FileStream> AcquireLockAsync(string path, CancellationToken token)
    {
        for (int attempt = 0; ; attempt++)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                return new FileStream(path, FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
            }
            catch (IOException) when (attempt < 20)
            {
                await Task.Delay(75, token);
            }
        }
    }
}
