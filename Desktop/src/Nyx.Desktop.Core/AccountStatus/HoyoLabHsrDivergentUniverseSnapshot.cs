using System.Globalization;
using System.Text.Json;
using static Nyx.Desktop.Core.AccountStatus.HoyoLabSnapshotJson;

namespace Nyx.Desktop.Core.AccountStatus;

/// <summary>Complete qualified Divergent Universe recent-record windows, not lifetime history.</summary>
public sealed record HoyoLabHsrDivergentUniverseSnapshot(JsonElement Data)
{
    public override string ToString() => nameof(HoyoLabHsrDivergentUniverseSnapshot);
}

public static class HoyoLabHsrDivergentUniverseRules
{
    public const int MaximumRecordsPerWindow = 3;
    public const int MaximumRecords = 9;

    public static bool IsValid(HoyoLabHsrDivergentUniverseSnapshot? snapshot)
    {
        if (snapshot is null) return false;
        try
        {
            if (!Fields(snapshot.Data, "summary", "windows") || !Summary(snapshot.Data.GetProperty("summary"))) return false;
            var windows = snapshot.Data.GetProperty("windows");
            if (!Rows(windows, 3, Window) || windows.GetArrayLength() != 3) return false;
            return windows.EnumerateArray().Select(window => window.GetProperty("scope").GetString())
                .SequenceEqual(["ordinary", "current-week", "previous-week"])
                && windows.EnumerateArray().Any(window => window.GetProperty("records").GetArrayLength() > 0);
        }
        catch (Exception exception) when (exception is InvalidOperationException or FormatException or OverflowException)
        {
            return false;
        }
    }

    public static HoyoLabHsrDivergentUniverseSnapshot Normalize(HoyoLabHsrDivergentUniverseSnapshot snapshot) => new(snapshot.Data.Clone());

    public static bool ValuesEqual(HoyoLabHsrDivergentUniverseSnapshot? left, HoyoLabHsrDivergentUniverseSnapshot? right) =>
        left is null ? right is null : right is not null && JsonElement.DeepEquals(left.Data, right.Data);

    private static bool Info(JsonElement item) => Fields(item, "areaId", "exists", "level", "id")
        && Digits(item, "areaId") && Boolean(item, "exists") && Integer(item, "level") && Integer(item, "id")
        && (item.GetProperty("exists").GetBoolean()
            ? item.GetProperty("areaId").GetString() != "0" && item.GetProperty("id").GetDouble() > 0
            : item.GetProperty("areaId").GetString() == "0" && item.GetProperty("id").GetDouble() == 0 && item.GetProperty("level").GetDouble() == 0);

    private static bool Brief(JsonElement item) => Fields(item, "title", "info") && Text(item, "title", 0, 256)
        && Info(item.GetProperty("info"));

    private static bool Season(JsonElement item) => Fields(item, "id", "level", "name") && Digits(item, "id", true)
        && Digits(item, "level") && Text(item, "name", 1, 256);

    private static bool Summary(JsonElement item) => Fields(item, "seasonLevel", "weeklyScore", "weeklyMaximum", "possibilityProgress",
            "skillTreeActivated", "seasonTasks", "seasonTaskMaximum", "normalBrief", "weeklyBrief", "finishedWeekly", "experienceFull",
            "titanTotal", "titanCurrent", "seasons", "possibilityTotal", "possibilityFinished")
        && Digits(item, "seasonLevel") && Digits(item, "weeklyScore") && Digits(item, "weeklyMaximum") && Digits(item, "possibilityProgress")
        && Digits(item, "skillTreeActivated") && Digits(item, "seasonTasks") && Digits(item, "seasonTaskMaximum")
        && Brief(item.GetProperty("normalBrief")) && Brief(item.GetProperty("weeklyBrief"))
        && Boolean(item, "finishedWeekly") && Boolean(item, "experienceFull") && Digits(item, "titanTotal") && Digits(item, "titanCurrent")
        && Rows(item.GetProperty("seasons"), 128, Season, "id") && Digits(item, "possibilityTotal") && Digits(item, "possibilityFinished");

    private static bool Window(JsonElement item)
    {
        if (!Fields(item, "scope", "challengeId", "name", "effects", "attempts", "records") || !Text(item, "scope", 1, 32)
            || !Digits(item, "challengeId") || !Text(item, "name", 0, 256) || !Digits(item, "attempts")
            || !Strings(item.GetProperty("effects"), 128, 8192) || !Rows(item.GetProperty("records"), MaximumRecordsPerWindow, Record)) return false;
        return item.GetProperty("scope").GetString() switch
        {
            "ordinary" => item.GetProperty("challengeId").GetString() == "0" && item.GetProperty("name").GetString() == ""
                && item.GetProperty("effects").GetArrayLength() == 0,
            "current-week" or "previous-week" => item.GetProperty("challengeId").GetString() != "0",
            _ => false,
        };
    }

