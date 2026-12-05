using System.Text.Json;
using Nyx.Desktop.Core.AccountStatus;
using Nyx.Desktop.Infrastructure.AccountStatus;

namespace Nyx.Desktop.Tests.AccountStatus;

public sealed class AccountReminderTests
{
    private static readonly DateTimeOffset Start = DateTimeOffset.Parse("2026-12-01T04:00:00Z");
    private static readonly DateTimeOffset End = DateTimeOffset.Parse("2026-12-16T04:00:00Z");
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-12-04T10:00:00Z");
    private static readonly PublisherRoleBinding Binding = new("123456789", "os_euro");
    private static readonly AccountReminder Reminder = new("period-1", "Event", Start, End, Now, false, true);

    [Theory]
    [InlineData(-864000000001L, false)]
    [InlineData(-864000000000L, true)]
    [InlineData(-863999999999L, true)]
    [InlineData(-1L, true)]
    [InlineData(0L, false)]
    [InlineData(1L, false)]
    public void Urgency_uses_exact_24_hour_boundary_and_active_period(long ticksFromEnd, bool expected)
    {
        var current = End.AddTicks(ticksFromEnd);
        Assert.Equal(expected, AccountReminderProjection.IsDueSoon(Reminder, current, manuallyDone: false));
        Assert.False(AccountReminderProjection.IsDueSoon(Reminder, current, manuallyDone: true));
        Assert.False(AccountReminderProjection.IsDueSoon(Reminder with { Start = current.AddTicks(1) }, current, manuallyDone: false));
    }

    [Fact]
    public void Manual_done_suppresses_urgency_and_undo_restores_it_only_during_the_period()
    {
        using var root = new TestRoot();
        var store = new AccountReminderStore(root.Path);
        var key = AccountReminderProjection.MarkerKey(new string('a', 32), "gi", Binding, Reminder);
        var current = End.AddHours(-24);
        Assert.True(AccountReminderProjection.IsDueSoon(Reminder, current, store.IsDone(key, Reminder, current)));
        store.SetDone(key, Reminder, true, current);
        Assert.False(AccountReminderProjection.IsDueSoon(Reminder, current, store.IsDone(key, Reminder, current)));
        store.SetDone(key, Reminder, false, current);
        Assert.True(AccountReminderProjection.IsDueSoon(Reminder, current, store.IsDone(key, Reminder, current)));
        Assert.False(AccountReminderProjection.IsDueSoon(Reminder, End, store.IsDone(key, Reminder, End)));
    }

    [Theory]
    [InlineData("gi")]
    [InlineData("hsr")]
    [InlineData("zzz")]
    public void Periods_use_source_epochs_and_clear_flags_never_become_full_reward_claims(string game)
    {
        var role = Role(game, Now);
        var row = Assert.Single(AccountReminderProjection.Project(game, role, Now));
        Assert.False(row.Incomplete);
        Assert.True(row.ReportedClear);
        Assert.Equal(Start, row.Start);
        Assert.Equal(End, row.End);
        Assert.Empty(AccountReminderProjection.Project(game, role, Start.AddTicks(-1)));
        Assert.Empty(AccountReminderProjection.Project(game, role, End));
        var earlier = Assert.Single(AccountReminderProjection.Project(game, Role(game, Start.AddSeconds(-1)), Now));
        Assert.Null(earlier.ObservedAt);
        Assert.False(earlier.ReportedClear);
        var future = Assert.Single(AccountReminderProjection.Project(game, Role(game, Now.AddSeconds(1)), Now));
        Assert.Null(future.ObservedAt);
        Assert.False(future.ReportedClear);
    }

    [Fact]
    public void Manual_mark_is_scoped_to_owner_game_server_uid_and_cycle()
    {
        var slot = new string('a', 32);
        var key = AccountReminderProjection.MarkerKey(slot, "gi", Binding, Reminder);
        Assert.Equal(64, key.Length);
        Assert.NotEqual(key, AccountReminderProjection.MarkerKey(new string('b', 32), "gi", Binding, Reminder));
        Assert.NotEqual(key, AccountReminderProjection.MarkerKey(slot, "gi", Binding with { Server = "os_usa" }, Reminder));
        Assert.NotEqual(key, AccountReminderProjection.MarkerKey(slot, "gi", Binding with { RoleId = "987654321" }, Reminder));
        Assert.NotEqual(key, AccountReminderProjection.MarkerKey(slot, "gi", Binding, Reminder with { Id = "period-2" }));
        Assert.NotEqual(key, AccountReminderProjection.MarkerKey(slot, "hsr", new("123456789", "prod_official_eur"), Reminder));
        Assert.Throws<ArgumentException>(() => AccountReminderProjection.MarkerKey("", "gi", Binding, Reminder));
    }

