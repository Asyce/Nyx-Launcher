using System.Text.Json;
using Nyx.Desktop.Core.Exports;
using Nyx.Desktop.Infrastructure.Accounts;

namespace Nyx.Desktop.Infrastructure.Exports;

public sealed record LocalGameProfile(string Game, string? Server, string? Uid, string? LegacyId)
{
    public override string ToString() => nameof(LocalGameProfile);
}

public sealed record LocalProfileCopy(LocalGameProfile Profile, string Kind, DateTimeOffset ObservedAt, string Name)
{
    public override string ToString() => nameof(LocalProfileCopy);
}

public sealed record LocalProfileList(IReadOnlyList<LocalProfileCopy> Copies, int Unreadable, bool Limited);

public static class LocalAccountProfiles
{
    internal static bool IsSnapshotName(string name)
    {
        var fields = name.Split('-');
        return fields.Length == 3 && fields[0] is "gi" or "hsr" or "zzz" or "wuwa" or "ae" &&
            fields[1] is "pulls" or "achievements" && fields[2].Length == 69 &&
            fields[2].EndsWith(".json", StringComparison.Ordinal) && fields[2][..64].All(char.IsAsciiHexDigitLower);
    }

    internal static async Task<JsonElement> ReadAsync(string root, string name, CancellationToken token)
    {
        if (!IsSnapshotName(name)) throw new InvalidDataException("Unknown local snapshot name.");
        var path = Path.Combine(LocalAccountExportStore.GetAccountFolder(root), name);
        UigfPullExportWriter.EnsureNoReparse(path, false);
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
            64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        if (stream.Length is <= 0 or > LocalAccountExportStore.MaximumSnapshot)
            throw new InvalidDataException("Invalid snapshot size.");
        var bytes = new byte[(int)stream.Length];
        await stream.ReadExactlyAsync(bytes, token).ConfigureAwait(false);
        if (!name.EndsWith("-" + LauncherAccountOutbox.Hash(bytes) + ".json", StringComparison.Ordinal))
            throw new InvalidDataException("The saved snapshot changed.");
        using var snapshot = JsonDocument.Parse(bytes);
        return snapshot.RootElement.Clone();
    }

    public static async Task<string> ResolveVerifiedPathAsync(string root, string name, CancellationToken token)
    {
        await ReadAsync(root, name, token).ConfigureAwait(false);
        return Path.Combine(LocalAccountExportStore.GetAccountFolder(root), name);
    }

    public static async Task<LocalProfileList> ListAsync(string root, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var copies = new List<LocalProfileCopy>();
        var unreadable = 0;
        var count = 0;
        long bytes = 0;
        var folder = new DirectoryInfo(LocalAccountExportStore.GetAccountFolder(root));
        foreach (var file in folder.EnumerateFiles("*.json"))
        {
            token.ThrowIfCancellationRequested();
            if (++count > LocalAccountExportStore.MaximumFiles) return new(copies, unreadable, true);
            try
            {
                if (!IsSnapshotName(file.Name) || (file.Attributes & FileAttributes.ReparsePoint) != 0 ||
                    file.Length is <= 0 or > LocalAccountExportStore.MaximumSnapshot)
                    throw new InvalidDataException();
                bytes += file.Length;
                if (bytes > LocalAccountExportStore.MaximumStoredBytes) return new(copies, unreadable, true);
                var value = await ReadAsync(root, file.Name, token).ConfigureAwait(false);
                var profile = value.GetProperty("profile");
                var game = profile.GetProperty("game").GetString();
                var server = profile.GetProperty("server").GetString();
                var uid = profile.GetProperty("uid").GetString();
                string? legacy = profile.TryGetProperty("legacyId", out var id) ? id.GetString() : null;
                var kind = value.GetProperty("kind").GetString();
                if (value.GetProperty("format").GetInt32() != 1 || game is null || kind is null ||
                    !file.Name.StartsWith(game + "-" + kind + "-", StringComparison.Ordinal) ||
                    server is not null && (server.Length is 0 or > 48 || !server.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c is '_' or '-')) ||
                    uid is not null && (uid.Length is 0 or > 20 || !uid.All(char.IsAsciiDigit)) ||
                    (server is null || uid is null ? !Guid.TryParseExact(legacy, "D", out _) : legacy is not null) ||
                    !value.GetProperty("observedAt").TryGetDateTimeOffset(out var observed))
                    throw new InvalidDataException();
                copies.Add(new(new(game, server, uid, legacy), kind, observed, file.Name));
            }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or
                JsonException or KeyNotFoundException or InvalidOperationException or FormatException or PullExportException)
            {
                unreadable++;
            }
        }
        return new(copies, unreadable, false);
    }
}
