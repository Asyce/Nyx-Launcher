using System.Globalization;
using System.Diagnostics.CodeAnalysis;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Nyx.Desktop.Core.AccountStatus;

public sealed record AccountReminderProfile(string Game, string Server, string Uid)
{
    public override string ToString() => nameof(AccountReminderProfile);
}
public sealed record AccountReminderSyncRow(string Id, string Name, long Start, long End, long? ObservedAt,
    string State, bool ReportedClear, bool Done, long? ChangedAt)
{
    public override string ToString() => nameof(AccountReminderSyncRow);
}
public sealed record AccountReminderSyncPayload(string Format, IReadOnlyList<AccountReminderSyncRow> Rows)
{
    public override string ToString() => nameof(AccountReminderSyncPayload);
}
public sealed record AccountReminderSyncSnapshot(int Format, AccountReminderProfile Profile, string Kind,
    string Source, string Completeness, string ObservedAt, AccountReminderSyncPayload Payload)
{
    public override string ToString() => nameof(AccountReminderSyncSnapshot);
}

public static partial class AccountReminderSyncRules
{
    public const string Format = "nyx-reminders-v1";
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = false,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow,
    };

    public static string PeriodId(AccountReminder reminder)
    {
        using var id = JsonDocument.Parse(reminder.Id);
        var value = id.RootElement;
        return JsonSerializer.Serialize(new object[] { value[0].GetString()!, value[1].GetString()!,
            reminder.Start.ToUnixTimeMilliseconds(), reminder.End.ToUnixTimeMilliseconds() }, Json);
    }

    public static AccountReminderSyncSnapshot FromLocal(AccountReminderProfile profile,
        IReadOnlyList<AccountReminder> reminders, Func<AccountReminder, bool> done, DateTimeOffset now)
    {
        var rows = reminders.Select(row =>
        {
            var marked = done(row);
            return new AccountReminderSyncRow(PeriodId(row), row.Name,
                row.Start.ToUnixTimeMilliseconds(), row.End.ToUnixTimeMilliseconds(), row.ObservedAt?.ToUnixTimeMilliseconds(),
                row.Incomplete ? "incomplete" : "unknown", row.ReportedClear, marked, marked ? now.ToUnixTimeMilliseconds() : null);
        }).ToArray();
        return Validate(new(1, profile, "reminders", "launcher", "unknown", now.ToString("O"), new(Format, rows)), now);
    }

    public static AccountReminderSyncSnapshot SetDone(AccountReminderSyncSnapshot snapshot, string id, bool done, DateTimeOffset now)
    {
        Validate(snapshot, now);
        var current = snapshot.Payload.Rows.SingleOrDefault(row => row.Id == id);
        var at = now.ToUnixTimeMilliseconds();
        Require(current is not null && at >= current.Start && at < current.End);
        var observed = DateTimeOffset.Parse(snapshot.ObservedAt, CultureInfo.InvariantCulture);
        return Validate(snapshot with
        {
            ObservedAt = (observed > now ? observed : now).ToString("O"),
            Payload = snapshot.Payload with
            {
                Rows = snapshot.Payload.Rows.Select(row => row.Id == id ? row with { Done = done, ChangedAt = at } : row).ToArray(),
            }
        }, now);
    }

    public static bool IsDone(AccountReminderSyncRow row, DateTimeOffset now) => row.Done
        && row.ChangedAt <= now.ToUnixTimeMilliseconds() && now.ToUnixTimeMilliseconds() >= row.Start
        && now.ToUnixTimeMilliseconds() < row.End;

    public static IReadOnlyList<AccountReminder> Project(AccountReminderSyncSnapshot snapshot, DateTimeOffset now) =>
        Validate(snapshot, now).Payload.Rows.Where(row => now.ToUnixTimeMilliseconds() >= row.Start && now.ToUnixTimeMilliseconds() < row.End)
            .Select(row => new AccountReminder(row.Id, row.Name, DateTimeOffset.FromUnixTimeMilliseconds(row.Start),
                DateTimeOffset.FromUnixTimeMilliseconds(row.End), row.ObservedAt is { } at && at <= now.ToUnixTimeMilliseconds()
                    ? DateTimeOffset.FromUnixTimeMilliseconds(at) : null,
                row.ObservedAt <= now.ToUnixTimeMilliseconds() && row.State == "incomplete",
                row.ObservedAt <= now.ToUnixTimeMilliseconds() && row.ReportedClear))
            .OrderBy(row => row.End).ThenBy(row => row.Name, StringComparer.Ordinal).ToArray();

    public static AccountReminderSyncSnapshot Parse(JsonElement value, DateTimeOffset now)
    {
        Exact(value, "format", "profile", "kind", "source", "completeness", "observedAt", "payload");
        Exact(value.GetProperty("profile"), "game", "server", "uid");
        var payload = value.GetProperty("payload");
        Exact(payload, "format", "rows");
        Require(payload.GetProperty("rows").ValueKind == JsonValueKind.Array);
        foreach (var row in payload.GetProperty("rows").EnumerateArray())
            Exact(row, "id", "name", "start", "end", "observedAt", "state", "reportedClear", "done", "changedAt");
        return Validate(value.Deserialize<AccountReminderSyncSnapshot>(Json) ?? throw new InvalidDataException("Invalid reminders."), now);
    }

    public static AccountReminderSyncSnapshot Validate(AccountReminderSyncSnapshot value, DateTimeOffset now)
    {
        Require(value is { Format: 1, Kind: "reminders", Completeness: "unknown" }
            && value.Source is "launcher" or "file" or "legacy"
            && value.Profile is { Game: "gi" or "hsr" or "zzz" } && ServerPattern().IsMatch(value.Profile.Server)
            && UidPattern().IsMatch(value.Profile.Uid) && value.Payload is { Format: Format, Rows: not null }
            && value.Payload.Rows.Count <= 512);
        Require(DateTimeOffset.TryParse(value.ObservedAt, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var observed)
            && observed <= now.AddMinutes(1));
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in value.Payload.Rows)
        {
            Require(row is not null && row.Id is { Length: > 0 and <= 256 } && seen.Add(row.Id)
                && row.Name is { Length: > 0 and <= 256 } && Epoch(row.Start) && Epoch(row.End) && row.Start < row.End
                && row.State is "unknown" or "incomplete");
            using var parsed = JsonDocument.Parse(row.Id);
            var id = parsed.RootElement;
            Require(id.ValueKind == JsonValueKind.Array && id.GetArrayLength() == 4
                && id[0].ValueKind == JsonValueKind.String && id[1].ValueKind == JsonValueKind.String
                && KindPattern().IsMatch(id[0].GetString()!) && id[0].GetString()!.StartsWith(value.Profile.Game + ":", StringComparison.Ordinal)
                && UidPattern().IsMatch(id[1].GetString()!) && id[2].GetInt64() == row.Start && id[3].GetInt64() == row.End);
            Require(row.Id == JsonSerializer.Serialize(new object[] { id[0].GetString()!, id[1].GetString()!, row.Start, row.End }, Json));
            bool Timestamp(long? at) => at is null || Epoch(at.Value) && at >= row.Start && at < row.End
                && at <= observed.ToUnixTimeMilliseconds() && at <= now.AddMinutes(1).ToUnixTimeMilliseconds();
            Require(Timestamp(row.ObservedAt) && Timestamp(row.ChangedAt)
                && (row.ObservedAt is not null || row.State == "unknown" && !row.ReportedClear)
                && (!row.Done || row.ChangedAt is not null));
        }
        return value;
    }

    private static bool Epoch(long value) => value is > 0 and <= 253402300799000L;
    private static void Require([DoesNotReturnIf(false)] bool condition) { if (!condition) throw new InvalidDataException("Invalid reminder snapshot."); }
    private static void Exact(JsonElement value, params string[] names) => Require(value.ValueKind == JsonValueKind.Object
        && value.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal).SequenceEqual(names.Order(StringComparer.Ordinal)));
    [GeneratedRegex("^[a-z0-9_]{1,32}$", RegexOptions.CultureInvariant)] private static partial Regex ServerPattern();
    [GeneratedRegex("^[0-9]{1,20}$", RegexOptions.CultureInvariant)] private static partial Regex UidPattern();
    [GeneratedRegex("^[A-Za-z0-9:_-]{1,128}$", RegexOptions.CultureInvariant)] private static partial Regex KindPattern();
}