    [Fact]
    public void Store_preserves_independent_marks_expires_periods_and_can_undo_without_identity_leaks()
    {
        using var root = new TestRoot();
        var store = new AccountReminderStore(root.Path);
        var key = AccountReminderProjection.MarkerKey(new string('a', 32), "gi", Binding, Reminder);
        Assert.False(store.IsDone(key, Reminder, Now));
        store.SetDone(key, Reminder, true, Now);
        Assert.True(new AccountReminderStore(root.Path).IsDone(key, Reminder, Now));
        Assert.False(store.IsDone(key, Reminder, Now.AddTicks(-1)));
        Assert.False(store.IsDone(key, Reminder, End));
        var text = File.ReadAllText(Path.Combine(root.Path, "Reminders", key + ".json"));
        Assert.DoesNotContain("123456789", text);
        Assert.DoesNotContain("os_euro", text);
        var secondKey = new string('b', 64);
        new AccountReminderStore(root.Path).SetDone(secondKey, Reminder, true, Now);
        store.SetDone(key, Reminder, false, Now);
        Assert.False(store.IsDone(key, Reminder, Now));
        Assert.True(store.IsDone(secondKey, Reminder, Now));
        Assert.Throws<InvalidOperationException>(() => store.SetDone(key, Reminder, true, End));
    }

    [Fact]
    public void Cleanup_preserves_unknown_files_and_future_schemas()
    {
        using var root = new TestRoot();
        var directory = Directory.CreateDirectory(Path.Combine(root.Path, "Reminders")).FullName;
        File.WriteAllText(Path.Combine(directory, "notes.json"), "{\"Version\":1,\"End\":\"2000-01-01T00:00:00Z\"}");
        File.WriteAllText(Path.Combine(directory, new string('c', 64) + ".json"), "{\"Version\":2,\"End\":\"2000-01-01T00:00:00Z\"}");
        var store = new AccountReminderStore(root.Path);
        store.SetDone(new string('b', 64), Reminder, true, Now);
        Assert.Equal(3, Directory.GetFiles(directory).Length);
        Assert.False(store.IsDone(new string('c', 64), Reminder, Now));
        Assert.Throws<InvalidDataException>(() => store.SetDone(new string('c', 64), Reminder, true, Now));
        Assert.Throws<InvalidDataException>(() => store.SetDone(new string('c', 64), Reminder, false, Now));
        Assert.Throws<ArgumentException>(() => store.SetDone("../escape", Reminder, true, Now));
    }

    private static HoyoLabGameBundleRole Role(string game, DateTimeOffset observed)
    {
        var time = new { startTimestamp = Start.ToUnixTimeSeconds().ToString(), endTimestamp = End.ToUnixTimeSeconds().ToString() };
        var gi = JsonSerializer.SerializeToElement(new
        {
            activities = new[] { new { id = 1, kind = "Event", name = "Event", time.startTimestamp, time.endTimestamp, finished = true } },
            @fixed = Array.Empty<object>(),
        });
        var hsr = JsonSerializer.SerializeToElement(new
        {
            activities = new[] { new { id = 1, kind = "Event", name = "Event", time, total = 100, progress = 100, finished = true } },
            challenges = Array.Empty<object>(),
        });
        var zzz = JsonSerializer.SerializeToElement(new
        {
            shiyu = new[] { new { zoneId = 1, startEpoch = time.startTimestamp, endEpoch = time.endTimestamp, passedFifth = true } },
        });
        return new(new(Binding, "Synthetic account", "Europe"), new(null, null, null, null, null, observed, observed, null), null, null,
            GenshinEvents: game == "gi" ? new(gi) : null, HsrEvents: game == "hsr" ? new(hsr) : null, ZzzEndgame: game == "zzz" ? new(zzz) : null);
    }

    private sealed class TestRoot : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "nyx-reminder-test-" + Guid.NewGuid().ToString("N"));
        public TestRoot() => Directory.CreateDirectory(Path);
        public void Dispose() => Directory.Delete(Path, true);
    }
}
