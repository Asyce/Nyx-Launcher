using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Nyx.Desktop.Infrastructure.Exports;

namespace Nyx.Desktop.Infrastructure.Accounts;

internal sealed record PendingAccountUpload(string Name, string Profile, string OperationId, int? ExpectedRevision, bool NeedsReview);

internal sealed class LauncherAccountOutbox(string dataDirectory, string ownerId)
{
    private sealed record Acknowledgement(int Revision, string Name);
    private sealed record Journal(int Version, List<PendingAccountUpload> Pending, Dictionary<string, Acknowledgement> Revisions);
    internal static string Hash(ReadOnlySpan<byte> bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
    private static bool IsHex(string? value, int length) => value?.Length == length && value.All(char.IsAsciiHexDigitLower);
    private readonly string root = Path.GetFullPath(dataDirectory);
    private string Folder => Path.Combine(root, "Accounts", "Pending", Hash(Encoding.UTF8.GetBytes(ownerId)));
    private string State => Path.Combine(Folder, "uploads.json");
    private static bool IsName(string name)
    {
        var fields = name.Split('-');
        return fields.Length == 3 && fields[0] is "gi" or "hsr" or "zzz" or "wuwa" or "ae" &&
            fields[1] is "pulls" or "achievements" && fields[2].EndsWith(".json", StringComparison.Ordinal) &&
            IsHex(fields[2][..^5], 64);
    }

    private Journal Read()
    {
        UigfPullExportWriter.EnsureNoReparse(State, false);
        if (!File.Exists(State)) return new(1, [], []);
        using var file = new FileStream(State, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        if (file.Length is <= 0 or > 131_072) throw new InvalidDataException("Invalid upload queue.");
        var data = JsonSerializer.Deserialize<Journal>(file);
        if (data?.Version != 1 || data.Pending is null || data.Revisions is null || data.Pending.Count > 128 ||
            data.Revisions.Count > 128 || data.Revisions.Any(p => !IsHex(p.Key, 64) || p.Value is null ||
                p.Value.Revision < 1 || p.Value.Name is null || !IsName(p.Value.Name)) ||
            data.Pending.Any(p => p is null || p.Name is null || !IsName(p.Name) || !IsHex(p.Profile, 64) ||
                !IsHex(p.OperationId, 32) || p.ExpectedRevision < 0))
            throw new InvalidDataException("Invalid upload queue.");
        return data;
    }

    private T Edit<T>(Func<Journal, (T Result, bool Changed)> change)
    {
        UigfPullExportWriter.EnsureSafeDestination(root, Folder);
        var lockFile = Path.Combine(Folder, ".queue.lock");
        UigfPullExportWriter.EnsureNoReparse(lockFile, false);
        using var lease = new FileStream(lockFile, FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
        var data = Read();
        var (result, changed) = change(data);
        if (!changed) return result;
        var temp = Path.Combine(Folder, Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            {
                JsonSerializer.Serialize(output, data);
                output.Flush(flushToDisk: true);
            }
            File.Move(temp, State, true);
        }
        finally { File.Delete(temp); }
        return result;
    }

    public (int Waiting, int Review) Counts()
    {
        var data = Read();
        return (data.Pending.Count(p => !p.NeedsReview), data.Pending.Count(p => p.NeedsReview));
    }

    public bool Enqueue(string name, JsonElement snapshot)
    {
        if (!IsName(name)) throw new InvalidDataException("Unknown local snapshot name.");
        var profile = snapshot.GetProperty("profile");
        var game = profile.GetProperty("game").GetString();
        var kind = snapshot.GetProperty("kind").GetString();
        var server = profile.GetProperty("server").GetString();
        var uid = profile.GetProperty("uid").GetString();
        if (string.IsNullOrEmpty(server) || string.IsNullOrEmpty(uid)) return false;
        if (server.Length > 48 || !server.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c is '_' or '-') ||
            uid.Length > 20 || !uid.All(char.IsAsciiDigit) || !name.StartsWith(game + "-" + kind + "-", StringComparison.Ordinal) ||
            snapshot.GetProperty("source").GetString() != "launcher") throw new InvalidDataException("Invalid captured identity.");
        var profileKey = Hash(JsonSerializer.SerializeToUtf8Bytes(new[] { game, server, uid, kind }));
        return Edit(data =>
        {
            if (data.Pending.Any(p => p.Name == name) || data.Revisions.GetValueOrDefault(profileKey)?.Name == name)
                return (true, false);
            if (data.Pending.Count >= 128 || !data.Revisions.ContainsKey(profileKey) &&
                data.Pending.Select(p => p.Profile).Concat(data.Revisions.Keys).Append(profileKey).Distinct().Count() > 128)
                throw new IOException("Upload queue is full.");
            data.Pending.Add(new(name, profileKey, Guid.NewGuid().ToString("N"), null, false));
            return (true, true);
        });
    }

    public PendingAccountUpload? Prepare() => Edit<PendingAccountUpload?>(data =>
    {
        var blocked = data.Pending.Where(p => p.NeedsReview).Select(p => p.Profile).ToHashSet();
        var index = data.Pending.FindIndex(p => !blocked.Contains(p.Profile));
        if (index < 0) return (null, false);
        var item = data.Pending[index];
        if (item.ExpectedRevision.HasValue) return (item, false);
        var prepared = item with { ExpectedRevision = data.Revisions.GetValueOrDefault(item.Profile)?.Revision ?? 0 };
        data.Pending[index] = prepared;
        return (prepared, true);
    });

    public void Finish(PendingAccountUpload item, int? confirmedRevision) => Edit(data =>
    {
        var index = data.Pending.FindIndex(p => p == item);
        if (index < 0) return (false, false);
        if (confirmedRevision is null) data.Pending[index] = item with { NeedsReview = true };
        else
        {
            if (confirmedRevision != item.ExpectedRevision + 1) throw new InvalidDataException("Invalid upload receipt.");
            data.Revisions[item.Profile] = new(confirmedRevision.Value, item.Name);
            data.Pending.RemoveAt(index);
        }
        return (true, true);
    });

    public async Task<JsonElement> ReadSnapshotAsync(PendingAccountUpload item, CancellationToken token)
    {
        if (!IsName(item.Name)) throw new InvalidDataException("Unknown local snapshot name.");
        var path = Path.Combine(LocalAccountExportStore.GetAccountFolder(root), item.Name);
        UigfPullExportWriter.EnsureNoReparse(path, false);
        await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
            64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        if (file.Length is <= 0 or > LocalAccountExportStore.MaximumSnapshot) throw new InvalidDataException("Invalid snapshot size.");
        var bytes = new byte[(int)file.Length];
        await file.ReadExactlyAsync(bytes, token).ConfigureAwait(false);
        if (!item.Name.EndsWith("-" + Hash(bytes) + ".json", StringComparison.Ordinal))
            throw new InvalidDataException("The saved snapshot changed.");
        using var snapshot = JsonDocument.Parse(bytes);
        return snapshot.RootElement.Clone();
    }
}
