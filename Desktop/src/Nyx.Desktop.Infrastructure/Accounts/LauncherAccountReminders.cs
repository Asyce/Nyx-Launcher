using System.Net;
using System.Text;
using System.Text.Json;
using Nyx.Desktop.Core.AccountStatus;
using Nyx.Desktop.Infrastructure.Exports;

namespace Nyx.Desktop.Infrastructure.Accounts;

public sealed record LauncherReminderView(AccountReminderSyncSnapshot? Snapshot, int LocalRevision,
    int CloudRevision, bool Enabled, bool Waiting, bool NeedsReview)
{
    public override string ToString() => nameof(LauncherReminderView);
}
public sealed record LauncherReminderReview(string OwnerKey, AccountReminderProfile Profile, int LocalRevision,
    int Revision, bool Deleted, AccountReminderSyncSnapshot? Snapshot)
{
    public override string ToString() => nameof(LauncherReminderReview);
}
internal sealed record ReminderPending(string OperationId, int ExpectedRevision, int LocalRevision,
    AccountReminderSyncSnapshot Snapshot, bool RestoreDeleted)
{
    public override string ToString() => nameof(ReminderPending);
}
internal sealed record ReminderJournal(int Version, string OwnerKey, AccountReminderProfile Profile,
    AccountReminderSyncSnapshot? Snapshot, int LocalRevision, int CloudRevision, bool Enabled, bool NeedsReview, ReminderPending? Pending)
{
    public override string ToString() => nameof(ReminderJournal);
}

