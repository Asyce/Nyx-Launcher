using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Nyx.Desktop.Infrastructure.Content;

public sealed record LauncherBackgroundChoice(string GameId, string Id, string Label, string Date, long Size);

public sealed partial class LauncherVisualsCache
{
    public static readonly Uri BackgroundCatalogUri = new("https://assets.pengo.gg/launcher-backgrounds-v1.json");
    private const int MaximumCatalogBytes = 512 * 1024;
    private string CatalogPath => Path.Combine(root, "backgrounds-v1.json");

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
                using var response = await http.GetAsync(BackgroundCatalogUri, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
                RejectRedirect(response, BackgroundCatalogUri);
                response.EnsureSuccessStatusCode();
                if (response.Content.Headers.ContentType?.MediaType != "application/json"
                    || response.Content.Headers.ContentLength > MaximumCatalogBytes)
                    throw new InvalidDataException("Invalid background catalog response.");
                await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
                using var memory = new MemoryStream();
                await CopyBoundedAsync(stream, memory, MaximumCatalogBytes, cancellationToken);
                var bytes = memory.ToArray();
                entries = ParseHistory(bytes);
                EnsureSafeCachePath(root);
                Directory.CreateDirectory(root);
                var temporary = CatalogPath + ".tmp-" + Guid.NewGuid().ToString("N");
                try
                {
                    EnsureSafeCachePath(temporary);
                    await File.WriteAllBytesAsync(temporary, bytes, cancellationToken);
                    EnsureSafeCachePath(CatalogPath);
                    File.Move(temporary, CatalogPath, overwrite: true);
                }
                finally
                {
                    try { EnsureSafeCachePath(temporary); File.Delete(temporary); } catch { }
                }
            }
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested && IsExpectedFailure(exception))
            {
                LastFailure = "The background catalog is offline; showing saved choices.";
                entries = ReadSavedHistory();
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
            var entry = ReadSavedHistory().SingleOrDefault(entry => entry.Choice.GameId == gameId && entry.Choice.Id == id)
                ?? throw new InvalidDataException("That background is not in the verified catalog.");
            var file = await AcquireAsync(Path.Combine(gameId, "archive"), entry.Asset, cancellationToken,
                new DownloadProgress(value => progress?.Report(value * 0.95)));
            var files = new List<string> { file.Path };
            if (entry.Poster is { } poster)
                files.Add((await AcquireAsync(Path.Combine(gameId, "archive"), poster, cancellationToken)).Path);
            progress?.Report(1);
            return new(gameId, id, "video", null, files);
        }
        finally { ReleaseOperation(); }
    }

    public LauncherVisualSelection? TryLoadBackground(string gameId, string? id)
    {
        if (!Games.Contains(gameId) || !IsLowerHash(id)) return null;
        try
        {
            var entry = ReadSavedHistory().SingleOrDefault(entry => entry.Choice.GameId == gameId && entry.Choice.Id == id);
            if (entry is null) return null;
            var file = Path.Combine(GameRoot(gameId), "archive", id! + ".mp4");
            EnsureSafeCachePath(file);
            if (!IsRegularFile(file) || new FileInfo(file).Length != entry.Asset.Size || !HasExpectedSignature(file, "video/mp4")) return null;
            using var stream = File.OpenRead(file);
            if (!Convert.ToHexStringLower(SHA256.HashData(stream)).Equals(id, StringComparison.Ordinal)) return null;
            var files = new List<string> { file };
            if (entry.Poster is { } poster)
            {
                var posterFile = Path.Combine(GameRoot(gameId), "archive", poster.Sha256 + poster.Extension);
                EnsureSafeCachePath(posterFile);
                if (!IsRegularFile(posterFile) || new FileInfo(posterFile).Length != poster.Size || !HasExpectedSignature(posterFile, poster.MediaType)) return null;
                using var posterStream = File.OpenRead(posterFile);
                if (Convert.ToHexStringLower(SHA256.HashData(posterStream)) != poster.Sha256) return null;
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
        var directory = Path.Combine(GameRoot(gameId), "archive");
        EnsureSafeCachePath(directory);
        if (!Directory.Exists(directory)) return 0;
        var removed = 0;
        var known = ReadSavedHistory().Where(entry => entry.Choice.GameId == gameId).ToArray();
        if (pinnedId is not null && !known.Any(entry => entry.Choice.Id == pinnedId)) return 0;
        foreach (var file in Directory.EnumerateFiles(directory, "*.mp4", SearchOption.TopDirectoryOnly))
        {
            if (Path.GetFileNameWithoutExtension(file) == pinnedId || !IsLowerHash(Path.GetFileNameWithoutExtension(file))) continue;
            try { EnsureSafeCachePath(file); File.Delete(file); removed++; }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }
        }
        var postersToKeep = known.Where(entry => File.Exists(Path.Combine(directory, entry.Choice.Id + ".mp4")))
            .Select(entry => entry.Poster?.Sha256).ToHashSet(StringComparer.Ordinal);
        foreach (var file in Directory.EnumerateFiles(directory, "*.webp", SearchOption.TopDirectoryOnly))
        {
            var hash = Path.GetFileNameWithoutExtension(file);
            if (!IsLowerHash(hash) || postersToKeep.Contains(hash)) continue;
            try { EnsureSafeCachePath(file); File.Delete(file); }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }
        }
        return removed;
    }

    private IReadOnlyList<HistoryEntry> ReadSavedHistory()
    {
        try
        {
            EnsureSafeCachePath(CatalogPath);
            if (!IsRegularFile(CatalogPath) || new FileInfo(CatalogPath).Length > MaximumCatalogBytes) return [];
            return ParseHistory(File.ReadAllBytes(CatalogPath));
        }
        catch (Exception exception) when (IsExpectedFailure(exception)) { return []; }
    }

    private static IReadOnlyList<HistoryEntry> ParseHistory(byte[] bytes)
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
            if (entry.Game is not ("gi" or "hsr" or "zzz" or "pp") || !IsLowerHash(entry.Id)
                || asset.Sha256 != entry.Id || asset.MediaType != "video/mp4" || !seen.Add(entry.Game + "/" + entry.Id)
                || !DateOnly.TryParseExact(entry.Date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)
                || entry.Label != "Official animation · " + entry.Date
                || entry.Source is not { } source || !IsLowerHash(source.Sha256)
                || source.Md5 is null || !Regex.IsMatch(source.Md5, "\\A[a-f0-9]{32}\\z", RegexOptions.CultureInvariant)
                || ParseHoyoVideo(source.Url) is not { } video
                || video.Url.AbsolutePath.Split('/')[^1].Split('_')[0] != source.Md5
                || !video.Url.AbsolutePath.Contains("/" + entry.Date!.Replace('-', '/') + "/", StringComparison.Ordinal))
                throw new InvalidDataException("Invalid background catalog entry.");
            result.Add(new(new(entry.Game, entry.Id!, entry.Label!, entry.Date!, asset.Size + (poster?.Size ?? 0)), asset, poster));
        }
        return result;
    }

    private sealed record HistoryEntry(LauncherBackgroundChoice Choice, Asset Asset, Asset? Poster);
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
    private sealed class HistorySourceDto { public string? Url { get; set; } public string? Md5 { get; set; } public string? Sha256 { get; set; } }
}
