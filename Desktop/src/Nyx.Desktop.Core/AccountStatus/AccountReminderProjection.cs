using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Nyx.Desktop.Core.AccountStatus;

public sealed record AccountReminder(string Id, string Name, DateTimeOffset Start, DateTimeOffset End,
    DateTimeOffset? ObservedAt, bool Incomplete, bool ReportedClear)
{
    public override string ToString() => nameof(AccountReminder);
}

public static class AccountReminderProjection
{
    public static bool IsDueSoon(AccountReminder reminder, DateTimeOffset now, bool manuallyDone) =>
        !manuallyDone && now >= reminder.Start && now < reminder.End
        && reminder.End - now <= TimeSpan.FromHours(24);

    // Saved legacy calendars do not establish all reward tiers. A clear flag is
    // retained separately and never converted into verified full completion.
    public static IReadOnlyList<AccountReminder> Project(string game, HoyoLabGameBundleRole role, DateTimeOffset now)
    {
        var result = new List<AccountReminder>();
        if (game == "gi" && role.GenshinEvents is { } gi)
        {
            foreach (var item in Rows(gi.Data, "activities").Concat(Rows(gi.Data, "fixed")))
            {
                var abyss = Get(item, "abyss");
                var belowMaximum = Flag(abyss, "unlocked") && Flag(abyss, "hasData")
                    && Number(abyss, "maximumStars") > 0 && Number(abyss, "stars") < Number(abyss, "maximumStars");
                Add("gi:" + Text(item, "kind"), Text(item, "id"), Text(item, "name"), item,
                    role.Observations.Events, belowMaximum || IsFalse(item, "finished"), Flag(item, "finished"));
            }
        }
        else if (game == "hsr" && role.HsrEvents is { } hsr)
        {
            foreach (var group in new[] { "activities", "challenges" })
                foreach (var item in Rows(hsr.Data, group))
                    Add("hsr:" + group + ":" + Text(item, "kind"), Text(item, "id"), Text(item, "name"), Get(item, "time"),
                        role.Observations.Events, Number(item, "total") > 0 && Number(item, "progress") < Number(item, "total")
                            || IsFalse(item, "finished"), Flag(item, "finished"));
        }
        else if (game == "zzz" && role.ZzzEndgame is { } zzz)
        {
            foreach (var item in Rows(zzz.Data, "shiyu"))
                Add("zzz:shiyu", Text(item, "zoneId"), "Shiyu Defense", item,
                    role.Observations.Endgame, false, Flag(item, "passedFifth"), "startEpoch", "endEpoch");
        }
        return result.OrderBy(row => row.End).ThenBy(row => row.Name, StringComparer.Ordinal).ToArray();

        void Add(string kind, string id, string name, JsonElement time, DateTimeOffset? observed,
            bool incomplete, bool clear, string startField = "startTimestamp", string endField = "endTimestamp")
        {
            var start = Epoch(Get(time, startField));
            var end = Epoch(Get(time, endField));
            if (start is null || end is null || start >= end || now < start || now >= end || name.Length == 0) return;
            var current = observed is not null && observed >= start && observed < end && observed <= now;
            var identity = JsonSerializer.Serialize(new object[] { kind, id, start.Value.ToUnixTimeMilliseconds(), end.Value.ToUnixTimeMilliseconds() });
            result.Add(new(identity, name, start.Value, end.Value, current ? observed : null, current && incomplete, current && clear));
        }
    }

    public static string MarkerKey(string slot, string game, PublisherRoleBinding binding, AccountReminder reminder)
    {
        if (!HoyoLabAccountSlotRules.IsValidSlotId(slot) || !PublisherAccountCatalog.IsValidRoleBinding(game, binding))
            throw new ArgumentException("Choose a game account first.");
        var identity = JsonSerializer.Serialize(new[] { slot, game, binding.Server, binding.RoleId, reminder.Id });
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(identity)));
    }

    private static JsonElement Get(JsonElement parent, string name) => parent.ValueKind == JsonValueKind.Object
        && parent.TryGetProperty(name, out var value) ? value : default;
    private static IEnumerable<JsonElement> Rows(JsonElement parent, string name) => Get(parent, name) is { ValueKind: JsonValueKind.Array } array
        ? array.EnumerateArray() : [];
    private static string Text(JsonElement parent, string name) => Get(parent, name) is var value
        && value.ValueKind is JsonValueKind.Number or JsonValueKind.String ? value.ToString() : string.Empty;
    private static bool Flag(JsonElement parent, string name) => Get(parent, name).ValueKind == JsonValueKind.True;
    private static bool IsFalse(JsonElement parent, string name) => Get(parent, name).ValueKind == JsonValueKind.False;
    private static int Number(JsonElement parent, string name) => Get(parent, name) is { ValueKind: JsonValueKind.Number } value
        && value.TryGetInt32(out var number) ? number : 0;
    private static DateTimeOffset? Epoch(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.String || value.GetString() is not { Length: > 0 and <= 12 } text
            || text[0] == '0' || !text.All(char.IsAsciiDigit)
            || !long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds) || seconds > 253402300799L) return null;
        return DateTimeOffset.FromUnixTimeSeconds(seconds);
    }
}
