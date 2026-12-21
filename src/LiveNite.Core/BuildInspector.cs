using System.Buffers;
using System.Diagnostics;
using System.Security.Cryptography;

namespace LiveNite.Core;

public enum FileCheckState
{
    SizeMatched,
    HashMatched,
    Missing,
    SizeMismatch,
    HashMismatch,
    Unreadable,
    CachedMatch
}

public sealed record FileCheck(CatalogFile Expected, FileCheckState State, string Detail);

public sealed record ScanProgress(string FilePath, long BytesRead, long TotalBytes)
{
    public double Percent => 100d * BytesRead / TotalBytes;
}

public sealed record BuildReport(
    string Root,
    BuildProfile? Profile,
    IReadOnlyList<FileCheck> Files,
    DateTimeOffset CheckedAt,
    string? Error = null)
{
    public bool PendingCatalog { get; init; }
    public string? LibraryVersion { get; init; }
    public bool LayoutMatched => Profile is not null
        && Files.All(file => file.State is FileCheckState.SizeMatched or FileCheckState.HashMatched or FileCheckState.CachedMatch);

    public bool CatalogVerified => LayoutMatched
        && Files.All(file => file.State is FileCheckState.HashMatched or FileCheckState.CachedMatch);
}

public sealed class BuildInspector(params BuildProfile[] profiles)
{
    public string? CacheDirectory { get; init; }
    public RecordedCatalog? Recorded { get; init; }

    public Task<BuildReport> ImportAsync(string root, IProgress<ScanProgress>? progress = null,
        CancellationToken cancellationToken = default)
        => InspectCoreAsync(root, false, progress, cancellationToken, true);

    public Task<BuildReport> InspectAsync(
        string root,
        bool verifyArchives = false,
        IProgress<ScanProgress>? progress = null,
        CancellationToken cancellationToken = default)
        => InspectCoreAsync(root, verifyArchives, progress, cancellationToken, false);

    // Only session startup may reuse archive hashes. Explicit verification
    // always reads every byte and refreshes the index.
    public Task<BuildReport> CheckForLaunchAsync(string root, IProgress<ScanProgress>? progress = null,
        CancellationToken cancellationToken = default)
        => InspectCoreAsync(root, true, progress, cancellationToken, false, allowReuse: true);

    private Task<BuildReport> InspectCoreAsync(string root, bool verifyArchives, IProgress<ScanProgress>? progress,
        CancellationToken cancellationToken, bool importing, bool allowReuse = false)
    {
        return Task.Run(async () =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            string source;
            try
            {
                source = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException)
            {
                return new BuildReport(root, null, [], DateTimeOffset.Now, ex.Message);
            }

            var cache = CacheDirectory != null && (verifyArchives || importing)
                ? new ArchiveCache(CacheDirectory, source, allowReuse) : null;
            var clientChecks = new Dictionary<CatalogFile, FileCheck>();
            foreach (var profile in profiles)
            {
                var client = profile.Files.Single(file => file.Path == profile.ClientPath);
                if (!clientChecks.TryGetValue(client, out var check))
                {
                    check = await CheckFileAsync(source, client, true, null, cancellationToken);
                    clientChecks.Add(client, check);
                }

                if (check.State == FileCheckState.HashMatched)
                {
                    return await InspectCatalogAsync(
                        source, profile, check, verifyArchives, progress, cancellationToken, cache);
                }
            }

            if (Recorded != null)
            {
                try
                {
                    var local = await Recorded.ResolveAsync(source, importing, progress, cancellationToken, cache);
                    if (local != null)
                    {
                        var check = await CheckFileAsync(source, local.Files[0], true, null, cancellationToken);
                        return await InspectCatalogAsync(source, local, check, verifyArchives, progress, cancellationToken, cache);
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException
                    or System.Text.Json.JsonException or BadImageFormatException)
                {
                    return new BuildReport(source, null, [], DateTimeOffset.Now, $"Could not check the game build. {ex.Message}");
                }
            }

            string error = clientChecks.Values.Any(file => file.State == FileCheckState.Unreadable)
                ? "The game client could not be read. See the file check below."
                : "Unrecognized Fortnite client. Select the folder containing Engine and FortniteGame.";
            return new BuildReport(source, null, clientChecks.Values.ToArray(), DateTimeOffset.Now, error);
        }, cancellationToken);
    }

