using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Nyx.Desktop.Core.AccountStatus;
using Nyx.Desktop.Infrastructure.AccountStatus;

namespace Nyx.Desktop.Tests.AccountStatus;

public sealed class HoyoLabHsrArbitrationTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 2, 0, 0, 0, TimeSpan.Zero);
    private static readonly PublisherRoleBinding Binding = new("123456789", "prod_official_eur");

    internal static HoyoLabHsrArbitrationSnapshot Snapshot()
    {
        using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
            "Contracts", "hoyolab-hsr-arbitration-v1.fixture.json")));
        return new(document.RootElement.GetProperty("snapshot").Clone());
    }

    internal static HoyoLabGameBundle Bundle(DateTimeOffset observedAt) => new(
        HoyoLabGameBundleRules.SchemaVersion, "hsr",
        [new(new(Binding, "Synthetic Trailblazer", "Europe"), new(null, null, null, null, null, null, null, null, observedAt),
            null, null, HsrArbitration: Snapshot())], Binding,
        new(false, false, false, false, false, false, false, false, Arbitration: true), [], []);

    [Fact]
    public void Complete_scopes_round_trip_without_inventing_counter_equations_or_lifetime_scope()
    {
        var snapshot = Snapshot();
        Assert.True(HoyoLabHsrArbitrationRules.IsValid(snapshot));
        var bundle = Bundle(Now);
        Assert.True(HoyoLabGameBundleRules.IsValid(bundle, Now));
        Assert.True(HoyoLabGameBundleStore.TryParseBundle(HoyoLabGameBundleStore.SerializeBundle(bundle), Now, out var parsed));
        Assert.True(HoyoLabHsrArbitrationRules.ValuesEqual(snapshot, parsed!.Roles[0].HsrArbitration));
        var scopes = snapshot.Data;
        Assert.Equal(1, scopes.GetProperty("overview").GetProperty("records").GetArrayLength());
        Assert.Equal(2, scopes.GetProperty("bossClearances").GetProperty("records").GetArrayLength());
        Assert.Equal(3, scopes.GetProperty("recentPeriods").GetProperty("records").GetArrayLength());
        Assert.True(scopes.GetProperty("bossClearances").GetProperty("hasMoreBossRecords").GetBoolean());
        var knight = scopes.GetProperty("recentPeriods").GetProperty("records")[0].GetProperty("knightRecords")[2];
        Assert.True(knight.GetProperty("fast").GetBoolean());
        Assert.Equal(JsonValueKind.Null, knight.GetProperty("time").ValueKind);
        Assert.Empty(knight.GetProperty("avatars").EnumerateArray());
        Assert.Equal(nameof(HoyoLabHsrArbitrationSnapshot), snapshot.ToString());
        Assert.Equal(nameof(HoyoLabHsrArbitrationReadResult), new HoyoLabHsrArbitrationReadResult(HoyoLabHsrArbitrationReadStatus.Completed, snapshot).ToString());
    }

    [Fact]
    public void Populated_boss_clearances_preserve_the_official_zero_maze_sentinel()
    {
        var root = JsonNode.Parse(Snapshot().Data.GetRawText())!;
        foreach (var scope in root.AsObject())
            foreach (var record in scope.Value!["records"]!.AsArray())
                record!["bossRecord"]!["id"] = 0;
        root["recentPeriods"]!["best"] = null;
        var snapshot = new HoyoLabHsrArbitrationSnapshot(JsonSerializer.SerializeToElement(root));
        Assert.True(HoyoLabHsrArbitrationRules.IsValid(snapshot));
        Assert.Equal(0, HoyoLabHsrArbitrationRules.Normalize(snapshot).Data
            .GetProperty("overview").GetProperty("records")[0].GetProperty("bossRecord").GetProperty("id").GetInt32());
        Assert.Equal(JsonValueKind.Null, snapshot.Data.GetProperty("recentPeriods").GetProperty("best").ValueKind);
    }

    [Fact]
    public void Partial_ambiguous_malformed_and_oversized_scopes_are_rejected()
    {
        Action<JsonNode>[] mutations =
        [
            root => root.AsObject().Remove("overview"),
            root => root["overview"]!["best"] = null,
            root => root["bossClearances"]!["best"] = null,
            root => root["overview"]!["records"] = new JsonArray(),
            root => root["recentPeriods"]!["records"]![1]!["group"]!["id"] = 41,
            root => root["recentPeriods"]!["records"]!.AsArray().Add(root["recentPeriods"]!["records"]![0]!.DeepClone()),
            root => root["bossClearances"]!["records"]![1]!["bossRecord"]!["recordKey"] = "synthetic-clearance-A",
            root => root["bossClearances"]!["records"]![0]!["bossRecord"]!["recordKey"] = "",
            root => root["overview"]!["records"]![0]!["bossRecord"]!["id"] = 9999,
            root => root["overview"]!["records"]![0]!["bossRecord"]!["time"]!["day"] = 31,
            root => root["overview"]!["records"]![0]!["bossRecord"]!["time"] = null,
            root => root["overview"]!["records"]![0]!["bossRecord"]!["buff"] = null,
            root => root["overview"]!["records"]![0]!["bossRecord"]!["avatars"]![1] = root["overview"]!["records"]![0]!["bossRecord"]!["avatars"]![0]!.DeepClone(),
            root => root["overview"]!["records"]![0]!["bossRecord"]!["colorMedal"] = 1,
            root => root["overview"]!["records"]![0]!["hasRecord"] = false,
            root => root["overview"]!["records"]![0]!["knightRecords"]![0]!["id"] = 9999,
            root => root["overview"]!["records"]![0]!["knightRecords"]![0]!["time"] = null,
            root => root["overview"]!["records"]![0]!["knightRecords"]![2]!["fast"] = false,
            root => root["overview"]!["best"]!["battles"] = -1,
            root => root["overview"]!["next"] = "unknown continuation",
        ];
        foreach (var mutate in mutations)
        {
            var value = JsonNode.Parse(Snapshot().Data.GetRawText())!;
            mutate(value);
            using var document = JsonDocument.Parse(value.ToJsonString());
            Assert.False(HoyoLabHsrArbitrationRules.IsValid(new(document.RootElement)));
        }
        var json = JsonNode.Parse(Snapshot().Data.GetRawText())!.ToJsonString()
            .Replace("\"hasMoreBossRecords\":false", "\"hasMoreBossRecords\":false,\"hasMoreBossRecords\":false", StringComparison.Ordinal);
        using var duplicate = JsonDocument.Parse(json);
        Assert.False(HoyoLabHsrArbitrationRules.IsValid(new(duplicate.RootElement)));
    }

    [Fact]
    public void Capture_result_requires_exact_role_server_complete_scope_count_and_valid_snapshot()
    {
        var root = new JsonObject
        {
            ["status"] = "done",
            ["roleId"] = Binding.RoleId,
            ["server"] = Binding.Server,
            ["count"] = 3,
            ["arbitration"] = JsonNode.Parse(Snapshot().Data.GetRawText()),
        };
        Assert.Equal(HoyoLabHsrArbitrationReadStatus.Completed, HoyoLabHsrArbitrationCapture.ParseResult(root.ToJsonString(), Binding).Status);
        foreach (var (name, value) in new (string, JsonNode?)[]
        {
            ("roleId", JsonValue.Create("987654321")), ("server", JsonValue.Create("prod_official_usa")),
            ("count", JsonValue.Create(2)), ("extra", JsonValue.Create("synthetic")), ("arbitration", null),
        })
        {
            var invalid = root.DeepClone().AsObject(); invalid[name] = value;
            Assert.Equal(HoyoLabHsrArbitrationReadStatus.NeedsReview, HoyoLabHsrArbitrationCapture.ParseResult(invalid.ToJsonString(), Binding).Status);
        }
        Assert.Equal(HoyoLabHsrArbitrationReadStatus.Canceled, HoyoLabHsrArbitrationCapture.ParseResult("{\"status\":\"canceled\"}", Binding).Status);
        Assert.Equal(HoyoLabHsrArbitrationReadStatus.NeedsReview, HoyoLabHsrArbitrationCapture.ParseResult("{\"status\":\"canceled\",\"arbitration\":{}}", Binding).Status);
    }

    [Fact]
    public void Independent_consent_game_observation_and_tombstone_guards_are_enforced()
    {
        var bundle = Bundle(Now); var role = bundle.Roles[0];
        Assert.False(HoyoLabGameBundleRules.IsValid(bundle with { Consents = bundle.Consents with { Arbitration = false } }, Now));
        Assert.False(HoyoLabGameBundleRules.IsValid(bundle with { GameId = "gi" }, Now));
        Assert.False(HoyoLabGameBundleRules.IsValid(bundle with { Roles = [role with { Observations = role.Observations with { Arbitration = null } }] }, Now));
        Assert.False(HoyoLabGameBundleRules.IsValid(bundle with { CapabilityTombstones = [new(Binding, "arbitration", Now)] }, Now));
        Assert.False(HoyoLabGameBundleRules.SupportsLocalCapability("zzz", "arbitration"));
        Assert.False(new HoyoLabCapabilityConsentSet(false, false, false, false, false, false, false, false).Arbitration);
    }

    [Fact]
    public void Schema_two_migrates_with_arbitration_off_and_preserves_existing_challenges()
    {
        var source = HoyoLabHsrEndgameTests.Bundle(Now) with { SchemaVersion = HoyoLabGameBundleRules.SchemaVersion };
        var old = JsonNode.Parse(HoyoLabGameBundleStore.SerializeBundle(source))!;
        old["schemaVersion"] = 2;
        old["consents"]!.AsObject().Remove("arbitration");
        old["consents"]!.AsObject().Remove("currencyWars");
        old["consents"]!.AsObject().Remove("divergentUniverse");
        old["roles"]![0]!["observations"]!.AsObject().Remove("arbitration");
        old["roles"]![0]!["observations"]!.AsObject().Remove("currencyWars");
        old["roles"]![0]!["observations"]!.AsObject().Remove("divergentUniverse");
        Assert.True(HoyoLabGameBundleStore.TryParseBundle(Encoding.UTF8.GetBytes(old.ToJsonString()), Now, out var parsed));
        Assert.Equal(HoyoLabGameBundleRules.SchemaVersion, parsed!.SchemaVersion);
        Assert.False(parsed.Consents.Arbitration);
        Assert.Null(parsed.Roles[0].HsrArbitration);
        Assert.Null(parsed.Roles[0].Observations.Arbitration);
        Assert.True(HoyoLabHsrEndgameRules.ValuesEqual(source.Roles[0].HsrEndgame, parsed.Roles[0].HsrEndgame));
        old["roles"]![0]!["hsrArbitration"] = JsonNode.Parse(Snapshot().Data.GetRawText());
        Assert.False(HoyoLabGameBundleStore.TryParseBundle(Encoding.UTF8.GetBytes(old.ToJsonString()), Now, out _));
    }

    [Fact]
    public void Newer_observations_merge_equal_time_conflicts_and_deletion_wins_without_changing_endgame()
    {
        var older = Bundle(Now.AddHours(-1)); var newer = Bundle(Now);
        var merged = HoyoLabGameBundleMerge.Merge(older, newer, Now);
        Assert.Equal(HoyoLabGameBundleMergeOutcome.Merged, merged.Outcome);
        Assert.Equal(Now, merged.Bundle!.Roles[0].Observations.Arbitration);
        var changed = JsonNode.Parse(Snapshot().Data.GetRawText())!;
        changed["overview"]!["best"]!["battles"] = 54;
        using var document = JsonDocument.Parse(changed.ToJsonString());
        var different = newer with { Roles = [newer.Roles[0] with { HsrArbitration = new(document.RootElement) }] };
        Assert.Equal(HoyoLabGameBundleMergeOutcome.Conflict, HoyoLabGameBundleMerge.Merge(newer, different, Now).Outcome);
        var withChallenges = newer with
        {
            Consents = newer.Consents with { Endgame = true },
            Roles = [newer.Roles[0] with { HsrEndgame = HoyoLabHsrEndgameTests.Snapshot(), Observations = newer.Roles[0].Observations with { Endgame = Now } }],
        };
        var removed = withChallenges with
        {
            Roles = [withChallenges.Roles[0] with { Observations = withChallenges.Roles[0].Observations with { Arbitration = null }, HsrArbitration = null }],
            CapabilityTombstones = [new(Binding, "arbitration", Now.AddSeconds(1))],
        };
        var deleted = HoyoLabGameBundleMerge.Merge(withChallenges, removed, Now.AddSeconds(1));
        Assert.NotEqual(HoyoLabGameBundleMergeOutcome.Conflict, deleted.Outcome);
        Assert.Null(deleted.Bundle!.Roles[0].HsrArbitration);
        Assert.True(HoyoLabHsrEndgameRules.ValuesEqual(withChallenges.Roles[0].HsrEndgame, deleted.Bundle.Roles[0].HsrEndgame));
    }
}
