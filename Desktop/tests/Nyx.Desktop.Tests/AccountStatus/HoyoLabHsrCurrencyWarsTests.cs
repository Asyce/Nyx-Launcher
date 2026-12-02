using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Nyx.Desktop.Core.AccountStatus;
using Nyx.Desktop.Infrastructure.AccountStatus;

namespace Nyx.Desktop.Tests.AccountStatus;

public sealed class HoyoLabHsrCurrencyWarsTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 2, 0, 0, 0, TimeSpan.Zero);
    private static readonly PublisherRoleBinding Binding = new("123456789", "prod_official_eur");

    internal static HoyoLabHsrCurrencyWarsSnapshot Snapshot()
    {
        using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory,
            "Contracts", "hoyolab-hsr-currency-wars-v1.fixture.json")));
        return new(document.RootElement.GetProperty("snapshot").Clone());
    }

    internal static HoyoLabGameBundle Bundle(DateTimeOffset observedAt) => new(
        HoyoLabGameBundleRules.SchemaVersion, "hsr",
        [new(new(Binding, "Synthetic Trailblazer", "Europe"), new(null, null, null, null, null, null, null, null, CurrencyWars: observedAt),
            null, null, HsrCurrencyWars: Snapshot())], Binding,
        new(false, false, false, false, false, false, false, false, CurrencyWars: true), [], []);

    [Fact]
    public void Complete_snapshot_round_trips_exact_decimals_NPCs_repeated_items_and_absent_spotlight_targets()
    {
        var snapshot = Snapshot();
        Assert.True(HoyoLabHsrCurrencyWarsRules.IsValid(snapshot));
        var bundle = Bundle(Now);
        Assert.True(HoyoLabGameBundleRules.IsValid(bundle, Now));
        Assert.True(HoyoLabGameBundleStore.TryParseBundle(HoyoLabGameBundleStore.SerializeBundle(bundle), Now, out var parsed));
        Assert.True(HoyoLabHsrCurrencyWarsRules.ValuesEqual(snapshot, parsed!.Roles[0].HsrCurrencyWars));
        var lineup = parsed.Roles[0].HsrCurrencyWars!.Data.GetProperty("records")[0].GetProperty("lineup");
        Assert.Equal("9007199254740993.12345678901", lineup.GetProperty("damage")[0].GetProperty("amount").GetString());
        Assert.Equal(4, lineup.GetProperty("front")[0].GetProperty("equipment").GetArrayLength());
        Assert.Equal("0", lineup.GetProperty("back")[0].GetProperty("avatarId").GetString());
        Assert.Equal("999001", lineup.GetProperty("spotlights")[0].GetProperty("rosterId").GetString());
        Assert.Equal(nameof(HoyoLabHsrCurrencyWarsSnapshot), snapshot.ToString());
        Assert.Equal(nameof(HoyoLabHsrCurrencyWarsReadResult), new HoyoLabHsrCurrencyWarsReadResult(HoyoLabHsrCurrencyWarsReadStatus.Completed, snapshot).ToString());
    }

    [Fact]
    public void Invalid_or_partial_snapshots_fail_without_coercion_or_truncation()
    {
        Action<JsonNode>[] mutations =
        [
            root => root.AsObject().Remove("summary"),
            root => root["records"] = new JsonArray(),
            root => root["summary"]!["hasPlayed"] = false,
            root => root["records"]![0]!["type"] = "ArchiveTypeUnknown",
            root => root["records"]![0]!["brief"]!["sourceTime"] = "2026-02-30 01:00:00",
            root => root["records"]![0]!["brief"]!["unixSeconds"] = "253402300800",
            root => root["records"]![0]!["brief"]!["unixSeconds"] = "0",
            root => root["records"]![0]!["lineup"]!["damage"]![0]!["amount"] = 1.2,
            root => root["records"]![0]!["lineup"]!["damage"]![0]!["amount"] = "1e12",
            root => root["records"]![0]!["lineup"]!["damage"]![0]!["amount"] = "-1",
            root => root["records"]![0]!["lineup"]!["damage"]![0]!["amount"] = "01.0",
            root => root["records"]![0]!["lineup"]!["damage"]![0]!["amount"] = "1." + new string('1', 33),
            root => root["records"]![0]!["lineup"]!["damage"]![0]!["id"] = "999",
            root => root["records"]![0]!["lineup"]!["damage"]!.AsArray().Add(root["records"]![0]!["lineup"]!["damage"]![0]!.DeepClone()),
            root => root["records"]![0]!["lineup"]!["front"]![0]!["avatarId"] = "0",
            root => root["records"]![0]!["lineup"]!["back"]![0]!["position"] = "1",
            root => root["records"]![0]!["lineup"]!["back"]![0]!["id"] = "101001",
            root => root["records"]![0]!["lineup"]!["front"]![0]!["trial"] = 1,
            root => root["records"]![0]!["lineup"]!["front"]![0]!["private"] = "unexpected",
            root => { while (root["records"]!.AsArray().Count <= 10) root["records"]!.AsArray().Add(root["records"]![0]!.DeepClone()); },
        ];
        foreach (var mutate in mutations)
        {
            var value = JsonNode.Parse(Snapshot().Data.GetRawText())!;
            mutate(value);
            Assert.False(HoyoLabHsrCurrencyWarsRules.IsValid(new(JsonSerializer.SerializeToElement(value))));
        }
        using var duplicate = JsonDocument.Parse(Snapshot().Data.GetRawText().Replace("\"summary\":", "\"summary\":null,\"summary\":", StringComparison.Ordinal));
        Assert.False(HoyoLabHsrCurrencyWarsRules.IsValid(new(duplicate.RootElement)));
    }

    [Fact]
    public void Capture_result_requires_exact_role_server_and_complete_record_count()
    {
        var root = new JsonObject
        {
            ["status"] = "done",
            ["roleId"] = Binding.RoleId,
            ["server"] = Binding.Server,
            ["count"] = 2,
            ["currencyWars"] = JsonNode.Parse(Snapshot().Data.GetRawText()),
        };
        Assert.Equal(HoyoLabHsrCurrencyWarsReadStatus.Completed, HoyoLabHsrCurrencyWarsCapture.ParseResult(root.ToJsonString(), Binding).Status);
        foreach (var (name, value) in new (string, JsonNode?)[]
        {
            ("roleId", JsonValue.Create("987654321")), ("server", JsonValue.Create("prod_official_usa")),
            ("count", JsonValue.Create(1)), ("extra", JsonValue.Create("synthetic")), ("currencyWars", null),
        })
        {
            var invalid = root.DeepClone().AsObject(); invalid[name] = value;
            Assert.Equal(HoyoLabHsrCurrencyWarsReadStatus.NeedsReview, HoyoLabHsrCurrencyWarsCapture.ParseResult(invalid.ToJsonString(), Binding).Status);
        }
        Assert.Equal(HoyoLabHsrCurrencyWarsReadStatus.Canceled, HoyoLabHsrCurrencyWarsCapture.ParseResult("{\"status\":\"canceled\"}", Binding).Status);
        Assert.Equal(HoyoLabHsrCurrencyWarsReadStatus.NeedsReview, HoyoLabHsrCurrencyWarsCapture.ParseResult("{\"status\":\"canceled\",\"currencyWars\":{}}", Binding).Status);
    }

    [Fact]
    public void Independent_consent_game_timestamp_and_tombstone_guards_are_enforced()
    {
        var bundle = Bundle(Now); var role = bundle.Roles[0];
        Assert.False(HoyoLabGameBundleRules.IsValid(bundle with { Consents = bundle.Consents with { CurrencyWars = false } }, Now));
        Assert.False(HoyoLabGameBundleRules.IsValid(bundle with { GameId = "gi" }, Now));
        Assert.False(HoyoLabGameBundleRules.IsValid(bundle with { Roles = [role with { Observations = role.Observations with { CurrencyWars = null } }] }, Now));
        Assert.False(HoyoLabGameBundleRules.IsValid(bundle with { CapabilityTombstones = [new(Binding, "currencyWars", Now)] }, Now));
        Assert.False(HoyoLabGameBundleRules.SupportsLocalCapability("zzz", "currencyWars"));
        Assert.False(new HoyoLabCapabilityConsentSet(false, false, false, false, false, false, false, false).CurrencyWars);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public void Legacy_bundles_keep_existing_data_and_do_not_enable_currency_wars(int version)
    {
        var source = version == 3 ? HoyoLabHsrArbitrationTests.Bundle(Now) : HoyoLabHsrEndgameTests.Bundle(Now);
        var old = JsonNode.Parse(HoyoLabGameBundleStore.SerializeBundle(source))!;
        old["schemaVersion"] = version;
        old["consents"]!.AsObject().Remove("currencyWars");
        old["consents"]!.AsObject().Remove("divergentUniverse");
        old["roles"]![0]!["observations"]!.AsObject().Remove("currencyWars");
        old["roles"]![0]!["observations"]!.AsObject().Remove("divergentUniverse");
        if (version == 2)
        {
            old["consents"]!.AsObject().Remove("arbitration");
            old["roles"]![0]!["observations"]!.AsObject().Remove("arbitration");
        }
        Assert.True(HoyoLabGameBundleStore.TryParseBundle(Encoding.UTF8.GetBytes(old.ToJsonString()), Now, out var parsed));
        Assert.Equal(HoyoLabGameBundleRules.SchemaVersion, parsed!.SchemaVersion);
        Assert.False(parsed.Consents.CurrencyWars); Assert.Null(parsed.Roles[0].HsrCurrencyWars); Assert.Null(parsed.Roles[0].Observations.CurrencyWars);
        Assert.True(HoyoLabHsrArbitrationRules.ValuesEqual(source.Roles[0].HsrArbitration, parsed.Roles[0].HsrArbitration));
        Assert.True(HoyoLabHsrEndgameRules.ValuesEqual(source.Roles[0].HsrEndgame, parsed.Roles[0].HsrEndgame));
        old["roles"]![0]!["hsrCurrencyWars"] = JsonNode.Parse(Snapshot().Data.GetRawText());
        Assert.False(HoyoLabGameBundleStore.TryParseBundle(Encoding.UTF8.GetBytes(old.ToJsonString()), Now, out _));
    }

    [Fact]
    public void Newer_currency_wars_refresh_survives_an_older_whole_role_deletion()
    {
        var capture = Bundle(Now);
        var deleted = capture with { Roles = [], SelectedRole = null, RoleTombstones = [new(Binding, Now.AddSeconds(-1))] };
        var merged = HoyoLabGameBundleMerge.Merge(capture, deleted, Now);
        Assert.Equal(HoyoLabGameBundleMergeOutcome.Idempotent, merged.Outcome);
        Assert.NotNull(Assert.Single(merged.Bundle!.Roles).HsrCurrencyWars);
        Assert.Empty(merged.Bundle.RoleTombstones);
        Assert.Equal(HoyoLabGameBundleMergeOutcome.Conflict, HoyoLabGameBundleMerge.Merge(capture,
            deleted with { RoleTombstones = [new(Binding, Now)] }, Now).Outcome);
        var later = HoyoLabGameBundleMerge.Merge(capture, deleted with { RoleTombstones = [new(Binding, Now.AddSeconds(1))] }, Now.AddSeconds(1));
        Assert.Empty(later.Bundle!.Roles);
    }

    [Fact]
    public void Equal_time_different_currency_values_conflict_and_capability_deletion_keeps_arbitration()
    {
        var current = Bundle(Now);
        var changed = JsonNode.Parse(Snapshot().Data.GetRawText())!; changed["records"]![0]!["lineup"]!["damage"]![0]!["amount"] = "1.1";
        var other = current with { Roles = [current.Roles[0] with { HsrCurrencyWars = new(JsonSerializer.SerializeToElement(changed)) }] };
        Assert.Equal(HoyoLabGameBundleMergeOutcome.Conflict, HoyoLabGameBundleMerge.Merge(current, other, Now).Outcome);
        var both = current with
        {
            Consents = current.Consents with { Arbitration = true },
            Roles = [current.Roles[0] with { HsrArbitration = HoyoLabHsrArbitrationTests.Snapshot(), Observations = current.Roles[0].Observations with { Arbitration = Now } }],
        };
        var removed = both with
        {
            Roles = [both.Roles[0] with { HsrCurrencyWars = null, Observations = both.Roles[0].Observations with { CurrencyWars = null } }],
            CapabilityTombstones = [new(Binding, "currencyWars", Now.AddSeconds(1))],
        };
        var merged = HoyoLabGameBundleMerge.Merge(both, removed, Now.AddSeconds(1));
        Assert.Null(merged.Bundle!.Roles[0].HsrCurrencyWars);
        Assert.True(HoyoLabHsrArbitrationRules.ValuesEqual(both.Roles[0].HsrArbitration, merged.Bundle.Roles[0].HsrArbitration));
    }
}
