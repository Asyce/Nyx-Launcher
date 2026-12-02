namespace Nyx.Desktop.Core.AccountStatus;

public enum HoyoLabGameBundleMergeOutcome
{
    Merged,
    Idempotent,
    Conflict,
}

public sealed record HoyoLabGameBundleMergeResult
{
    internal HoyoLabGameBundleMergeResult(
        HoyoLabGameBundleMergeOutcome outcome,
        HoyoLabGameBundle? bundle,
        bool matchesRemote = false)
    {
        Outcome = outcome;
        Bundle = bundle;
        MatchesRemote = matchesRemote;
    }

    public HoyoLabGameBundleMergeOutcome Outcome { get; }
    public HoyoLabGameBundle? Bundle { get; }

    // Idempotent compares with local state; it does not mean the cloud is current.
    public bool MatchesRemote { get; }
}

public static class HoyoLabGameBundleMerge
{
    public static HoyoLabGameBundleMergeResult Merge(
        HoyoLabGameBundle? local,
        HoyoLabGameBundle? remote,
        DateTimeOffset utcNow)
    {
        if (!HoyoLabGameBundleRules.IsValid(local, utcNow)
            || !HoyoLabGameBundleRules.IsValid(remote, utcNow)
            || local!.GameId != remote!.GameId)
            return Conflict();

        local = HoyoLabGameBundleRules.Normalize(local!);
        remote = HoyoLabGameBundleRules.Normalize(remote!);

        var localRoles = local.Roles.ToDictionary(static role => role.Role.Binding);
        var remoteRoles = remote.Roles.ToDictionary(static role => role.Role.Binding);
        var capabilityTombstones = LatestCapabilityTombstones(local, remote);
        var roleTombstones = LatestRoleTombstones(local, remote);
        var bindings = localRoles.Keys
            .Concat(remoteRoles.Keys)
            .Concat(roleTombstones.Keys)
            .Distinct()
            .OrderBy(static binding => binding.Server, StringComparer.Ordinal)
            .ThenBy(static binding => binding.RoleId, StringComparer.Ordinal);
        var roles = new List<HoyoLabGameBundleRole>();

        foreach (var binding in bindings)
        {
            localRoles.TryGetValue(binding, out var localRole);
            remoteRoles.TryGetValue(binding, out var remoteRole);
            if (!TryMergeObservation(
                    localRole?.Observations.Resources,
                    localRole?.Resource,
                    remoteRole?.Observations.Resources,
                    remoteRole?.Resource,
                    static (left, right) => left == right,
                    out var resourcesAt,
                    out var resource)
                || !TryMergeObservation(
                    localRole?.Observations.Achievements,
                    localRole?.CompletedHsrAchievementIds,
                    remoteRole?.Observations.Achievements,
                    remoteRole?.CompletedHsrAchievementIds,
                    static (left, right) => left.SequenceEqual(right),
                    out var achievementsAt,
                    out var achievements)
                || !TryMergeObservation(
                    localRole?.Observations.Exploration,
                    localRole?.GenshinExploration,
                    remoteRole?.Observations.Exploration,
                    remoteRole?.GenshinExploration,
                    static (left, right) => HoyoLabGenshinExplorationRules.ValuesEqual(left, right),
                    out var explorationAt,
                    out var genshinExploration)
                || !TryMergeObservation(
                    localRole?.Observations.Arbitration, localRole?.HsrArbitration,
                    remoteRole?.Observations.Arbitration, remoteRole?.HsrArbitration,
                    static (left, right) => HoyoLabHsrArbitrationRules.ValuesEqual(left, right),
                    out var arbitrationAt, out var hsrArbitration)
                || !TryMergeObservation(
                    localRole?.Observations.CurrencyWars, localRole?.HsrCurrencyWars,
                    remoteRole?.Observations.CurrencyWars, remoteRole?.HsrCurrencyWars,
                    static (left, right) => HoyoLabHsrCurrencyWarsRules.ValuesEqual(left, right),
                    out var currencyWarsAt, out var hsrCurrencyWars)
                || !TryMergeObservation(
                    localRole?.Observations.DivergentUniverse, localRole?.HsrDivergentUniverse,
                    remoteRole?.Observations.DivergentUniverse, remoteRole?.HsrDivergentUniverse,
                    static (left, right) => HoyoLabHsrDivergentUniverseRules.ValuesEqual(left, right),
                    out var divergentUniverseAt, out var hsrDivergentUniverse))
                return Conflict();

            DateTimeOffset? endgameAt;
            HoyoLabGenshinEndgameSnapshot? genshinEndgame;
            HoyoLabHsrEndgameSnapshot? hsrEndgame;
            HoyoLabZzzEndgameSnapshot? zzzEndgame = null;
            HoyoLabZzzBuildSnapshot? zzzBuilds = null;
            DateTimeOffset? buildsAt;
            HoyoLabGenshinBuildSnapshot? genshinBuilds;
            HoyoLabHsrBuildSnapshot? hsrBuilds;
            DateTimeOffset? eventsAt;
            HoyoLabGenshinEventsSnapshot? genshinEvents;
            HoyoLabHsrEventsSnapshot? hsrEvents;
            if (local.GameId == HoyoLabGameBundleRules.GenshinGameId)
            {
                if (!TryMergeObservation(
                        localRole?.Observations.Builds,
                        localRole?.GenshinBuilds,
                        remoteRole?.Observations.Builds,
                        remoteRole?.GenshinBuilds,
                        static (left, right) => HoyoLabGenshinBuildRules.ValuesEqual(left, right),
                        out buildsAt,
                        out genshinBuilds)
                    || !TryMergeObservation(
                        localRole?.Observations.Events, localRole?.GenshinEvents,
                        remoteRole?.Observations.Events, remoteRole?.GenshinEvents,
                        static (left, right) => HoyoLabGenshinEventsRules.ValuesEqual(left, right),
                        out eventsAt, out genshinEvents)
                    || !TryMergeObservation(
                        localRole?.Observations.Endgame, localRole?.GenshinEndgame,
                        remoteRole?.Observations.Endgame, remoteRole?.GenshinEndgame,
                        static (left, right) => HoyoLabGenshinEndgameRules.ValuesEqual(left, right),
                        out endgameAt, out genshinEndgame))
                    return Conflict();
                hsrBuilds = null;
                hsrEvents = null;
                hsrEndgame = null;
            }
            else if (local.GameId == HoyoLabGameBundleRules.GameId)
            {
                if (!TryMergeObservation(
                        localRole?.Observations.Builds,
                        localRole?.HsrBuilds,
                        remoteRole?.Observations.Builds,
                        remoteRole?.HsrBuilds,
                        static (left, right) => HoyoLabHsrBuildRules.ValuesEqual(left, right),
                        out buildsAt,
                        out hsrBuilds)
                    || !TryMergeObservation(
                        localRole?.Observations.Events, localRole?.HsrEvents,
                        remoteRole?.Observations.Events, remoteRole?.HsrEvents,
                        static (left, right) => HoyoLabHsrEventsRules.ValuesEqual(left, right),
                        out eventsAt, out hsrEvents)
                    || !TryMergeObservation(
                        localRole?.Observations.Endgame, localRole?.HsrEndgame,
                        remoteRole?.Observations.Endgame, remoteRole?.HsrEndgame,
                        static (left, right) => HoyoLabHsrEndgameRules.ValuesEqual(left, right),
                        out endgameAt, out hsrEndgame))
                    return Conflict();
                genshinBuilds = null;
                genshinEvents = null;
                genshinEndgame = null;
            }

            else
            {
                if (!TryMergeObservation(localRole?.Observations.Builds, localRole?.ZzzBuilds,
                        remoteRole?.Observations.Builds, remoteRole?.ZzzBuilds,
                        static (left, right) => HoyoLabZzzBuildRules.ValuesEqual(left, right), out buildsAt, out zzzBuilds)
                    || !TryMergeObservation(localRole?.Observations.Endgame, localRole?.ZzzEndgame,
                        remoteRole?.Observations.Endgame, remoteRole?.ZzzEndgame,
                        static (left, right) => HoyoLabZzzEndgameRules.ValuesEqual(left, right), out endgameAt, out zzzEndgame))
                    return Conflict();
                genshinBuilds = null;
                hsrBuilds = null;
                genshinEndgame = null;
                hsrEndgame = null;
                eventsAt = null;
                genshinEvents = null;
                hsrEvents = null;
            }

            var newestRoleObservation = Latest(divergentUniverseAt, Latest(currencyWarsAt, Latest(arbitrationAt, Latest(endgameAt, Latest(eventsAt, Latest(Latest(resourcesAt, achievementsAt), Latest(buildsAt, explorationAt)))))));
            if (!ApplyCapabilityTombstone(
                    capabilityTombstones,
                    binding,
                    HoyoLabGameBundleRules.Resources,
                    ref resourcesAt,
                    ref resource)
                || !ApplyCapabilityTombstone(
                    capabilityTombstones,
                    binding,
                    HoyoLabGameBundleRules.Achievements,
                    ref achievementsAt,
                    ref achievements)
                || !ApplyCapabilityTombstone(
                    capabilityTombstones,
                    binding,
                    HoyoLabGameBundleRules.Exploration,
                    ref explorationAt,
                    ref genshinExploration)
                || !ApplyCapabilityTombstone(
                    capabilityTombstones, binding, HoyoLabGameBundleRules.Arbitration,
                    ref arbitrationAt, ref hsrArbitration)
                || !ApplyCapabilityTombstone(
                    capabilityTombstones, binding, HoyoLabGameBundleRules.CurrencyWars,
                    ref currencyWarsAt, ref hsrCurrencyWars)
                || !ApplyCapabilityTombstone(
                    capabilityTombstones, binding, HoyoLabGameBundleRules.DivergentUniverse,
                    ref divergentUniverseAt, ref hsrDivergentUniverse))
                return Conflict();

            if (local.GameId == HoyoLabGameBundleRules.GenshinGameId)
            {
                if (!ApplyCapabilityTombstone(
                        capabilityTombstones,
                        binding,
                        HoyoLabGameBundleRules.Builds,
                        ref buildsAt,
                        ref genshinBuilds)
                    || !ApplyCapabilityTombstone(
                        capabilityTombstones, binding, HoyoLabGameBundleRules.Events,
                        ref eventsAt, ref genshinEvents)
                    || !ApplyCapabilityTombstone(
                        capabilityTombstones, binding, HoyoLabGameBundleRules.Endgame,
                        ref endgameAt, ref genshinEndgame))
                    return Conflict();
            }
            else if (local.GameId == HoyoLabGameBundleRules.GameId && (!ApplyCapabilityTombstone(
                         capabilityTombstones,
                         binding,
                         HoyoLabGameBundleRules.Builds,
                         ref buildsAt,
                         ref hsrBuilds)
                     || !ApplyCapabilityTombstone(
                         capabilityTombstones, binding, HoyoLabGameBundleRules.Events,
                         ref eventsAt, ref hsrEvents)
                    || !ApplyCapabilityTombstone(
                        capabilityTombstones, binding, HoyoLabGameBundleRules.Endgame,
                        ref endgameAt, ref hsrEndgame)))
                return Conflict();
            else if (local.GameId == HoyoLabGameBundleRules.ZzzGameId
                && (!ApplyCapabilityTombstone(capabilityTombstones, binding, HoyoLabGameBundleRules.Builds, ref buildsAt, ref zzzBuilds)
                    || !ApplyCapabilityTombstone(capabilityTombstones, binding, HoyoLabGameBundleRules.Endgame, ref endgameAt, ref zzzEndgame)))
                return Conflict();

            if (roleTombstones.TryGetValue(binding, out var roleTombstone))
            {
                if (newestRoleObservation is null
                    || roleTombstone.DeletedAt > newestRoleObservation)
                    continue;
                if (roleTombstone.DeletedAt == newestRoleObservation)
                    return Conflict();
                roleTombstones.Remove(binding);
            }

            var role = localRole?.Role ?? remoteRole?.Role;
            if (role is null) continue;
            roles.Add(new(
                role,
                new(
                    resourcesAt,
                    null,
                    buildsAt,
                    achievementsAt,
                    explorationAt,
                    endgameAt,
                    eventsAt,
                    null,
                    arbitrationAt,
                    currencyWarsAt,
                    divergentUniverseAt),
                resource,
                achievements?.ToArray(),
                genshinBuilds,
                hsrBuilds,
                genshinExploration,
                genshinEvents,
                hsrEvents,
                genshinEndgame,
                hsrEndgame, zzzBuilds, zzzEndgame, hsrArbitration, hsrCurrencyWars, hsrDivergentUniverse));
        }

        var orderedCapabilityTombstones = capabilityTombstones.Values
            .OrderBy(static tombstone => tombstone.DeletedAt)
            .ThenBy(static tombstone => tombstone.Binding.Server, StringComparer.Ordinal)
            .ThenBy(static tombstone => tombstone.Binding.RoleId, StringComparer.Ordinal)
            .ThenBy(static tombstone => tombstone.Capability, StringComparer.Ordinal)
            .ToArray();
        var orderedRoleTombstones = roleTombstones.Values
            .OrderBy(static tombstone => tombstone.DeletedAt)
            .ThenBy(static tombstone => tombstone.Binding.Server, StringComparer.Ordinal)
            .ThenBy(static tombstone => tombstone.Binding.RoleId, StringComparer.Ordinal)
            .ToArray();
        if (roles.Count > HoyoLabGameBundleRules.MaximumRoles
            || orderedCapabilityTombstones.Length > HoyoLabGameBundleRules.MaximumCapabilityTombstones
            || orderedRoleTombstones.Length > HoyoLabGameBundleRules.MaximumRoleTombstones)
            return Conflict();

        var merged = HoyoLabGameBundleRules.Normalize(new(
            local.SchemaVersion,
            local.GameId,
            roles,
            roles.Any(role => role.Role.Binding == local.SelectedRole)
                ? local.SelectedRole
                : roles.FirstOrDefault()?.Role.Binding,
            local.Consents,
            orderedCapabilityTombstones,
            orderedRoleTombstones));
        if (!HoyoLabGameBundleRules.IsValid(merged, utcNow)) return Conflict();
        return new(
            BundleEquals(local, merged)
                ? HoyoLabGameBundleMergeOutcome.Idempotent
                : HoyoLabGameBundleMergeOutcome.Merged,
            merged,
            BundleEquals(remote, merged));
    }

