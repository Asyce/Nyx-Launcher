using System.Text.Json;
using System.Text.Json.Nodes;
using Nyx.Desktop.Core.AccountStatus;

namespace Nyx.Desktop.Tests.AccountStatus;

public sealed class HoyoLabHsrDivergentUniverseTests
{
    private static readonly PublisherRoleBinding Binding = new("123456789", "prod_official_eur");

    internal static HoyoLabHsrDivergentUniverseSnapshot Snapshot()
    {
        using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
            "Contracts", "hoyolab-hsr-divergent-universe-v1.fixture.json")));
        return new(document.RootElement.GetProperty("snapshot").Clone());
    }

    internal static HoyoLabGameBundle Bundle(DateTimeOffset observedAt) => new(
        HoyoLabGameBundleRules.SchemaVersion, "hsr",
        [new(new(Binding, "Synthetic Trailblazer", "Europe"), new(null, null, null, null, null, null, null, null, DivergentUniverse: observedAt),
            null, null, HsrDivergentUniverse: Snapshot())], Binding,
        new(false, false, false, false, false, false, false, false, DivergentUniverse: true), [], []);

    [Fact]
    public void Complete_snapshot_preserves_scopes_source_time_trial_mask_and_waypoint_detail()
    {
        var snapshot = Snapshot();
        Assert.True(HoyoLabHsrDivergentUniverseRules.IsValid(snapshot));
        var windows = snapshot.Data.GetProperty("windows");
        Assert.Equal(3, windows.GetArrayLength());
        Assert.Equal("0", windows[0].GetProperty("attempts").GetString());
        Assert.Equal(1, windows[0].GetProperty("records").GetArrayLength());
        Assert.Equal(0, windows[2].GetProperty("records").GetArrayLength());
        var record = windows[0].GetProperty("records")[0];
        Assert.Equal("2026-09-14 06:37:01", record.GetProperty("sourceTime").GetString());
        Assert.Equal(2, record.GetProperty("waypoints")[0].GetProperty("attributes").GetArrayLength());
        Assert.Equal(JsonValueKind.Null, windows[1].GetProperty("records")[0].GetProperty("mask").ValueKind);
        Assert.True(windows[1].GetProperty("records")[0].GetProperty("characters")[0].GetProperty("trial").GetBoolean());
        Assert.True(HoyoLabHsrDivergentUniverseRules.ValuesEqual(snapshot, HoyoLabHsrDivergentUniverseRules.Normalize(snapshot)));
        Assert.Equal(nameof(HoyoLabHsrDivergentUniverseSnapshot), snapshot.ToString());
        Assert.Equal(nameof(HoyoLabHsrDivergentUniverseReadResult), new HoyoLabHsrDivergentUniverseReadResult(HoyoLabHsrDivergentUniverseReadStatus.Completed, snapshot).ToString());
    }

    [Fact]
    public void Incomplete_ambiguous_mixed_or_over_bound_snapshots_are_rejected()
    {
        Action<JsonNode>[] mutations =
        [
            root => root.AsObject().Remove("summary"),
            root => root["windows"]!.AsArray().RemoveAt(2),
            root => root["windows"]![1]!["scope"] = "ordinary",
            root => root["windows"]![1]!["challengeId"] = "0",
            root => root["windows"]![0]!["challengeId"] = "117",
            root => { root["windows"]![0]!["records"] = new JsonArray(); root["windows"]![1]!["records"] = new JsonArray(); },
            root => { var rows = root["windows"]![0]!["records"]!.AsArray(); while (rows.Count < 4) rows.Add(rows[0]!.DeepClone()); },
            root => root["summary"]!["seasonLevel"] = "068",
            root => root["summary"]!["weeklyScore"] = 1,
            root => root["summary"]!["normalBrief"]!["info"]!["exists"] = false,
            root => root["windows"]![0]!["records"]![0]!["sourceTime"] = "2026-02-30 01:00:00",
            root => root["windows"]![0]!["records"]![0]!["mode"] = "futureMode",
            root => root["windows"]![0]!["records"]![0]!["characters"] = new JsonArray(),
            root => root["windows"]![0]!["records"]![0]!["characters"]![0]!["rarity"] = 0,
            root => root["windows"]![0]!["records"]![0]!["characters"]![0]!["trial"] = 1,
            root => root["windows"]![0]!["records"]![0]!["paths"]![0]!["count"] = 2,
            root => root["windows"]![0]!["records"]![0]!["blessings"]![0]!["path"]!["count"] = 2,
            root => root["windows"]![0]!["records"]![0]!["blessings"] = new JsonArray(),
            root => root["windows"]![0]!["records"]![0]!["curios"]!.AsArray().Add(root["windows"]![0]!["records"]![0]!["curios"]![0]!.DeepClone()),
            root => root["windows"]![0]!["records"]![0]!["waypoints"]![0]!["attributes"] = new JsonArray("103", "103"),
            root => root["windows"]![0]!["records"]![0]!["mask"]!["description"] = "bad\u202Etext",
            root => root["windows"]![0]!["records"]![0]!["extra"] = "unexpected",
        ];
        foreach (var mutate in mutations)
        {
            var value = JsonNode.Parse(Snapshot().Data.GetRawText())!;
            mutate(value);
            Assert.False(HoyoLabHsrDivergentUniverseRules.IsValid(new(JsonSerializer.SerializeToElement(value))));
        }
        using var duplicate = JsonDocument.Parse(Snapshot().Data.GetRawText().Replace("\"summary\":", "\"summary\":null,\"summary\":", StringComparison.Ordinal));
        Assert.False(HoyoLabHsrDivergentUniverseRules.IsValid(new(duplicate.RootElement)));
    }

    [Fact]
    public void Equivalent_JSON_integer_encodings_share_the_browser_identity_and_validation_rules()
    {
        var value = JsonNode.Parse(Snapshot().Data.GetRawText())!;
        var record = value["windows"]![0]!["records"]![0]!;
        record["info"]!["id"] = JsonNode.Parse(record["info"]!["id"]!.ToJsonString() + ".0");
        record["blessings"]![0]!["path"]!["id"] = JsonNode.Parse(record["paths"]![0]!["id"]!.ToJsonString() + "e0");
        record["blessings"]![0]!["path"]!["count"] = JsonNode.Parse(record["paths"]![0]!["count"]!.ToJsonString() + ".0");
        Assert.True(HoyoLabHsrDivergentUniverseRules.IsValid(new(JsonSerializer.SerializeToElement(value))));
        var duplicate = record["characters"]![0]!.DeepClone();
        duplicate["id"] = JsonNode.Parse(duplicate["id"]!.ToJsonString() + "e0");
        record["characters"]!.AsArray().Add(duplicate);
        Assert.False(HoyoLabHsrDivergentUniverseRules.IsValid(new(JsonSerializer.SerializeToElement(value))));
    }

    [Fact]
    public void Capture_result_binds_exact_role_and_total_records_across_all_three_windows()
    {
        var root = new JsonObject
        {
            ["status"] = "done",
            ["roleId"] = Binding.RoleId,
            ["server"] = Binding.Server,
            ["count"] = 2,
            ["divergentUniverse"] = JsonNode.Parse(Snapshot().Data.GetRawText()),
        };
        Assert.Equal(HoyoLabHsrDivergentUniverseReadStatus.Completed, HoyoLabHsrDivergentUniverseCapture.ParseResult(root.ToJsonString(), Binding).Status);
        foreach (var (name, value) in new (string, JsonNode?)[]
        {
            ("roleId", JsonValue.Create("987654321")), ("server", JsonValue.Create("prod_official_usa")),
            ("count", JsonValue.Create(1)), ("extra", JsonValue.Create("synthetic")), ("divergentUniverse", null),
        })
        {
            var invalid = root.DeepClone().AsObject(); invalid[name] = value;
            Assert.Equal(HoyoLabHsrDivergentUniverseReadStatus.NeedsReview, HoyoLabHsrDivergentUniverseCapture.ParseResult(invalid.ToJsonString(), Binding).Status);
        }
        Assert.Equal(HoyoLabHsrDivergentUniverseReadStatus.Canceled, HoyoLabHsrDivergentUniverseCapture.ParseResult("{\"status\":\"canceled\"}", Binding).Status);
        Assert.Equal(HoyoLabHsrDivergentUniverseReadStatus.NeedsReview, HoyoLabHsrDivergentUniverseCapture.ParseResult("{\"status\":\"canceled\",\"divergentUniverse\":{}}", Binding).Status);
    }
}