    private static async Task<BuildReport> InspectCatalogAsync(
        string root,
        BuildProfile profile,
        FileCheck client,
        bool verifyArchives,
        IProgress<ScanProgress>? progress,
        CancellationToken cancellationToken, ArchiveCache? cache)
    {
        var entries = profile.Files.Where(file => file.Path != profile.ClientPath).ToArray();
        var archives = await ScanAsync(root, entries, verifyArchives, progress, cancellationToken, cache);
        return new BuildReport(root, profile, [client, .. archives], DateTimeOffset.Now);
    }

    internal static async Task<FileCheck[]> ScanAsync(string root, CatalogFile[] entries, bool hash,
        IProgress<ScanProgress>? progress, CancellationToken token, ArchiveCache? cache, bool importing = false)
    {
        var checks = new FileCheck[entries.Length];
        long total = entries.Sum(entry => entry.Bytes);
        long completed = 0;
        long last = 0;
        var gate = new object();
        var options = new ParallelOptions
        {
            CancellationToken = token,
            MaxDegreeOfParallelism = hash ? Math.Clamp(Environment.ProcessorCount / 2, 1, 4) : 1
        };
        // Work on independent files, keeping catalog order stable even if a
        // smaller archive completes first. Report progress across all readers.
        await Parallel.ForEachAsync(Enumerable.Range(0, entries.Length), options, async (i, ct) =>
        {
            var entry = entries[i];
            long prior = 0;
            void Update(long read)
            {
                lock (gate)
                {
                    completed += read - prior;
                    prior = read;
                    if (completed == total || Stopwatch.GetElapsedTime(last).TotalMilliseconds >= 110)
                    {
                        progress!.Report(new(entry.Path, completed, total));
                        last = Stopwatch.GetTimestamp();
                    }
                }
            }
            checks[i] = await CheckFileAsync(root, entry, hash, progress == null ? null : Update, ct, cache, importing);
        });
        token.ThrowIfCancellationRequested();
        if (hash) cache?.Save();
        return checks;
    }

    private static async Task<FileCheck> CheckFileAsync(
        string root,
        CatalogFile expected,
        bool hash,
        Action<long>? progress,
        CancellationToken cancellationToken, ArchiveCache? cache = null, bool importing = false)
    {
        var path = Path.Combine(root, expected.Path);
        try
        {
            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1,
                FileOptions.Asynchronous | FileOptions.SequentialScan);

            if (stream.Length != expected.Bytes)
            {
                return new(expected, FileCheckState.SizeMismatch, $"Found {stream.Length:N0} bytes. Expected {expected.Bytes:N0}.");
            }

            if (!hash)
            {
                return new(expected, FileCheckState.SizeMatched, $"{expected.Bytes:N0} bytes");
            }

            var stamp = cache == null ? null : ArchiveCache.Stamp(stream, expected.Path);
            if (!importing && stamp != null && cache!.Contains(stamp, expected.Sha256))
            {
                cache.Remember(stamp, expected.Sha256);
                progress?.Invoke(expected.Bytes);
                return new(expected, FileCheckState.CachedMatch, "Unchanged since SHA-256 verification");
            }

            using var sha256 = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = ArrayPool<byte>.Shared.Rent(1024 * 1024);
            long processed = 0;
            long lastUpdate = Stopwatch.GetTimestamp();
            progress?.Invoke(0);
            try
            {
                int count;
                while ((count = await stream.ReadAsync(buffer.AsMemory(), cancellationToken)) != 0)
                {
                    sha256.AppendData(buffer.AsSpan(0, count));
                    processed += count;
                    if (progress is not null && Stopwatch.GetElapsedTime(lastUpdate).TotalMilliseconds >= 100)
                    {
                        progress(processed);
                        lastUpdate = Stopwatch.GetTimestamp();
                    }
                }
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }

            progress?.Invoke(processed);
            var digest = Convert.ToHexStringLower(sha256.GetHashAndReset());
            if (importing) expected = expected with { Sha256 = digest };
            if (!digest.Equals(expected.Sha256, StringComparison.OrdinalIgnoreCase))
                return new(expected, FileCheckState.HashMismatch, digest);

            if (stamp != null) cache!.Remember(stamp, expected.Sha256);
            return new(expected, FileCheckState.HashMatched, digest);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return new(expected, FileCheckState.Missing, "File missing");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return new(expected, FileCheckState.Unreadable, ex.Message);
        }
    }
}