    private static bool TryMergeObservation<T>(
        DateTimeOffset? localAt,
        T? localValue,
        DateTimeOffset? remoteAt,
        T? remoteValue,
        Func<T, T, bool> valuesEqual,
        out DateTimeOffset? mergedAt,
        out T? mergedValue)
        where T : class
    {
        if (localAt is null)
        {
            mergedAt = remoteAt;
            mergedValue = remoteValue;
            return true;
        }
        if (remoteAt is null || localAt > remoteAt)
        {
            mergedAt = localAt;
            mergedValue = localValue;
            return true;
        }
        if (remoteAt > localAt)
        {
            mergedAt = remoteAt;
            mergedValue = remoteValue;
            return true;
        }

        mergedAt = localAt;
        mergedValue = localValue;
        return valuesEqual(localValue!, remoteValue!);
    }

    private static bool ApplyCapabilityTombstone<T>(
        IDictionary<(PublisherRoleBinding Binding, string Capability), HoyoLabCapabilityTombstone> tombstones,
        PublisherRoleBinding binding,
        string capability,
        ref DateTimeOffset? observedAt,
        ref T? value)
        where T : class
    {
        var identity = (binding, capability);
        if (!tombstones.TryGetValue(identity, out var tombstone)) return true;
        if (observedAt is null || tombstone.DeletedAt > observedAt)
        {
            observedAt = null;
            value = null;
            return true;
        }
        if (tombstone.DeletedAt == observedAt) return false;
        tombstones.Remove(identity);
        return true;
    }

