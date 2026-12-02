using System.Globalization;
using System.Text.Json;
using static Nyx.Desktop.Core.AccountStatus.HoyoLabSnapshotJson;

namespace Nyx.Desktop.Core.AccountStatus;

/// <summary>HoYoLAB Currency Wars summary and its ten most recent stage-clear records.</summary>
public sealed record HoyoLabHsrCurrencyWarsSnapshot(JsonElement Data)
{
    public override string ToString() => nameof(HoyoLabHsrCurrencyWarsSnapshot);
}

public static class HoyoLabHsrCurrencyWarsRules
{
    public const int MaximumRecords = 10;

    public static bool IsValid(HoyoLabHsrCurrencyWarsSnapshot? snapshot)
    {
        if (snapshot is null) return false;
        try
        {
            return Fields(snapshot.Data, "summary", "records")
                && Summary(snapshot.Data.GetProperty("summary"))
                && Rows(snapshot.Data.GetProperty("records"), MaximumRecords, Record)
                && snapshot.Data.GetProperty("records").GetArrayLength() > 0;
        }
        catch (Exception exception) when (exception is InvalidOperationException or FormatException or OverflowException)
        {
            return false;
        }
    }

    public static HoyoLabHsrCurrencyWarsSnapshot Normalize(HoyoLabHsrCurrencyWarsSnapshot snapshot) => new(snapshot.Data.Clone());

    public static bool ValuesEqual(HoyoLabHsrCurrencyWarsSnapshot? left, HoyoLabHsrCurrencyWarsSnapshot? right) =>
        left is null ? right is null : right is not null && JsonElement.DeepEquals(left.Data, right.Data);

    private static bool Division(JsonElement item) => Fields(item, "level", "name", "nameWithNumber", "promotion")
        && Digits(item, "level") && Text(item, "name", 0, 256) && Text(item, "nameWithNumber", 0, 256)
        && Boolean(item, "promotion");

    private static bool Summary(JsonElement item) =>
        Fields(item, "division", "seasonLevel", "weeklyScore", "weeklyMaximum", "unlocked", "hasPlayed",
            "handbookProgress", "traitProgress", "quests", "questMaximum", "pastSeasons")
        && Division(item.GetProperty("division")) && Digits(item, "seasonLevel")
        && Digits(item, "weeklyScore") && Digits(item, "weeklyMaximum")
        && Boolean(item, "unlocked") && item.GetProperty("unlocked").GetBoolean()
        && Boolean(item, "hasPlayed") && item.GetProperty("hasPlayed").GetBoolean()
        && Digits(item, "handbookProgress") && Digits(item, "traitProgress")
        && Digits(item, "quests") && Digits(item, "questMaximum")
        && Rows(item.GetProperty("pastSeasons"), 128, Season, "id");

    private static bool Season(JsonElement item) => Fields(item, "id", "level", "divisionLevel", "divisionName")
        && Digits(item, "id", positive: true) && Digits(item, "level") && Digits(item, "divisionLevel")
        && Text(item, "divisionName", 0, 256);

    private static bool Record(JsonElement item) => Fields(item, "type", "brief", "lineup")
        && Text(item, "type", 1, 64) && item.GetProperty("type").GetString() is "ArchiveTypeNormal" or "ArchiveTypeHard"
        && Brief(item.GetProperty("brief")) && Lineup(item.GetProperty("lineup"));

    private static bool Brief(JsonElement item) =>
        Fields(item, "sourceTime", "unixSeconds", "rank", "remainingHp", "totalCurrency", "lineupValue", "division")
        && Text(item, "sourceTime", 19, 19)
        && DateTime.TryParseExact(item.GetProperty("sourceTime").GetString(), "yyyy-MM-dd HH:mm:ss",
            CultureInfo.InvariantCulture, DateTimeStyles.None, out _)
        && Digits(item, "unixSeconds", positive: true)
        && long.TryParse(item.GetProperty("unixSeconds").GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out var seconds)
        && seconds <= 253402300799 && Text(item, "rank", 1, 64)
        && Digits(item, "remainingHp") && Digits(item, "totalCurrency") && Digits(item, "lineupValue")
        && Division(item.GetProperty("division"));