// Dedicated manual-reminder journal: upload retries keep the exact operation;
// later Done/Undo edits remain in Snapshot until that operation is acknowledged.
internal sealed class LauncherReminderJournal(string root, string owner, AccountReminderProfile profile, TimeProvider clock)
{
    internal static string OwnerScope(string ownerId) => LauncherAccountOutbox.Hash(Encoding.UTF8.GetBytes(ownerId));
    private string OwnerKey => OwnerScope(owner);
    private string Folder => Path.Combine(root, "Accounts", "Reminders", OwnerKey);
    private string State => Path.Combine(Folder, ProfileId(owner, profile) + ".json");
    internal static string ProfileId(string user, AccountReminderProfile profile)
    {
        var ownerKey = LauncherAccountOutbox.Hash(JsonSerializer.SerializeToUtf8Bytes(new object[] { "nyx-registered-owner", 1, user }));
        return LauncherAccountOutbox.Hash(JsonSerializer.SerializeToUtf8Bytes(new object[] { "nyx-game-profile", 1, ownerKey, profile }, AccountReminderSyncRules.Json));
    }
    private ReminderJournal Read()
    {
        UigfPullExportWriter.EnsureNoReparse(State, false);
        if (!File.Exists(State)) return new(1, OwnerKey, profile, null, 0, 0, false, false, null);
        using var file = new FileStream(State, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        if (file.Length is <= 0 or > 4_194_304) throw new InvalidDataException("Invalid reminder journal.");
        var state = JsonSerializer.Deserialize<ReminderJournal>(file, AccountReminderSyncRules.Json);
        if (state is null || state.Version != 1 || state.OwnerKey != OwnerKey || state.Profile != profile
            || state.LocalRevision < 0 || state.CloudRevision < 0 || state.Enabled && state.Snapshot is null)
            throw new InvalidDataException("Invalid reminder journal.");
        void Check(AccountReminderSyncSnapshot? value)
        {
            if (value is null) return;
            AccountReminderSyncRules.Validate(value, clock.GetUtcNow());
            if (value.Profile != profile) throw new InvalidDataException("Reminder identity changed.");
        }
        Check(state.Snapshot);
        if (state.Pending is { } pending)
        {
            Check(pending.Snapshot);
            if (pending.OperationId.Length != 32 || !pending.OperationId.All(char.IsAsciiHexDigitLower)
                || pending.ExpectedRevision != state.CloudRevision || pending.LocalRevision > state.LocalRevision || !state.Enabled)
                throw new InvalidDataException("Invalid reminder operation.");
        }
        return state;
    }
    public LauncherReminderView View() => View(Read());
    private static LauncherReminderView View(ReminderJournal state) => new(state.Snapshot, state.LocalRevision,
        state.CloudRevision, state.Enabled, state.Pending is not null, state.NeedsReview);
    private T Edit<T>(Func<ReminderJournal, (ReminderJournal State, T Result)> change)
    {
        UigfPullExportWriter.EnsureSafeDestination(root, Folder);
        var leasePath = State + ".lock";
        UigfPullExportWriter.EnsureNoReparse(leasePath, false);
        using var lease = new FileStream(leasePath, FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
        var (state, result) = change(Read());
        var bytes = JsonSerializer.SerializeToUtf8Bytes(state, AccountReminderSyncRules.Json);
        if (bytes.Length > 4_194_304) throw new InvalidDataException("Reminder journal is full.");
        var temp = Path.Combine(Folder, Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            { file.Write(bytes); file.Flush(true); }
            File.Move(temp, State, true);
        }
        finally { File.Delete(temp); }
        return result;
    }
    private static ReminderPending Pending(ReminderJournal state, bool restore = false) => new(Guid.NewGuid().ToString("N"),
        state.CloudRevision, state.LocalRevision, state.Snapshot! with { Source = "launcher" }, restore);
    private void Preserve(ReminderJournal state, LauncherReminderReview remote)
    {
        var folder = Path.Combine(Folder, "Recovery");
        UigfPullExportWriter.EnsureSafeDestination(root, folder);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new { state, remote }, AccountReminderSyncRules.Json);
        var path = Path.Combine(folder, LauncherAccountOutbox.Hash(bytes) + ".json");
        UigfPullExportWriter.EnsureNoReparse(path, false);
        if (File.Exists(path))
        {
            if (new FileInfo(path).Length != bytes.Length || !File.ReadAllBytes(path).AsSpan().SequenceEqual(bytes))
                throw new InvalidDataException("Reminder recovery differs.");
            return;
        }
        if (Directory.EnumerateFiles(folder).Take(33).Count() >= 32) throw new IOException("Reminder recovery storage is full. Preserve these files before retrying.");
        var temporary = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            {
                file.Write(bytes);
                file.Flush(true);
            }
            File.Move(temporary, path);
        }
        finally { File.Delete(temporary); }
    }
    public LauncherReminderView Resolve(AccountReminderSyncSnapshot local, LauncherReminderReview remote, bool useLocal) => Edit(state =>
    {
        if (state.LocalRevision != remote.LocalRevision || remote.OwnerKey != OwnerKey || remote.Profile != profile)
            throw new InvalidOperationException("Reminder owner, profile or local state changed during review.");
        AccountReminderSyncRules.Validate(local, clock.GetUtcNow());
        if (remote.Snapshot is not null) AccountReminderSyncRules.Validate(remote.Snapshot, clock.GetUtcNow());
        if (local.Profile != profile || remote.Snapshot is not null && remote.Snapshot.Profile != profile
            || remote.Revision < 0 || remote.Deleted && remote.Snapshot is not null)
            throw new InvalidDataException("Reminder identity changed.");
        Preserve(state, remote);
        var next = state with
        {
            Snapshot = useLocal ? local with { Source = "launcher" } : remote.Snapshot,
            LocalRevision = state.LocalRevision + 1,
            CloudRevision = remote.Revision,
            Enabled = useLocal || remote.Snapshot is not null,
            NeedsReview = false,
            Pending = null
        };
        if (useLocal) next = next with { Pending = Pending(next, remote.Deleted) };
        return (next, View(next));
    });
    public LauncherReminderView SetDone(string id, bool done, int expectedRevision) => Edit(state =>
    {
        if (!state.Enabled || state.Snapshot is null || state.LocalRevision != expectedRevision)
            throw new InvalidOperationException("Reminders changed. Refresh before trying again.");
        var next = state with { Snapshot = AccountReminderSyncRules.SetDone(state.Snapshot, id, done, clock.GetUtcNow()), LocalRevision = state.LocalRevision + 1 };
        if (next.Pending is null) next = next with { Pending = Pending(next) };
        return (next, View(next));
    });
    public LauncherReminderView Schedule(AccountReminderSyncSnapshot source, int expectedRevision) => Edit(state =>
    {
        if (!state.Enabled || state.Snapshot is null || state.LocalRevision != expectedRevision || source.Profile != profile)
            throw new InvalidOperationException("Reminders changed during refresh.");
        AccountReminderSyncRules.Validate(source, clock.GetUtcNow());
        var at = clock.GetUtcNow().ToUnixTimeMilliseconds();
        var rows = state.Snapshot.Payload.Rows.Where(row => row.End > at).ToDictionary(row => row.Id, StringComparer.Ordinal);
        foreach (var row in source.Payload.Rows)
        {
            if (rows.TryGetValue(row.Id, out var saved))
                rows[row.Id] = (row.ObservedAt ?? long.MinValue) >= (saved.ObservedAt ?? long.MinValue)
                    ? row with { Done = saved.Done, ChangedAt = saved.ChangedAt } : saved;
            else rows[row.Id] = row with { Done = false, ChangedAt = null };
        }
        var ordered = rows.Values.OrderBy(row => row.Id, StringComparer.Ordinal).ToArray();
        if (JsonSerializer.Serialize(ordered, AccountReminderSyncRules.Json)
            == JsonSerializer.Serialize(state.Snapshot.Payload.Rows.OrderBy(row => row.Id, StringComparer.Ordinal), AccountReminderSyncRules.Json))
            return (state, View(state));
        var snapshot = state.Snapshot with { ObservedAt = clock.GetUtcNow().ToString("O"), Payload = state.Snapshot.Payload with { Rows = ordered } };
        AccountReminderSyncRules.Validate(snapshot, clock.GetUtcNow());
        var next = state with { Snapshot = snapshot, LocalRevision = state.LocalRevision + 1 };
        if (next.Pending is null) next = next with { Pending = Pending(next) };
        return (next, View(next));
    });
    internal ReminderPending? Prepare() { var state = Read(); return state.NeedsReview ? null : state.Pending; }
    internal void Acknowledge(ReminderPending operation, int revision) => Edit(state =>
    {
        if (state.Pending?.OperationId != operation.OperationId || revision != operation.ExpectedRevision + 1)
            throw new InvalidOperationException("Reminder receipt changed.");
        var next = state with { CloudRevision = revision, Pending = null, NeedsReview = false };
        if (next.LocalRevision != operation.LocalRevision) next = next with { Pending = Pending(next) };
        return (next, true);
    });
    internal void Conflict(ReminderPending operation) => Edit(state =>
    {
        if (state.Pending?.OperationId != operation.OperationId) throw new InvalidOperationException("Reminder operation changed.");
        return (state with { NeedsReview = true }, true);
    });
}

