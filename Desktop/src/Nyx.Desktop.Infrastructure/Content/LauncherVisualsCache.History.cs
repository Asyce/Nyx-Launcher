using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Nyx.Desktop.Infrastructure.Content;

public sealed record LauncherBackgroundChoice(string GameId, string Id, string Label, string Date, long Size, bool HasPoster = false);

public sealed partial class LauncherVisualsCache
{
    public static readonly Uri BackgroundCatalogUri = new("https://assets.pengo.gg/launcher-backgrounds-v1.json");
    public static readonly Uri PublisherBackgroundCatalogUri = new("https://assets.pengo.gg/launcher-backgrounds-publishers-v1.json");
    private static bool UsesPublisherCatalog(string gameId) => gameId is "wuwa" or "ae";
    private const int MaximumCatalogBytes = 512 * 1024;
    private readonly SemaphoreSlim historyChanges = new(1, 1);
    private string CatalogPath(string gameId) => Path.Combine(root, UsesPublisherCatalog(gameId) ? "backgrounds-publishers-v1.json" : "backgrounds-v1.json");

    public async Task<IReadOnlyList<LauncherBackgroundChoice>> GetBackgroundChoicesAsync(
        string gameId, CancellationToken cancellationToken = default)
    {
        EnterOperation();
        try
        {
            if (!Games.Contains(gameId)) return [];
            IReadOnlyList<HistoryEntry> entries;
            try
            {
                var catalogUri = UsesPublisherCatalog(gameId) ? PublisherBackgroundCatalogUri : BackgroundCatalogUri;
                using var response = await http.GetAsync(catalogUri, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
                RejectRedirect(response, catalogUri);
                response.EnsureSuccessStatusCode();
                if (response.Content.Headers.ContentType?.MediaType != "application/json"
                    || response.Content.Headers.ContentLength > MaximumCatalogBytes)
                    throw new InvalidDataException("Invalid background catalog response.");
                await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
                using var memory = new MemoryStream();
                await CopyBoundedAsync(stream, memory, MaximumCatalogBytes, cancellationToken);
                var bytes = memory.ToArray();
                entries = ParseHistory(bytes, gameId);
                await historyChanges.WaitAsync(cancellationToken);
                try
                {
                    // Upgrade previously downloaded pins before replacing the only catalog that describes them.
                    foreach (var old in ReadSavedHistory(gameId))
                    {
                        var video = ArchiveAssetPath(old.Choice.GameId, old.Asset);
                        var descriptor = DescriptorPath(old.Choice.GameId, old.Choice.Id);
                        if (!File.Exists(descriptor) && File.Exists(video) && IsRegularFile(video) && new FileInfo(video).Length == old.Asset.Size)
                            SaveDescriptor(old);
                    }
                    cancellationToken.ThrowIfCancellationRequested();
                    WriteHistoryFile(CatalogPath(gameId), bytes);
                }
                finally { historyChanges.Release(); }
            }
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested && IsExpectedFailure(exception))
            {
                LastFailure = "The background catalog is offline; showing saved choices.";
                entries = ReadSavedHistory(gameId);
            }
            return entries.Where(entry => entry.Choice.GameId == gameId)
                .OrderByDescending(entry => entry.Choice.Date, StringComparer.Ordinal).Select(entry => entry.Choice).ToArray();
        }
        finally { ReleaseOperation(); }
    }

    public async Task<LauncherVisualSelection> DownloadBackgroundAsync(string gameId, string id,
        IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        EnterOperation();
        try
        {
            await historyChanges.WaitAsync(cancellationToken);
            try
            {
                var entry = ReadSavedHistory(gameId).SingleOrDefault(entry => entry.Choice.GameId == gameId && entry.Choice.Id == id)
                    ?? throw new InvalidDataException("That background is not in the verified catalog.");
                var file = await AcquireAsync(Path.Combine(gameId, "archive"), entry.Asset, cancellationToken,
                    new DownloadProgress(value => progress?.Report(value * 0.95)));
                var files = new List<string> { file.Path };
                if (entry.Poster is { } poster)
                    files.Add((await AcquireAsync(Path.Combine(gameId, "archive"), poster, cancellationToken)).Path);
                cancellationToken.ThrowIfCancellationRequested();
                SaveDescriptor(entry);
                progress?.Report(1);
                return new(gameId, id, "video", null, files);
            }
            finally { historyChanges.Release(); }
        }
        finally { ReleaseOperation(); }
    }

    public async Task<string?> GetBackgroundPosterAsync(string gameId, string id, CancellationToken cancellationToken = default)
    {
        if (!Games.Contains(gameId) || !IsLowerHash(id)) return null;
        EnterOperation();
        try
        {
            await historyChanges.WaitAsync(cancellationToken);
            try
            {
                if (FindPinnedEntry(gameId, id)?.Poster is not { } poster) return null;
                return (await AcquireAsync(Path.Combine(gameId, "archive"), poster, cancellationToken)).Path;
            }
            finally { historyChanges.Release(); }
        }
        finally { ReleaseOperation(); }
    }