    private static Dictionary<(PublisherRoleBinding Binding, string Capability), HoyoLabCapabilityTombstone>
        LatestCapabilityTombstones(HoyoLabGameBundle local, HoyoLabGameBundle remote)
    {
        var latest = new Dictionary<
            (PublisherRoleBinding Binding, string Capability),
            HoyoLabCapabilityTombstone>();
        foreach (var tombstone in local.CapabilityTombstones.Concat(remote.CapabilityTombstones))
        {
            var identity = (tombstone.Binding, tombstone.Capability);
            if (!latest.TryGetValue(identity, out var existing)
                || tombstone.DeletedAt > existing.DeletedAt)
                latest[identity] = tombstone;
        }
        return latest;
    }

    private static Dictionary<PublisherRoleBinding, HoyoLabRoleTombstone> LatestRoleTombstones(
        HoyoLabGameBundle local,
        HoyoLabGameBundle remote)
    {
        var latest = new Dictionary<PublisherRoleBinding, HoyoLabRoleTombstone>();
        foreach (var tombstone in local.RoleTombstones.Concat(remote.RoleTombstones))
        {
            if (!latest.TryGetValue(tombstone.Binding, out var existing)
                || tombstone.DeletedAt > existing.DeletedAt)
                latest[tombstone.Binding] = tombstone;
        }
        return latest;
    }

