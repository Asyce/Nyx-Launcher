using System.Text.Json;
using static Nyx.Desktop.Core.AccountStatus.HoyoLabSnapshotJson;

namespace Nyx.Desktop.Core.AccountStatus;

/// <summary>The official overview, latest five boss clearances and latest three period records.</summary>
public sealed record HoyoLabHsrArbitrationSnapshot(JsonElement Data)
{
    public override string ToString() => nameof(HoyoLabHsrArbitrationSnapshot);
}

public static class HoyoLabHsrArbitrationRules
{
    public const int MaximumBossClearances = 5;
    public const int MaximumRecentPeriods = 3;

    public static bool IsValid(HoyoLabHsrArbitrationSnapshot? snapshot)
    {
        if (snapshot is null) return false;
        try
        {
            var data = snapshot.Data;
            return Fields(data, "overview", "bossClearances", "recentPeriods")
                && Scope(data.GetProperty("overview"), 1, bossOnly: false)
                && Scope(data.GetProperty("bossClearances"), MaximumBossClearances, bossOnly: true)
                && Scope(data.GetProperty("recentPeriods"), MaximumRecentPeriods, bossOnly: false, nullableBest: true);
        }
        catch (Exception exception) when (exception is InvalidOperationException or FormatException or OverflowException)
        {
            return false;
        }
    }

    public static HoyoLabHsrArbitrationSnapshot Normalize(HoyoLabHsrArbitrationSnapshot snapshot) => new(snapshot.Data.Clone());

    public static bool ValuesEqual(HoyoLabHsrArbitrationSnapshot? left, HoyoLabHsrArbitrationSnapshot? right) =>
        left is null ? right is null : right is not null && JsonElement.DeepEquals(left.Data, right.Data);

    private static bool Scope(JsonElement item, int maximum, bool bossOnly, bool nullableBest = false)
    {
        if (!Fields(item, "records", "hasMoreBossRecords", "best") || !Boolean(item, "hasMoreBossRecords")
            || !(nullableBest && item.GetProperty("best").ValueKind == JsonValueKind.Null || Best(item.GetProperty("best")))
            || !Rows(item.GetProperty("records"), maximum, row => Record(row, bossOnly))) return false;
        var records = item.GetProperty("records");
        // Empty/unavailable templates have not been qualified; they must not replace a good copy.
        if (records.GetArrayLength() == 0) return false;
        var identities = new HashSet<string>(StringComparer.Ordinal);
        return records.EnumerateArray().All(row => identities.Add(bossOnly
            ? row.GetProperty("bossRecord").GetProperty("recordKey").GetString()!
            : Number(row.GetProperty("group"), "id").ToString(System.Globalization.CultureInfo.InvariantCulture)));
    }

    private static bool Best(JsonElement item) =>
        Fields(item, "battles", "knightStars", "bossStars", "medalType")
        && Integer(item, "battles") && Integer(item, "knightStars") && Integer(item, "bossStars")
        && Text(item, "medalType", 0, 64);

    private static bool Record(JsonElement item, bool bossOnly)
    {
        if (!Fields(item, "group", "boss", "knights", "hasRecord", "battles", "bossRecord", "knightRecords", "bossStars", "knightStars")
            || !Group(item.GetProperty("group")) || !Boss(item.GetProperty("boss"))
            || !Rows(item.GetProperty("knights"), 3, Knight, "id")
            || !Boolean(item, "hasRecord") || !item.GetProperty("hasRecord").GetBoolean()
            || !Integer(item, "battles") || !Integer(item, "bossStars") || !Integer(item, "knightStars")
            || !BossRecord(item.GetProperty("bossRecord"), bossOnly)
            || !Rows(item.GetProperty("knightRecords"), 3, KnightRecord, "id")) return false;
        var bossRecordId = Number(item.GetProperty("bossRecord"), "id");
        // A populated official boss record can carry the zero maze sentinel.
        if (bossRecordId != 0 && Number(item.GetProperty("boss"), "id") != bossRecordId) return false;
        var knights = item.GetProperty("knights");
        var knightRecords = item.GetProperty("knightRecords");
        if (bossOnly && (knights.GetArrayLength() != 0 || knightRecords.GetArrayLength() != 0)) return false;
        var ids = knights.EnumerateArray().Select(row => Number(row, "id")).ToHashSet();
        return knightRecords.EnumerateArray().All(row => ids.Contains(Number(row, "id")));
    }

