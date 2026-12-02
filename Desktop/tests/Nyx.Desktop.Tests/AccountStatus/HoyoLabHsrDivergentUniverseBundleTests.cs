using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Nyx.Desktop.Core.AccountStatus;
using Nyx.Desktop.Infrastructure.AccountStatus;

namespace Nyx.Desktop.Tests.AccountStatus;

public sealed class HoyoLabHsrDivergentUniverseBundleTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 2, 0, 0, 0, TimeSpan.Zero);
    private static HoyoLabGameBundle Bundle() => HoyoLabHsrDivergentUniverseTests.Bundle(Now);

    [Fact]
    public void Complete_snapshot_round_trips_with_independent_consent_and_observation()
    {
        var bundle = Bundle();
        Assert.True(HoyoLabGameBundleRules.IsValid(bundle, Now));
        Assert.True(HoyoLabGameBundleStore.TryParseBundle(HoyoLabGameBundleStore.SerializeBundle(bundle), Now, out var parsed));
        Assert.True(HoyoLabHsrDivergentUniverseRules.ValuesEqual(bundle.Roles[0].HsrDivergentUniverse, parsed!.Roles[0].HsrDivergentUniverse));
        Assert.Equal(Now, parsed.Roles[0].Observations.DivergentUniverse);
        Assert.True(parsed.Consents.DivergentUniverse);
        Assert.False(parsed.Consents.CurrencyWars);
        Assert.False(HoyoLabGameBundleRules.IsValid(bundle with { Consents = bundle.Consents with { DivergentUniverse = false } }, Now));
        Assert.False(HoyoLabGameBundleRules.IsValid(bundle with { GameId = "gi" }, Now));
        Assert.False(HoyoLabGameBundleRules.IsValid(bundle with { Roles = [bundle.Roles[0] with { Observations = bundle.Roles[0].Observations with { DivergentUniverse = null } }] }, Now));
        Assert.False(HoyoLabGameBundleRules.IsValid(bundle with { CapabilityTombstones = [new(bundle.SelectedRole!, "divergentUniverse", Now)] }, Now));
        Assert.False(HoyoLabGameBundleRules.SupportsLocalCapability("zzz", "divergentUniverse"));
        Assert.False(new HoyoLabCapabilityConsentSet(false, false, false, false, false, false, false, false).DivergentUniverse);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void Legacy_bundles_preserve_records_and_cannot_smuggle_new_consent_or_payload(int version)
    {
        var source = version switch { 4 => HoyoLabHsrCurrencyWarsTests.Bundle(Now), 3 => HoyoLabHsrArbitrationTests.Bundle(Now), _ => HoyoLabHsrEndgameTests.Bundle(Now) };
        var old = JsonNode.Parse(HoyoLabGameBundleStore.SerializeBundle(source))!;
        old["schemaVersion"] = version;
        foreach (var capability in new[] { "divergentUniverse" }.Concat(version < 4 ? ["currencyWars"] : Array.Empty<string>()).Concat(version < 3 ? ["arbitration"] : Array.Empty<string>()))
        {
            old["consents"]!.AsObject().Remove(capability);
            old["roles"]![0]!["observations"]!.AsObject().Remove(capability);
        }
        Assert.True(HoyoLabGameBundleStore.TryParseBundle(Encoding.UTF8.GetBytes(old.ToJsonString()), Now, out var parsed));
        Assert.Equal(5, parsed!.SchemaVersion);
        Assert.False(parsed.Consents.DivergentUniverse);
        Assert.Null(parsed.Roles[0].HsrDivergentUniverse);
        Assert.Null(parsed.Roles[0].Observations.DivergentUniverse);
        Assert.True(HoyoLabHsrCurrencyWarsRules.ValuesEqual(source.Roles[0].HsrCurrencyWars, parsed.Roles[0].HsrCurrencyWars));
        Assert.True(HoyoLabHsrArbitrationRules.ValuesEqual(source.Roles[0].HsrArbitration, parsed.Roles[0].HsrArbitration));
        Assert.True(HoyoLabHsrEndgameRules.ValuesEqual(source.Roles[0].HsrEndgame, parsed.Roles[0].HsrEndgame));
        foreach (var location in new[] { "consent", "observation", "payload", "tombstone" })
        {
            var invalid = old.DeepClone();
            if (location == "consent") invalid["consents"]!["divergentUniverse"] = false;
            if (location == "observation") invalid["roles"]![0]!["observations"]!["divergentUniverse"] = null;
            if (location == "payload") invalid["roles"]![0]!["hsrDivergentUniverse"] = JsonNode.Parse(HoyoLabHsrDivergentUniverseTests.Snapshot().Data.GetRawText());
            if (location == "tombstone") invalid["capabilityTombstones"]!.AsArray().Add(JsonSerializer.SerializeToNode(new { binding = new { roleId = source.SelectedRole!.RoleId, server = source.SelectedRole.Server }, capability = "divergentUniverse", deletedAt = "2026-12-02T00:00:00Z" }));
            Assert.False(HoyoLabGameBundleStore.TryParseBundle(Encoding.UTF8.GetBytes(invalid.ToJsonString()), Now, out _));
        }
    }

    [Fact]
    public void Newer_capture_survives_older_role_deletion_and_equal_time_conflicts()
    {
        var capture = Bundle();
        var deleted = capture with { Roles = [], SelectedRole = null, RoleTombstones = [new(capture.SelectedRole!, Now.AddSeconds(-1))] };
        var merged = HoyoLabGameBundleMerge.Merge(capture, deleted, Now);
        Assert.Equal(HoyoLabGameBundleMergeOutcome.Idempotent, merged.Outcome);
        Assert.NotNull(Assert.Single(merged.Bundle!.Roles).HsrDivergentUniverse);
        Assert.Empty(merged.Bundle.RoleTombstones);
        Assert.Equal(HoyoLabGameBundleMergeOutcome.Conflict, HoyoLabGameBundleMerge.Merge(capture, deleted with { RoleTombstones = [new(capture.SelectedRole!, Now)] }, Now).Outcome);
        Assert.Empty(HoyoLabGameBundleMerge.Merge(capture, deleted with { RoleTombstones = [new(capture.SelectedRole!, Now.AddSeconds(1))] }, Now.AddSeconds(1)).Bundle!.Roles);
    }

    [Fact]
    public void Equal_time_different_details_conflict_and_removal_preserves_other_modes()
    {
        var current = Bundle();
        var changed = JsonNode.Parse(current.Roles[0].HsrDivergentUniverse!.Data.GetRawText())!;
        changed["summary"]!["weeklyScore"] = "1";
        var other = current with { Roles = [current.Roles[0] with { HsrDivergentUniverse = new(JsonSerializer.SerializeToElement(changed)) }] };
        Assert.Equal(HoyoLabGameBundleMergeOutcome.Conflict, HoyoLabGameBundleMerge.Merge(current, other, Now).Outcome);
        var both = current with
        {
            Consents = current.Consents with { Arbitration = true, CurrencyWars = true },
            Roles = [current.Roles[0] with { HsrArbitration = HoyoLabHsrArbitrationTests.Snapshot(), HsrCurrencyWars = HoyoLabHsrCurrencyWarsTests.Snapshot(), Observations = current.Roles[0].Observations with { Arbitration = Now, CurrencyWars = Now } }],
        };
        var removed = both with
        {
            Roles = [both.Roles[0] with { HsrDivergentUniverse = null, Observations = both.Roles[0].Observations with { DivergentUniverse = null } }],
            CapabilityTombstones = [new(both.SelectedRole!, "divergentUniverse", Now.AddSeconds(1))],
        };
        var merged = HoyoLabGameBundleMerge.Merge(both, removed, Now.AddSeconds(1));
        Assert.Null(merged.Bundle!.Roles[0].HsrDivergentUniverse);
        Assert.True(HoyoLabHsrArbitrationRules.ValuesEqual(both.Roles[0].HsrArbitration, merged.Bundle.Roles[0].HsrArbitration));
        Assert.True(HoyoLabHsrCurrencyWarsRules.ValuesEqual(both.Roles[0].HsrCurrencyWars, merged.Bundle.Roles[0].HsrCurrencyWars));
    }
}