    private static DateTimeOffset? Latest(DateTimeOffset? left, DateTimeOffset? right)
    {
        if (left is null) return right;
        if (right is null) return left;
        return left > right ? left : right;
    }

    private static bool BundleEquals(HoyoLabGameBundle left, HoyoLabGameBundle right) =>
        left.SchemaVersion == right.SchemaVersion
        && string.Equals(left.GameId, right.GameId, StringComparison.Ordinal)
        && left.SelectedRole == right.SelectedRole
        && left.Consents == right.Consents
        && left.Roles.Count == right.Roles.Count
        && left.Roles.Zip(right.Roles).All(static pair => RoleEquals(pair.First, pair.Second))
        && left.CapabilityTombstones.SequenceEqual(right.CapabilityTombstones)
        && left.RoleTombstones.SequenceEqual(right.RoleTombstones);

    private static bool RoleEquals(HoyoLabGameBundleRole left, HoyoLabGameBundleRole right) =>
        left.Role == right.Role
        && left.Observations == right.Observations
        && left.Resource == right.Resource
        && (left.CompletedHsrAchievementIds is null
            ? right.CompletedHsrAchievementIds is null
            : right.CompletedHsrAchievementIds is not null
                && left.CompletedHsrAchievementIds.SequenceEqual(right.CompletedHsrAchievementIds))
        && HoyoLabGenshinBuildRules.ValuesEqual(left.GenshinBuilds, right.GenshinBuilds)
        && HoyoLabHsrBuildRules.ValuesEqual(left.HsrBuilds, right.HsrBuilds)
        && HoyoLabGenshinExplorationRules.ValuesEqual(left.GenshinExploration, right.GenshinExploration)
        && HoyoLabGenshinEventsRules.ValuesEqual(left.GenshinEvents, right.GenshinEvents)
        && HoyoLabHsrEventsRules.ValuesEqual(left.HsrEvents, right.HsrEvents)
        && HoyoLabGenshinEndgameRules.ValuesEqual(left.GenshinEndgame, right.GenshinEndgame)
        && HoyoLabHsrEndgameRules.ValuesEqual(left.HsrEndgame, right.HsrEndgame)
        && HoyoLabHsrArbitrationRules.ValuesEqual(left.HsrArbitration, right.HsrArbitration)
        && HoyoLabHsrCurrencyWarsRules.ValuesEqual(left.HsrCurrencyWars, right.HsrCurrencyWars)
        && HoyoLabHsrDivergentUniverseRules.ValuesEqual(left.HsrDivergentUniverse, right.HsrDivergentUniverse)
        && HoyoLabZzzBuildRules.ValuesEqual(left.ZzzBuilds, right.ZzzBuilds)
        && HoyoLabZzzEndgameRules.ValuesEqual(left.ZzzEndgame, right.ZzzEndgame);

    private static HoyoLabGameBundleMergeResult Conflict() =>
        new(HoyoLabGameBundleMergeOutcome.Conflict, null);
}