    private static bool Group(JsonElement item) =>
        Fields(item, "id", "start", "end", "status", "name", "gameVersion") && Integer(item, "id", 1)
        && Calendar(item.GetProperty("start")) && Calendar(item.GetProperty("end"))
        && Text(item, "status", 1, 64) && Text(item, "name", 0, 256) && Text(item, "gameVersion", 1, 64);

    private static bool Boss(JsonElement item) => Fields(item, "id", "name", "hardModeName")
        && Integer(item, "id", 1) && Text(item, "name", 1, 256) && Text(item, "hardModeName", 0, 256);

    private static bool Knight(JsonElement item) => Fields(item, "id", "name", "monsterName")
        && Integer(item, "id", 1) && Text(item, "name", 1, 256) && Text(item, "monsterName", 1, 256);

    private static bool BossRecord(JsonElement item, bool requireKey) =>
        Fields(item, "id", "hasRecord", "time", "avatars", "buff", "hardMode", "rounds", "stars", "colorMedal", "medalType", "recordKey")
        && Integer(item, "id") && Boolean(item, "hasRecord") && item.GetProperty("hasRecord").GetBoolean()
        && Calendar(item.GetProperty("time")) && Rows(item.GetProperty("avatars"), 4, Avatar, "id")
        && item.GetProperty("avatars").GetArrayLength() > 0 && Buff(item.GetProperty("buff"))
        && Boolean(item, "hardMode") && Integer(item, "rounds") && Integer(item, "stars")
        && Boolean(item, "colorMedal") && Text(item, "medalType", 0, 64)
        && Text(item, "recordKey", requireKey ? 1 : 0, 256);

    private static bool KnightRecord(JsonElement item)
    {
        if (!Fields(item, "id", "hasRecord", "time", "avatars", "rounds", "stars", "fast")
            || !Integer(item, "id", 1) || !Boolean(item, "hasRecord") || !item.GetProperty("hasRecord").GetBoolean()
            || !Boolean(item, "fast") || !Integer(item, "rounds") || !Integer(item, "stars")
            || !Rows(item.GetProperty("avatars"), 4, Avatar, "id")) return false;
        var fast = item.GetProperty("fast").GetBoolean();
        return Calendar(item.GetProperty("time"), nullable: fast)
            && (fast || item.GetProperty("avatars").GetArrayLength() > 0);
    }

    private static bool Avatar(JsonElement item) =>
        Fields(item, "id", "level", "rarity", "rank", "element", "returnAssist")
        && Integer(item, "id", 1) && Integer(item, "level", 1, 100) && Integer(item, "rarity", 1, 5)
        && Integer(item, "rank", 0, 6) && Text(item, "element", 1, 64) && Boolean(item, "returnAssist");

    private static bool Buff(JsonElement item) => Fields(item, "id", "name", "description")
        && Integer(item, "id", 1) && Text(item, "name", 1, 256) && Text(item, "description", 0, 8192);

    private static bool Calendar(JsonElement item, bool nullable = false) => nullable && item.ValueKind == JsonValueKind.Null
        || Fields(item, "year", "month", "day", "hour", "minute")
        && Integer(item, "year", 1, 9999) && Integer(item, "month", 1, 12) && Integer(item, "day", 1, 31)
        && Integer(item, "hour", 0, 23) && Integer(item, "minute", 0, 59)
        && Number(item, "day") <= DateTime.DaysInMonth(Number(item, "year"), Number(item, "month"));

    private static int Number(JsonElement item, string name) => (int)item.GetProperty(name).GetDouble();

    private static bool Rows(JsonElement items, int maximum, Func<JsonElement, bool> validate, string? identity = null)
    {
        if (items.ValueKind != JsonValueKind.Array || items.GetArrayLength() > maximum) return false;
        var seen = new HashSet<int>();
        return items.EnumerateArray().All(item => validate(item) && (identity is null || seen.Add(Number(item, identity))));
    }
}