public sealed partial class LauncherAccountClient
{
    private readonly SemaphoreSlim reminderSending = new(1, 1);
    private LauncherReminderJournal ReminderJournal(LauncherAccountDevice expected, AccountReminderProfile profile)
    {
        if (vault.Read()?.Device != expected || expected.ExpiresAt <= clock.GetUtcNow())
            throw new InvalidOperationException("The selected Pengo account changed or expired.");
        return new(AccountDataRoot, expected.OwnerId, profile, clock);
    }
    public LauncherReminderView GetReminders(LauncherAccountDevice expected, AccountReminderProfile profile) => ReminderJournal(expected, profile).View();
    public LauncherReminderView SetReminderDone(LauncherAccountDevice expected, AccountReminderProfile profile, string id, bool done, int localRevision) =>
        ReminderJournal(expected, profile).SetDone(id, done, localRevision);
    public LauncherReminderView RefreshReminderSchedule(LauncherAccountDevice expected, AccountReminderSyncSnapshot source, int localRevision) =>
        ReminderJournal(expected, source.Profile).Schedule(source, localRevision);
    public LauncherReminderView ResolveReminders(LauncherAccountDevice expected, AccountReminderSyncSnapshot local, LauncherReminderReview remote, bool useLocal) =>
        ReminderJournal(expected, local.Profile).Resolve(local, remote, useLocal);

