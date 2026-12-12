using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Nyx.Desktop.Core.Exports;

namespace Nyx.Desktop.Infrastructure.Exports;

internal static class LocalAccountSnapshot
{
    public static byte[] FromExport(string game, ExportArtifactMetadata artifact, byte[] bytes, string legacyId)
    {
        using var document = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 24 });
        var root = document.RootElement;
        var profile = new JsonObject { ["game"] = game, ["server"] = null, ["uid"] = null };
        var records = new JsonArray();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        JsonObject payload;
        if (artifact.Kind == "achievements" && artifact.Format == "pengo-achievements-v1" && game is "gi" or "hsr")
        {
            Require(Text(root, "kind") == "pengo-achievements" && Integer(root, "version") == 1 && Text(root, "game") == game);
            if (root.TryGetProperty("accountBinding", out var binding))
            {
                Require(Text(binding, "scheme") == AchievementAccountBinding.CurrentScheme);
                profile["server"] = Server(Text(binding, "region"));
                // This pseudonymous device binding is not the game's numeric UID.
            }
            foreach (var item in root.GetProperty("achievements").EnumerateArray())
            {
                var id = Digits(Text(item, "id"), 32);
                Require(Text(item, "status") == "complete" && ids.Add(id));
                records.Add(id);
            }
            payload = new JsonObject { ["completedIds"] = records };
        }
        else if (artifact.Kind == "pulls")
        {
            if (game == "ae" && artifact.Format == "pengo-pulls v1 JSON")
            {
                EndfieldPullContract.Validate(bytes);
                var account = root.GetProperty("account");
                profile["uid"] = Digits(Text(account, "uid"), 20);
                profile["server"] = Server(Text(account, "serverId"));
                foreach (var item in root.GetProperty("records").EnumerateArray())
                {
                    // This codec checks every field, including the matching pool, sequence,
                    // identifier and record type. Retain the information the tracker uses.
                    var pull = JsonNode.Parse(item.GetRawText())!.AsObject();
                    var type = Text(item, "poolType");
                    pull["banner"] = type == "arsenal" ? "weapon" : "character";
                    pull["sourceBanner"] = Text(item, "poolName");
                    pull["part"] = "";
                    pull["rank"] = Integer(item, "rarity");
                    pull["time"] = item.GetProperty("obtainedAt").GetDateTimeOffset().ToUnixTimeMilliseconds();
                    pull["source"] = "pengo-pulls-v1";
                    records.Add(pull);
                }
            }
            else
            {
                var key = (game, artifact.Format) switch
                {
                    ("gi", "UIGF v4.2 JSON") => "hk4e",
                    ("hsr", "UIGF v4.2 JSON") => "hkrpg",
                    ("zzz", "UIGF v4.2 JSON") => "nap",
                    ("wuwa", "WWGF JSON") => "ww",
                    _ => throw Invalid(),
                };
                var accounts = root.GetProperty(key);
                Require(accounts.GetArrayLength() == 1);
                var account = accounts[0];
                profile["uid"] = Digits(Text(account, "uid"), 20);
                var offset = game == "wuwa" ? 8 : Integer(account, "timezone");
                Require(offset is >= -14 and <= 14);
                foreach (var item in account.GetProperty("list").EnumerateArray())
                {
                    var id = Text(item, "id", 256);
                    Require(ids.Add(id));
                    var wuwa = game == "wuwa";
                    var code = Text(item, wuwa ? "cardPoolType" : "gacha_type");
                    var banner = Banner(game, code);
                    var rank = Integer(item, wuwa ? "qualityLevel" : "rank_type");
                    Require(rank is >= 1 and <= 5);
                    if (game == "zzz" && rank <= 4) rank = rank switch { 4 => 5, 3 => 4, _ => 3 };
                    var time = DateTime.ParseExact(Text(item, "time"), "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
                    var stamp = new DateTimeOffset(time, TimeSpan.FromHours(offset)).ToUnixTimeMilliseconds();
                    Require(stamp >= 0);
                    var itemId = Text(item, wuwa ? "resourceId" : "item_id", 128);
                    var itemType = Text(item, wuwa ? "resourceType" : "item_type", 128).ToLowerInvariant();
                    itemType = game switch
                    {
                        "gi" => itemType is "weapon" or "武器" ? "weapon" : "character",
                        "hsr" => itemType.Contains("cone", StringComparison.Ordinal) || itemType == "光锥" ? "light_cone" : "character",
                        "zzz" => itemType.Contains("engine", StringComparison.Ordinal) ? "w_engine" : itemType.Contains("bangboo", StringComparison.Ordinal) ? "bangboo" : "agent",
                        _ => itemType.Contains("weapon", StringComparison.Ordinal) ? "weapon" : "resonator",
                    };
                    records.Add(new JsonObject
                    {
                        ["id"] = id,
                        ["banner"] = banner,
                        ["rank"] = rank,
                        ["time"] = stamp,
                        ["name"] = Text(item, "name", 512),
                        ["itemId"] = itemId,
                        ["itemType"] = itemType,
                    });
                }
            }
            payload = new JsonObject { ["pulls"] = records };
        }
        else throw Invalid();
        Require(records.Count == artifact.ItemCount && artifact.CreatedAt <= DateTimeOffset.UtcNow.AddMinutes(1));
        if (profile["uid"] is null || profile["server"] is null) profile["legacyId"] = legacyId;
        // A successful original is evidence for its rows, not proof of the complete
        // account history. The shared store merges cumulative observations.
        return JsonSerializer.SerializeToUtf8Bytes(new
        {
            format = 1,
            profile,
            kind = artifact.Kind,
            source = "launcher",
            completeness = "partial",
            observedAt = artifact.CreatedAt.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
            payload,
        });
    }

    private static string Banner(string game, string code) => (game, code) switch
    {
        ("gi", "301") or ("hsr", "11") or ("zzz", "2") or ("wuwa", "1") => "character",
        ("gi", "400") => "character2",
        ("gi", "302") or ("wuwa", "2") => "weapon",
        ("gi", "500") => "chronicled",
        ("hsr", "12") => "lightcone",
        ("hsr", "21") => "collab",
        ("hsr", "22") => "collab_lc",
        ("gi", "200") or ("hsr", "1") or ("zzz", "1") or ("wuwa", "3") => "standard",
        ("gi", "100") or ("hsr", "2") or ("wuwa", "5") => "beginner",
        ("zzz", "3") => "wengine",
        ("zzz", "5") => "bangboo",
        ("wuwa", "4") => "standard_wpn",
        ("wuwa", "6") => "beginner_sel",
        ("wuwa", "7") => "beginner_sel2",
        _ => throw Invalid(),
    };

    private static string Text(JsonElement element, string key, int max = 256)
    {
        var field = element.GetProperty(key);
        Require(field.ValueKind is JsonValueKind.String or JsonValueKind.Number);
        var text = field.ToString();
        Require(text.Length > 0 && text.Length <= max && !text.Any(char.IsControl));
        return text;
    }
    private static string Digits(string text, int max)
    {
        Require(text.Length <= max && text.All(char.IsAsciiDigit));
        return text;
    }
    private static string Server(string text)
    {
        var value = text.ToLowerInvariant();
        Require(value.Length <= 48 && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'));
        return value;
    }
    private static int Integer(JsonElement element, string key) =>
        int.Parse(Text(element, key, 16), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
    private static void Require(bool ok) { if (!ok) throw Invalid(); }
    private static InvalidDataException Invalid() => new("Unsupported or incomplete account export.");
}