    public LauncherVisualSelection? TryLoadBackground(string gameId, string? id)
    {
        if (!Games.Contains(gameId) || !IsLowerHash(id)) return null;
        try
        {
            var entry = FindPinnedEntry(gameId, id!);
            if (entry is null) return null;
            var file = ArchiveAssetPath(gameId, entry.Asset);
            if (!VerifyHistoryFile(file, entry.Asset)) return null;
            var files = new List<string> { file };
            if (entry.Poster is { } poster)
            {
                var posterFile = ArchiveAssetPath(gameId, poster);
                if (!VerifyHistoryFile(posterFile, poster)) return null;
                files.Add(posterFile);
            }
            return new(gameId, id!, "video", null, files);
        }
        catch (Exception exception) when (IsExpectedFailure(exception)) { return null; }
    }

    // Explicit user action only. Current art, custom images and the saved pin are outside this cleanup.
    public int RemoveUnusedBackgrounds(string gameId, string? pinnedId)
    {
        if (!Games.Contains(gameId)) return 0;
        if (!historyChanges.Wait(0)) throw new IOException("A background download or catalog update is in progress.");
        try { return RemoveUnusedBackgroundFiles(gameId, pinnedId); }
        finally { historyChanges.Release(); }
    }

    private int RemoveUnusedBackgroundFiles(string gameId, string? pinnedId)
    {
        var directory = Path.Combine(GameRoot(gameId), "archive");
        EnsureSafeCachePath(directory);
        if (!Directory.Exists(directory)) return 0;
        var removed = 0;
        var savedPin = pinnedId is not null && IsLowerHash(pinnedId) ? FindPinnedEntry(gameId, pinnedId) : null;
        if (pinnedId is not null && savedPin is null) return 0;
        foreach (var file in Directory.EnumerateFiles(directory, "*.mp4", SearchOption.TopDirectoryOnly))
        {
            if (Path.GetFileNameWithoutExtension(file) == pinnedId || !IsLowerHash(Path.GetFileNameWithoutExtension(file))) continue;
            try { EnsureSafeCachePath(file); File.Delete(file); removed++; }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }
        }
        var postersToKeep = new HashSet<string>(StringComparer.Ordinal);
        if (savedPin?.Poster is { } savedPoster) postersToKeep.Add(savedPoster.Sha256);
        foreach (var video in Directory.EnumerateFiles(directory, "*.mp4"))
        {
            var id = Path.GetFileNameWithoutExtension(video);
            if (!IsLowerHash(id)) continue;
            var retained = FindPinnedEntry(gameId, id);
            if (retained is null) return removed;
            if (retained.Poster is { } poster) postersToKeep.Add(poster.Sha256);
        }
        foreach (var descriptor in Directory.EnumerateFiles(directory, "*.json"))
        {
            var id = Path.GetFileNameWithoutExtension(descriptor);
            if (!IsLowerHash(id) || id == pinnedId || File.Exists(Path.Combine(directory, id + ".mp4"))) continue;
            try { EnsureSafeCachePath(descriptor); File.Delete(descriptor); }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }
        }
        foreach (var file in Directory.EnumerateFiles(directory, "*.webp", SearchOption.TopDirectoryOnly))
        {
            var hash = Path.GetFileNameWithoutExtension(file);
            if (!IsLowerHash(hash) || postersToKeep.Contains(hash)) continue;
            try { EnsureSafeCachePath(file); File.Delete(file); }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }
        }
        return removed;
    }

    private string DescriptorPath(string gameId, string id) => Path.Combine(GameRoot(gameId), "archive", id + ".json");

    private string ArchiveAssetPath(string gameId, Asset asset)
    {
        var file = Path.Combine(GameRoot(gameId), "archive", asset.Sha256 + asset.Extension);
        EnsureSafeCachePath(file);
        return file;
    }

    private void SaveDescriptor(HistoryEntry entry) => WriteHistoryFile(DescriptorPath(entry.Choice.GameId, entry.Choice.Id),
        JsonSerializer.SerializeToUtf8Bytes(new HistoryDto { Schema = 1, Revision = entry.CatalogRevision, Entries = [entry.Metadata] }, ManifestJson));

    private void WriteHistoryFile(string target, byte[] bytes)
    {
        EnsureSafeCachePath(target);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        var temporary = target + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            EnsureSafeCachePath(temporary);
            File.WriteAllBytes(temporary, bytes);
            EnsureSafeCachePath(target);
            File.Move(temporary, target, overwrite: true);
        }
        finally { try { EnsureSafeCachePath(temporary); File.Delete(temporary); } catch (IOException) { } }
    }

    private HistoryEntry? FindPinnedEntry(string gameId, string id)
    {
        var descriptor = ReadHistoryFile(DescriptorPath(gameId, id), MaximumStateBytes, gameId);
        if (descriptor.Count == 1 && descriptor[0].Choice.GameId == gameId && descriptor[0].Choice.Id == id) return descriptor[0];
        return ReadSavedHistory(gameId).SingleOrDefault(entry => entry.Choice.GameId == gameId && entry.Choice.Id == id);
    }

    private IReadOnlyList<HistoryEntry> ReadSavedHistory(string gameId) => ReadHistoryFile(CatalogPath(gameId), MaximumCatalogBytes, gameId);

    private IReadOnlyList<HistoryEntry> ReadHistoryFile(string file, int maximum, string gameId)
    {
        try
        {
            EnsureSafeCachePath(file);
            if (!IsRegularFile(file) || new FileInfo(file).Length > maximum) return [];
            return ParseHistory(File.ReadAllBytes(file), gameId);
        }
        catch (Exception exception) when (IsExpectedFailure(exception)) { return []; }
    }

    private static IReadOnlyList<HistoryEntry> ParseHistory(byte[] bytes, string gameId)
    {
        var dto = JsonSerializer.Deserialize<HistoryDto>(bytes, ManifestJson);
        if (dto?.Schema != 1 || !IsLowerHash(dto.Revision) || dto.Entries is not { Count: <= 512 } entries)
            throw new InvalidDataException("Invalid background catalog.");
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<HistoryEntry>();
        foreach (var entry in entries)
        {
            if (entry is null) throw new InvalidDataException("Invalid background catalog entry.");
            var asset = ParseAsset(entry.Asset);
            var poster = entry.Poster is null ? null : ParseAsset(entry.Poster);
            if (poster is not null && poster.MediaType != "image/webp") throw new InvalidDataException("Invalid background still image.");
            if (entry.Game is null || !Games.Contains(entry.Game) || UsesPublisherCatalog(entry.Game) != UsesPublisherCatalog(gameId) || !IsLowerHash(entry.Id)
                || asset.Sha256 != entry.Id || asset.MediaType != "video/mp4" || !seen.Add(entry.Game + "/" + entry.Id)
                || !DateOnly.TryParseExact(entry.Date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)
                || entry.Label != "Official animation · " + entry.Date
                || entry.Source is not { } source || !IsLowerHash(source.Sha256)
                || source.Md5 is null || !Regex.IsMatch(source.Md5, "\\A[a-f0-9]{32}\\z", RegexOptions.CultureInvariant)
                || !ValidHistorySource(entry, source))
                throw new InvalidDataException("Invalid background catalog entry.");
            result.Add(new(new(entry.Game, entry.Id!, entry.Label!, entry.Date!, asset.Size + (poster?.Size ?? 0), poster is not null),
                asset, poster, entry, dto.Revision!));
        }
        return result;
    }

    private static bool ValidHistorySource(HistoryEntryDto entry, HistorySourceDto source)
    {
        if (entry.Game == "wuwa")
            return source.Sha256 == entry.Id && source.BackgroundId is { } id && IsAsciiToken(id, 8, 80)
                && TryParseWuwaVideo(source.Url, out _);
        if (entry.Game == "ae")
            return source.Sha256 == entry.Id && ParseEndfieldAssetUrl(source.Url, ".mp4") is { } uri
                && source.Url == $"https://{EndfieldAssetHost}{uri.AbsolutePath}"
                && Regex.IsMatch(uri.AbsolutePath[EndfieldAssetPathPrefix.Length..],
                    @"\A[a-f0-9]{2}/[a-f0-9]{2}/[a-f0-9]{32}\.mp4\z", RegexOptions.CultureInvariant);
        return ParseHoyoVideo(source.Url) is { } video
            && video.Url.AbsolutePath.Split('/')[^1].Split('_')[0] == source.Md5
            && video.Url.AbsolutePath.Contains("/" + entry.Date!.Replace('-', '/') + "/", StringComparison.Ordinal);
    }

    private sealed record HistoryEntry(LauncherBackgroundChoice Choice, Asset Asset, Asset? Poster, HistoryEntryDto Metadata, string CatalogRevision);
    private sealed class DownloadProgress(Action<double> report) : IProgress<double>
    {
        public void Report(double value) => report(value);
    }
    private sealed class HistoryDto { public int Schema { get; set; } public string? Revision { get; set; } public List<HistoryEntryDto>? Entries { get; set; } }
    private sealed class HistoryEntryDto
    {
        public string? Game { get; set; }
        public string? Id { get; set; }
        public string? Label { get; set; }
        public string? Date { get; set; }
        public AssetDto? Asset { get; set; }
        public AssetDto? Poster { get; set; }
        public HistorySourceDto? Source { get; set; }
    }
    private sealed class HistorySourceDto { public string? BackgroundId { get; set; } public string? Url { get; set; } public string? Md5 { get; set; } public string? Sha256 { get; set; } }
}