    public async Task<LauncherReminderReview> ReviewRemindersAsync(LauncherAccountDevice expected, AccountReminderProfile profile, CancellationToken token)
    {
        var before = ReminderJournal(expected, profile).View();
        var account = vault.Read()!;
        var id = LauncherReminderJournal.ProfileId(expected.OwnerId, profile);
        JsonElement remote;
        try { remote = await RequestAsync(HttpMethod.Get, "backups/" + id + "/reminders", null, account.Token, token, expected.OwnerId, 2_113_536).ConfigureAwait(false); }
        catch (AccountResponseException error) when (error.StatusCode == HttpStatusCode.NotFound)
        {
            if (ReminderJournal(expected, profile).View().LocalRevision != before.LocalRevision) throw new InvalidOperationException("Reminders changed during review.");
            return new(LauncherReminderJournal.OwnerScope(expected.OwnerId), profile, before.LocalRevision, 0, false, null);
        }
        if (ReminderJournal(expected, profile).View().LocalRevision != before.LocalRevision) throw new InvalidOperationException("Reminders changed during review.");
        if (remote.GetProperty("profileId").GetString() != id || remote.GetProperty("kind").GetString() != "reminders"
            || remote.GetProperty("revision").GetInt32() is <= 0 or >= int.MaxValue)
            throw new InvalidDataException("Reminder download identity differs.");
        var deleted = remote.GetProperty("deleted").GetBoolean();
        var snapshot = deleted ? null : AccountReminderSyncRules.Parse(remote.GetProperty("snapshot"), clock.GetUtcNow());
        if (snapshot is not null && snapshot.Profile != profile) throw new InvalidDataException("Reminder profile differs.");
        return new(LauncherReminderJournal.OwnerScope(expected.OwnerId), profile, before.LocalRevision,
            remote.GetProperty("revision").GetInt32(), deleted, snapshot);
    }

    public async Task<int> SendRemindersAsync(LauncherAccountDevice expected, AccountReminderProfile profile, CancellationToken cancellationToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, stopping.Token);
        var token = linked.Token;
        await reminderSending.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var sent = 0;
            for (var n = 0; n < 128; n++)
            {
                var journal = ReminderJournal(expected, profile);
                var pending = journal.Prepare();
                if (pending is null) break;
                var account = vault.Read()!;
                if (account.Device != expected) throw new InvalidOperationException("The selected Pengo account changed.");
                try
                {
                    var body = new Dictionary<string, object>
                    {
                        ["snapshot"] = pending.Snapshot,
                        ["expectedRevision"] = pending.ExpectedRevision,
                        ["operationId"] = pending.OperationId
                    };
                    if (pending.RestoreDeleted) body["restoreDeleted"] = true;
                    var result = await RequestAsync(HttpMethod.Post, "launcher/backups", body, account.Token, token, expected.OwnerId).ConfigureAwait(false);
                    if (!result.GetProperty("verified").GetBoolean() || result.GetProperty("profileId").GetString() != LauncherReminderJournal.ProfileId(expected.OwnerId, profile)
                        || result.GetProperty("kind").GetString() != "reminders" || result.GetProperty("operationId").GetString() != pending.OperationId
                        || result.GetProperty("revision").GetInt32() != pending.ExpectedRevision + 1)
                        throw new InvalidDataException("Reminder upload receipt differs.");
                    ReminderJournal(expected, profile).Acknowledge(pending, result.GetProperty("revision").GetInt32());
                    sent++;
                }
                catch (AccountResponseException error) when (error.StatusCode is HttpStatusCode.Conflict or HttpStatusCode.BadRequest or HttpStatusCode.RequestEntityTooLarge)
                { ReminderJournal(expected, profile).Conflict(pending); break; }
            }
            return sent;
        }
        finally { reminderSending.Release(); }
    }
}