    private static bool Record(JsonElement item)
    {
        if (!Fields(item, "sourceTime", "characters", "paths", "blessings", "curios", "weightedCurios", "equations", "easyMode", "mode", "info", "mask", "waypoints")
            || !Text(item, "sourceTime", 19, 19)
            || !DateTime.TryParseExact(item.GetProperty("sourceTime").GetString(), "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)
            || !Rows(item.GetProperty("characters"), 8, Character, "id") || item.GetProperty("characters").GetArrayLength() == 0
            || !Rows(item.GetProperty("paths"), 32, Path, "id") || !Rows(item.GetProperty("blessings"), 32, Blessings)
            || !Rows(item.GetProperty("curios"), 256, Curio, "id") || !Rows(item.GetProperty("weightedCurios"), 256, Curio, "id")
            || !Rows(item.GetProperty("equations"), 128, Equation, "id") || !Integer(item, "easyMode")
            || !Text(item, "mode", 1, 64) || item.GetProperty("mode").GetString() is not ("rankModePractise" or "rankModeRank")
            || !Info(item.GetProperty("info")) || !item.GetProperty("info").GetProperty("exists").GetBoolean()
            || !Mask(item.GetProperty("mask")) || !Rows(item.GetProperty("waypoints"), 128, Waypoint, "id")) return false;
        var paths = item.GetProperty("paths").EnumerateArray().ToArray();
        var groups = item.GetProperty("blessings").EnumerateArray().ToArray();
        var ids = new HashSet<double>();
        return paths.Length == groups.Length && groups.All(group =>
            ids.Add(group.GetProperty("path").GetProperty("id").GetDouble())
            && paths.Any(path => JsonElement.DeepEquals(path, group.GetProperty("path"))));
    }

    private static bool Character(JsonElement item) => Fields(item, "id", "level", "rarity", "element", "eidolons", "trial")
        && Integer(item, "id", 1) && Integer(item, "level", 1, 100) && Integer(item, "rarity", 4, 5)
        && Text(item, "element", 1, 64) && item.GetProperty("element").GetString() is "physical" or "fire" or "ice" or "lightning" or "wind" or "quantum" or "imaginary"
        && Integer(item, "eidolons", 0, 6) && Boolean(item, "trial");

    private static bool Path(JsonElement item) => Fields(item, "id", "name", "count")
        && Integer(item, "id", 1) && Text(item, "name", 1, 256) && Integer(item, "count");

    private static bool Blessing(JsonElement item) => Fields(item, "id", "name", "upgraded", "rank")
        && Integer(item, "id", 1) && Text(item, "name", 1, 256) && Boolean(item, "upgraded") && Integer(item, "rank");

    private static bool Blessings(JsonElement item) => Fields(item, "path", "items") && Path(item.GetProperty("path"))
        && Rows(item.GetProperty("items"), 512, Blessing, "id")
        && item.GetProperty("path").GetProperty("count").GetDouble() == item.GetProperty("items").GetArrayLength();

    private static bool Curio(JsonElement item) => Fields(item, "id", "name", "rank")
        && Integer(item, "id", 1) && Text(item, "name", 1, 256) && Integer(item, "rank");

    private static bool Equation(JsonElement item) => Fields(item, "id", "name", "category")
        && Digits(item, "id", true) && Text(item, "name", 1, 256) && Digits(item, "category");

    private static bool Mask(JsonElement item) => item.ValueKind == JsonValueKind.Null
        || Fields(item, "id", "level", "name", "description") && Digits(item, "id", true) && Integer(item, "level")
        && Text(item, "name", 1, 256) && Text(item, "description", 0, 8192);

    private static bool Waypoint(JsonElement item) => Fields(item, "id", "type", "level", "name", "attributes", "background")
        && Digits(item, "id", true) && Digits(item, "type") && Integer(item, "level") && Text(item, "name", 1, 256)
        && Strings(item.GetProperty("attributes"), 128, 20, digits: true) && Digits(item, "background");

    private static bool Digits(JsonElement item, string name, bool positive = false) => Text(item, name, 1, 20)
        && Unsigned(item.GetProperty(name).GetString()!, positive);

    private static bool Unsigned(string value, bool positive) => value.Length > 0 && value.All(char.IsAsciiDigit)
        && (value.Length == 1 || value[0] != '0') && (!positive || value != "0");

    private static bool Strings(JsonElement rows, int maximum, int maximumLength, bool digits = false)
    {
        if (rows.ValueKind != JsonValueKind.Array || rows.GetArrayLength() > maximum) return false;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var value in rows.EnumerateArray())
        {
            if (value.ValueKind != JsonValueKind.String || value.GetString() is not { } text || text.Length > maximumLength
                || text != text.Trim() || text.EnumerateRunes().Any(static rune => System.Text.Rune.GetUnicodeCategory(rune) is
                    System.Globalization.UnicodeCategory.Control or System.Globalization.UnicodeCategory.Format
                    or System.Globalization.UnicodeCategory.LineSeparator or System.Globalization.UnicodeCategory.ParagraphSeparator)
                || digits && (!Unsigned(text, true) || !seen.Add(text))) return false;
        }
        return true;
    }

    private static bool Rows(JsonElement items, int maximum, Func<JsonElement, bool> validate, string? identity = null)
    {
        if (items.ValueKind != JsonValueKind.Array || items.GetArrayLength() > maximum) return false;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        return items.EnumerateArray().All(item => validate(item) && (identity is null || seen.Add(
            item.GetProperty(identity).ValueKind == JsonValueKind.Number
                ? item.GetProperty(identity).GetDouble().ToString("R", CultureInfo.InvariantCulture)
                : item.GetProperty(identity).GetString()!)));
    }
}