    private static bool Lineup(JsonElement item)
    {
        if (!Fields(item, "front", "back", "portals", "augments", "traits", "damage", "spotlights")
            || !Rows(item.GetProperty("front"), 32, RosterRole) || item.GetProperty("front").GetArrayLength() == 0
            || !Rows(item.GetProperty("back"), 32, RosterRole)
            || !Rows(item.GetProperty("portals"), 32, Named, "id")
            || !Rows(item.GetProperty("augments"), 32, Augment, "id")
            || !Rows(item.GetProperty("traits"), 128, Trait, "id")
            || !Rows(item.GetProperty("damage"), 256, Damage)
            || !Rows(item.GetProperty("spotlights"), 32, Spotlight)) return false;
        var roles = item.GetProperty("front").EnumerateArray().Concat(item.GetProperty("back").EnumerateArray()).ToArray();
        var roleIds = roles.Select(row => row.GetProperty("id").GetString()).ToHashSet(StringComparer.Ordinal);
        var positions = roles.Select(row => row.GetProperty("position").GetString()).ToHashSet(StringComparer.Ordinal);
        if (roleIds.Count != roles.Length || positions.Count != roles.Length) return false;
        var traitIds = item.GetProperty("traits").EnumerateArray()
            .Select(row => row.GetProperty("id").GetString()).ToHashSet(StringComparer.Ordinal);
        var damageIds = new HashSet<(string?, string?)>();
        return item.GetProperty("damage").EnumerateArray().All(row =>
            damageIds.Add((row.GetProperty("type").GetString(), row.GetProperty("id").GetString()))
            && (row.GetProperty("type").GetString() == "DamageTypeRole" ? roleIds : traitIds).Contains(row.GetProperty("id").GetString()));
        // A spotlight may name a roster entity absent from the final lineup. Preserve its ID without inventing a team member.
    }

    private static bool RosterRole(JsonElement item) =>
        Fields(item, "id", "avatarId", "stars", "rarity", "trial", "upgraded", "equipment", "position", "type", "name", "projection")
        && Digits(item, "id", positive: true) && Digits(item, "avatarId") && Digits(item, "stars") && Digits(item, "rarity")
        && Boolean(item, "trial") && Boolean(item, "upgraded") && Boolean(item, "projection")
        && Digits(item, "position") && Text(item, "type", 1, 64)
        && item.GetProperty("type").GetString() is "ArchiveRoleTypeNormal" or "ArchiveRoleTypeNpc"
        && (item.GetProperty("type").GetString() != "ArchiveRoleTypeNormal" || item.GetProperty("avatarId").GetString() != "0")
        && Text(item, "name", 1, 256) && Rows(item.GetProperty("equipment"), 32, Equipment);

    // Repeated equipment IDs are legitimate equipped copies, not duplicate records.
    private static bool Equipment(JsonElement item) => Fields(item, "id", "category", "name")
        && Digits(item, "id", positive: true) && Text(item, "category", 0, 64) && Text(item, "name", 0, 256);

    private static bool Named(JsonElement item) => Fields(item, "id", "name")
        && Digits(item, "id", positive: true) && Text(item, "name", 1, 256);

    private static bool Augment(JsonElement item) => Fields(item, "id", "name", "quality")
        && Digits(item, "id", positive: true) && Text(item, "name", 1, 256) && Digits(item, "quality");

    private static bool Trait(JsonElement item) => Fields(item, "id", "name", "count", "quality", "type")
        && Digits(item, "id", positive: true) && Text(item, "name", 1, 256)
        && Digits(item, "count") && Digits(item, "quality") && Digits(item, "type");

    private static bool Damage(JsonElement item) => Fields(item, "type", "id", "amount")
        && Text(item, "type", 1, 64) && item.GetProperty("type").GetString() is "DamageTypeRole" or "DamageTypeTrait"
        && Digits(item, "id", positive: true) && Text(item, "amount", 1, 64) && Decimal(item.GetProperty("amount").GetString()!);

    private static bool Spotlight(JsonElement item) => Fields(item, "id", "rosterId", "name", "description")
        && Digits(item, "id", positive: true) && Digits(item, "rosterId", positive: true)
        && Text(item, "name", 1, 256) && Text(item, "description", 0, 8192);

    private static bool Digits(JsonElement item, string name, bool positive = false) =>
        Text(item, name, 1, 20) && Unsigned(item.GetProperty(name).GetString()!)
        && (!positive || item.GetProperty(name).GetString() != "0");

    private static bool Unsigned(string value) => value.Length > 0 && value.All(char.IsAsciiDigit)
        && (value.Length == 1 || value[0] != '0');

    private static bool Decimal(string value)
    {
        var parts = value.Split('.');
        return parts.Length is 1 or 2 && Unsigned(parts[0])
            && (parts.Length == 1 || parts[1].Length is > 0 and <= 32 && parts[1].All(char.IsAsciiDigit));
    }

    private static bool Rows(JsonElement items, int maximum, Func<JsonElement, bool> validate, string? identity = null)
    {
        if (items.ValueKind != JsonValueKind.Array || items.GetArrayLength() > maximum) return false;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        return items.EnumerateArray().All(item => validate(item)
            && (identity is null || seen.Add(item.GetProperty(identity).GetString()!)));
    }
}
