using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Nyx.Desktop.Core.AccountStatus;
using Nyx.Desktop.Infrastructure.Accounts;
using Nyx.Desktop.Infrastructure.AccountStatus;

namespace Nyx.Desktop.Tests.AccountStatus;

public sealed class AccountReminderSyncTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "nyx-reminder-sync-" + Guid.NewGuid().ToString("N"));
    private readonly TestClock clock = new(DateTimeOffset.UtcNow);
    private static readonly AccountReminderProfile Profile = new("hsr", "prod_official_eur", "700000123");
    private LauncherAccountDevice Alice => new("fixtureAlice", "fixtureDevice", clock.GetUtcNow().AddDays(2), false);
    private static readonly Uri Origin = new("http://127.0.0.1:8517/");
    private static LauncherReminderReview EmptyReview(LauncherAccountDevice device) =>
        new(LauncherReminderJournal.OwnerScope(device.OwnerId), Profile, 0, 0, false, null);
    private sealed class TestClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }
    private sealed class Handler(Func<HttpRequestMessage, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => send(request);
    }
    private LauncherAccountVault Vault(string folder) => new(folder, new WindowsCurrentUserRoleBindingProtector());
    private LauncherAccountClient Client(string folder, Func<HttpRequestMessage, Task<HttpResponseMessage>> send) =>
        new(folder, Origin, new Handler(send), new WindowsCurrentUserRoleBindingProtector(), clock);
    private LauncherAccountDevice Connect(string folder)
    {
        var device = Alice;
        Vault(folder).Replace(null, new(LauncherAccountVault.Format, device, "synthetic-reminder-token"));
        return device;
    }
    private AccountReminderSyncSnapshot Snapshot(bool done = false)
    {
        var now = clock.GetUtcNow(); var start = now.AddDays(-1); var end = now.AddDays(1);
        var id = JsonSerializer.Serialize(new object[] { "hsr:challenges:Challenge", "7", start.ToUnixTimeMilliseconds(), end.ToUnixTimeMilliseconds() });
        return AccountReminderSyncRules.FromLocal(Profile, [new(id, "Synthetic challenge", start, end, now, false, true)], _ => done, now);
    }
    private static HttpResponseMessage Reply(object value, HttpStatusCode status = HttpStatusCode.OK) => new(status) { Content = JsonContent.Create(value) };
    private sealed class Cloud(TestClock clock)
    {
        public int Revision { get; private set; }
        public bool Deleted { get; private set; }
        public bool LoseNextAcknowledgement { get; set; }
        public AccountReminderSyncSnapshot? Snapshot { get; private set; }
        public List<string> Operations { get; } = [];
        private readonly Dictionary<string, string> bodies = [];
        private string? lastOperation;
        public void Delete() { Revision++; Deleted = true; Snapshot = null; lastOperation = null; }
        public async Task<HttpResponseMessage> Send(HttpRequestMessage request)
        {
            var owner = Assert.Single(request.Headers.GetValues("x-nyx-account-id"));
            var profileId = LauncherReminderJournal.ProfileId(owner, Profile);
            if (request.Method == HttpMethod.Get)
            {
                Assert.EndsWith(profileId + "/reminders", request.RequestUri!.AbsolutePath);
                return Revision == 0 ? Reply(new { error = "not-found" }, HttpStatusCode.NotFound)
                    : Reply(new { profileId, kind = "reminders", revision = Revision, deleted = Deleted, snapshot = Snapshot });
            }
            var bytes = await request.Content!.ReadAsStringAsync();
            using var json = JsonDocument.Parse(bytes);
            var body = json.RootElement;
            var operation = body.GetProperty("operationId").GetString()!;
            Operations.Add(operation);
            if (bodies.TryGetValue(operation, out var first)) Assert.Equal(first, bytes);
            else bodies.Add(operation, bytes);
            var expected = body.GetProperty("expectedRevision").GetInt32();
            if (operation != lastOperation)
            {
                if (expected != Revision || Deleted && (!body.TryGetProperty("restoreDeleted", out var restore) || !restore.GetBoolean()))
                    return Reply(new { error = "revision-conflict" }, HttpStatusCode.Conflict);
                Snapshot = AccountReminderSyncRules.Parse(body.GetProperty("snapshot"), clock.GetUtcNow());
                Assert.Equal(Profile, Snapshot.Profile);
                Revision++; Deleted = false; lastOperation = operation;
            }
            if (LoseNextAcknowledgement) { LoseNextAcknowledgement = false; throw new HttpRequestException("Synthetic lost acknowledgement."); }
            return Reply(new { profileId, kind = "reminders", revision = Revision, operationId = operation, verified = true });
        }
    }

    [Fact]
    public void Contract_keeps_clear_and_done_separate_from_all_reward_proof()
    {
        var snapshot = Snapshot();
        Assert.DoesNotContain(Profile.Uid, snapshot.ToString());
        Assert.DoesNotContain(Profile.Uid, Profile.ToString());
        var json = JsonSerializer.SerializeToElement(snapshot, AccountReminderSyncRules.Json);
        var parsed = AccountReminderSyncRules.Parse(json, clock.GetUtcNow());
        Assert.Equal(snapshot.Payload.Rows[0], parsed.Payload.Rows[0]);
        Assert.Equal("unknown", parsed.Payload.Rows[0].State);
        Assert.True(parsed.Payload.Rows[0].ReportedClear);
        Assert.Throws<InvalidDataException>(() => AccountReminderSyncRules.Validate(snapshot with { Completeness = "complete" }, clock.GetUtcNow()));
        Assert.Throws<InvalidDataException>(() => AccountReminderSyncRules.Validate(snapshot with
        { Payload = snapshot.Payload with { Rows = [snapshot.Payload.Rows[0] with { State = "complete" }] } }, clock.GetUtcNow()));
        Assert.Throws<InvalidDataException>(() => AccountReminderSyncRules.Validate(snapshot with
        { Payload = snapshot.Payload with { Rows = [snapshot.Payload.Rows[0] with { Done = true, ChangedAt = null }] } }, clock.GetUtcNow()));
        Assert.Throws<InvalidDataException>(() => AccountReminderSyncRules.SetDone(snapshot, snapshot.Payload.Rows[0].Id, true,
            DateTimeOffset.FromUnixTimeMilliseconds(snapshot.Payload.Rows[0].End)));
        Assert.Equal(snapshot.Payload.Rows[0].Id, JsonSerializer.Serialize(new object[] { "hsr:challenges:Challenge", "7",
            snapshot.Payload.Rows[0].Start, snapshot.Payload.Rows[0].End }, AccountReminderSyncRules.Json));
        var futureAt = clock.GetUtcNow().AddSeconds(45);
        var future = snapshot with
        {
            ObservedAt = futureAt.ToString("O"),
            Payload = snapshot.Payload with
            { Rows = [snapshot.Payload.Rows[0] with { ObservedAt = futureAt.ToUnixTimeMilliseconds(), State = "incomplete" }] }
        };
        var futureEdited = AccountReminderSyncRules.SetDone(future, snapshot.Payload.Rows[0].Id, true, clock.GetUtcNow());
        Assert.Null(Assert.Single(AccountReminderSyncRules.Project(futureEdited, clock.GetUtcNow())).ObservedAt);
        Assert.False(Assert.Single(AccountReminderSyncRules.Project(futureEdited, clock.GetUtcNow())).Incomplete);
        Assert.Equal(futureAt.ToUnixTimeMilliseconds(), futureEdited.Payload.Rows[0].ObservedAt);
    }

    [Fact]
    public async Task Lost_acknowledgement_and_repeated_offline_undo_replay_one_immutable_operation()
    {
        var device = Connect(root); var cloud = new Cloud(clock) { LoseNextAcknowledgement = true };
        var snapshot = Snapshot(true);
        using (var first = Client(root, cloud.Send))
        {
            Assert.False(first.GetReminders(device, Profile).Enabled);
            var review = await first.ReviewRemindersAsync(device, Profile, default);
            first.ResolveReminders(device, snapshot, review, true);
            await Assert.ThrowsAsync<HttpRequestException>(() => first.SendRemindersAsync(device, Profile, default));
            Assert.True(cloud.Snapshot!.Payload.Rows[0].Done);
        }
        using var next = Client(root, cloud.Send);
        for (var n = 0; n < 2; n++)
        {
            clock.Now = clock.Now.AddMilliseconds(1);
            var before = next.GetReminders(device, Profile);
            next.SetReminderDone(device, Profile, snapshot.Payload.Rows[0].Id, false, before.LocalRevision);
        }
        Assert.Equal(2, await next.SendRemindersAsync(device, Profile, default));
        Assert.Equal(cloud.Operations[0], cloud.Operations[1]);
        Assert.NotEqual(cloud.Operations[1], cloud.Operations[2]);
        Assert.Equal(2, cloud.Revision);
        Assert.False(cloud.Snapshot!.Payload.Rows[0].Done);
        Assert.NotNull(cloud.Snapshot.Payload.Rows[0].ChangedAt);
        Assert.False(next.GetReminders(device, Profile).Waiting);
    }

    [Fact]
    public async Task Crossed_devices_require_a_choice_and_preserve_both_conflict_copies()
    {
        var leftRoot = Path.Combine(root, "left"); var rightRoot = Path.Combine(root, "right");
        var leftDevice = Connect(leftRoot); var rightDevice = Connect(rightRoot); var cloud = new Cloud(clock);
        using var left = Client(leftRoot, cloud.Send); using var right = Client(rightRoot, cloud.Send);
        var snapshot = Snapshot(); var id = snapshot.Payload.Rows[0].Id;
        left.ResolveReminders(leftDevice, snapshot, await left.ReviewRemindersAsync(leftDevice, Profile, default), true);
        await left.SendRemindersAsync(leftDevice, Profile, default);
        right.ResolveReminders(rightDevice, snapshot, await right.ReviewRemindersAsync(rightDevice, Profile, default), false);
        left.SetReminderDone(leftDevice, Profile, id, true, left.GetReminders(leftDevice, Profile).LocalRevision);
        await left.SendRemindersAsync(leftDevice, Profile, default);
        right.SetReminderDone(rightDevice, Profile, id, false, right.GetReminders(rightDevice, Profile).LocalRevision);
        Assert.Equal(0, await right.SendRemindersAsync(rightDevice, Profile, default));
        Assert.True(right.GetReminders(rightDevice, Profile).NeedsReview);
        Assert.False(right.GetReminders(rightDevice, Profile).Snapshot!.Payload.Rows[0].Done);
        Assert.True(cloud.Snapshot!.Payload.Rows[0].Done);
        var review = await right.ReviewRemindersAsync(rightDevice, Profile, default);
        right.ResolveReminders(rightDevice, right.GetReminders(rightDevice, Profile).Snapshot!, review, false);
        Assert.True(right.GetReminders(rightDevice, Profile).Snapshot!.Payload.Rows[0].Done);
        Assert.True(Directory.EnumerateFiles(rightRoot, "*.json", SearchOption.AllDirectories).Count() >= 3);
        right.SetReminderDone(rightDevice, Profile, id, false, right.GetReminders(rightDevice, Profile).LocalRevision);
        await right.SendRemindersAsync(rightDevice, Profile, default);
        Assert.False(cloud.Snapshot.Payload.Rows[0].Done);
    }

    [Fact]
    public async Task Fresh_device_tombstone_can_stay_deleted_or_be_explicitly_restored()
    {
        var device = Connect(root); var cloud = new Cloud(clock); cloud.Delete();
        using var client = Client(root, cloud.Send); var local = Snapshot(true);
        var review = await client.ReviewRemindersAsync(device, Profile, default);
        Assert.True(review.Deleted);
        client.ResolveReminders(device, local, review, false);
        Assert.False(client.GetReminders(device, Profile).Enabled);
        Assert.Equal(0, await client.SendRemindersAsync(device, Profile, default));
        Assert.True(cloud.Deleted);
        client.ResolveReminders(device, local, await client.ReviewRemindersAsync(device, Profile, default), true);
        Assert.Equal(1, await client.SendRemindersAsync(device, Profile, default));
        Assert.False(cloud.Deleted);
        Assert.True(cloud.Snapshot!.Payload.Rows[0].Done);
    }

    [Fact]
    public async Task Account_change_during_download_cannot_adopt_another_owners_state()
    {
        var device = Connect(root); var entered = new TaskCompletionSource(); var release = new TaskCompletionSource();
        using var client = Client(root, async _ => { entered.SetResult(); await release.Task; return Reply(new { error = "not-found" }, HttpStatusCode.NotFound); });
        var pending = client.ReviewRemindersAsync(device, Profile, default);
        await entered.Task;
        var bob = device with { OwnerId = "fixtureBob", DeviceId = "otherDevice" };
        Vault(root).Replace(device, new(LauncherAccountVault.Format, bob, "other-synthetic-token"));
        release.SetResult();
        await Assert.ThrowsAsync<InvalidOperationException>(() => pending);
        Assert.False(client.GetReminders(bob, Profile).Enabled);
        Assert.Throws<InvalidOperationException>(() => client.ResolveReminders(device, Snapshot(), EmptyReview(device), true));
        Assert.Throws<InvalidOperationException>(() => client.ResolveReminders(bob, Snapshot(), EmptyReview(device), true));
    }

    [Fact]
    public void Owner_server_uid_and_new_periods_do_not_inherit_manual_done_implicitly()
    {
        var device = Connect(root);
        using var client = Client(root, _ => throw new InvalidOperationException("Unexpected request"));
        var snapshot = Snapshot(true);
        client.ResolveReminders(device, snapshot, EmptyReview(device), true);
        Assert.False(client.GetReminders(device, Profile with { Server = "prod_official_usa" }).Enabled);
        Assert.False(client.GetReminders(device, Profile with { Uid = "700000124" }).Enabled);
        var old = client.GetReminders(device, Profile);
        Assert.Throws<InvalidOperationException>(() => client.SetReminderDone(device, Profile, snapshot.Payload.Rows[0].Id, false, old.LocalRevision - 1));
        clock.Now = DateTimeOffset.FromUnixTimeMilliseconds(snapshot.Payload.Rows[0].End).AddMilliseconds(1);
        var next = Snapshot(true);
        var updated = client.RefreshReminderSchedule(device, next, old.LocalRevision);
        Assert.Single(updated.Snapshot!.Payload.Rows);
        Assert.False(updated.Snapshot.Payload.Rows[0].Done);
        Assert.Null(updated.Snapshot.Payload.Rows[0].ChangedAt);
        var bob = device with { OwnerId = "fixtureBob" };
        Vault(root).Replace(device, new(LauncherAccountVault.Format, bob, "other-synthetic-token"));
        Assert.False(client.GetReminders(bob, Profile).Enabled);
    }

    [Fact]
    public void Unknown_journal_versions_and_busy_file_lease_preserve_last_good_data()
    {
        var device = Connect(root); using var client = Client(root, _ => throw new InvalidOperationException("Unexpected request"));
        var snapshot = Snapshot(); var view = client.ResolveReminders(device, snapshot, EmptyReview(device), true);
        var state = Directory.EnumerateFiles(Path.Combine(root, "Accounts", "Reminders"), "*.json", SearchOption.AllDirectories)
            .Single(path => !path.Contains(Path.DirectorySeparatorChar + "Recovery" + Path.DirectorySeparatorChar));
        var bytes = File.ReadAllBytes(state);
        using (var lease = new FileStream(state + ".lock", FileMode.OpenOrCreate, FileAccess.Write, FileShare.None))
            Assert.Throws<IOException>(() => client.SetReminderDone(device, Profile, snapshot.Payload.Rows[0].Id, true, view.LocalRevision));
        Assert.Equal(bytes, File.ReadAllBytes(state));
        var future = System.Text.Encoding.UTF8.GetString(bytes).Replace("\"version\":1", "\"version\":2", StringComparison.Ordinal);
        File.WriteAllText(state, future);
        Assert.Throws<InvalidDataException>(() => client.GetReminders(device, Profile));
        Assert.Equal(future, File.ReadAllText(state));
    }

    [Fact]
    public void Recovery_quota_failure_preserves_the_original_pending_operation()
    {
        var device = Connect(root);
        using var client = Client(root, _ => throw new InvalidOperationException("Unexpected request"));
        var snapshot = Snapshot(true);
        var view = client.ResolveReminders(device, snapshot, EmptyReview(device), true);
        var journal = new LauncherReminderJournal(root, device.OwnerId, Profile, clock);
        var original = journal.Prepare();
        var state = Directory.EnumerateFiles(Path.Combine(root, "Accounts", "Reminders"), "*.json", SearchOption.AllDirectories)
            .Single(path => !path.Contains(Path.DirectorySeparatorChar + "Recovery" + Path.DirectorySeparatorChar));
        var before = File.ReadAllBytes(state);
        var folder = Path.Combine(Path.GetDirectoryName(state)!, "Recovery");
        for (var n = 1; n < 32; n++) File.WriteAllText(Path.Combine(folder, "synthetic-quota-" + n + ".json"), "{}");
        var review = EmptyReview(device) with { LocalRevision = view.LocalRevision };
        Assert.Throws<IOException>(() => client.ResolveReminders(device, snapshot, review, true));
        Assert.Equal(before, File.ReadAllBytes(state));
        Assert.Equal(JsonSerializer.Serialize(original, AccountReminderSyncRules.Json),
            JsonSerializer.Serialize(journal.Prepare(), AccountReminderSyncRules.Json));
        Assert.Equal(32, Directory.GetFiles(folder).Length);
    }

    public void Dispose() { if (Directory.Exists(root)) Directory.Delete(root, true); }
}
