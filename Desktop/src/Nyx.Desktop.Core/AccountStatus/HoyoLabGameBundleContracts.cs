namespace Nyx.Desktop.Core.AccountStatus;

public sealed record HoyoLabCapabilityConsentSet(
    bool Resources,
    bool Inventory,
    bool Builds,
    bool Achievements,
    bool Exploration,
    bool Endgame,
    bool Events,
    bool Currency,
    bool Arbitration = false,
    bool CurrencyWars = false,
    bool DivergentUniverse = false)
{
    public override string ToString() => nameof(HoyoLabCapabilityConsentSet);

    public bool IsEnabled(string capability) => capability switch
    {
        HoyoLabGameBundleRules.Resources => Resources,
        HoyoLabGameBundleRules.Inventory => Inventory,
        HoyoLabGameBundleRules.Builds => Builds,
        HoyoLabGameBundleRules.Achievements => Achievements,
        HoyoLabGameBundleRules.Exploration => Exploration,
        HoyoLabGameBundleRules.Endgame => Endgame,
        HoyoLabGameBundleRules.Events => Events,
        HoyoLabGameBundleRules.Currency => Currency,
        HoyoLabGameBundleRules.Arbitration => Arbitration,
        HoyoLabGameBundleRules.CurrencyWars => CurrencyWars,
        HoyoLabGameBundleRules.DivergentUniverse => DivergentUniverse,
        _ => false,
    };
}

public sealed record HoyoLabCapabilityObservations(
    DateTimeOffset? Resources,
    DateTimeOffset? Inventory,
    DateTimeOffset? Builds,
    DateTimeOffset? Achievements,
    DateTimeOffset? Exploration,
    DateTimeOffset? Endgame,
    DateTimeOffset? Events,
    DateTimeOffset? Currency,
    DateTimeOffset? Arbitration = null,
    DateTimeOffset? CurrencyWars = null,
    DateTimeOffset? DivergentUniverse = null)
{
    public override string ToString() => nameof(HoyoLabCapabilityObservations);
}

public sealed record HoyoLabGameBundleRole(
    PublisherRoleRecord Role,
    HoyoLabCapabilityObservations Observations,
    PublisherResourceSnapshot? Resource,
    IReadOnlyList<long>? CompletedHsrAchievementIds,
    HoyoLabGenshinBuildSnapshot? GenshinBuilds = null,
    HoyoLabHsrBuildSnapshot? HsrBuilds = null,
    HoyoLabGenshinExplorationSnapshot? GenshinExploration = null,
    HoyoLabGenshinEventsSnapshot? GenshinEvents = null,
    HoyoLabHsrEventsSnapshot? HsrEvents = null,
    HoyoLabGenshinEndgameSnapshot? GenshinEndgame = null,
    HoyoLabHsrEndgameSnapshot? HsrEndgame = null,
    HoyoLabZzzBuildSnapshot? ZzzBuilds = null,
    HoyoLabZzzEndgameSnapshot? ZzzEndgame = null,
    HoyoLabHsrArbitrationSnapshot? HsrArbitration = null,
    HoyoLabHsrCurrencyWarsSnapshot? HsrCurrencyWars = null,
    HoyoLabHsrDivergentUniverseSnapshot? HsrDivergentUniverse = null)
{
    public override string ToString() => nameof(HoyoLabGameBundleRole);
}

public sealed record HoyoLabCapabilityTombstone(
    PublisherRoleBinding Binding,
    string Capability,
    DateTimeOffset DeletedAt)
{
    public override string ToString() => nameof(HoyoLabCapabilityTombstone);
}

public sealed record HoyoLabRoleTombstone(
    PublisherRoleBinding Binding,
    DateTimeOffset DeletedAt)
{
    public override string ToString() => nameof(HoyoLabRoleTombstone);
}

public sealed record HoyoLabGameBundle(
    int SchemaVersion,
    string GameId,
    IReadOnlyList<HoyoLabGameBundleRole> Roles,
    PublisherRoleBinding? SelectedRole,
    HoyoLabCapabilityConsentSet Consents,
    IReadOnlyList<HoyoLabCapabilityTombstone> CapabilityTombstones,
    IReadOnlyList<HoyoLabRoleTombstone> RoleTombstones)
{
    public override string ToString() => nameof(HoyoLabGameBundle);
}

public static class HoyoLabGameBundleRules
{
    public const int SchemaVersion = 5;
    public const int MaximumRoles = 8;
    // ponytail: bounded local history; raise 64 only if real role churn requires it.
    public const int MaximumRoleTombstones = 64;
    public const int MaximumCapabilityTombstones = MaximumRoles * 11;
    public const int MaximumAchievementIds = 10_000;
    public const long MaximumAchievementId = 9_007_199_254_740_991;
    public const string GameId = "hsr";
    public const string GenshinGameId = "gi";
    public const string ZzzGameId = "zzz";
    public const string Resources = "resources";
    public const string Inventory = "inventory";
    public const string Builds = "builds";
    public const string Achievements = "achievements";
    public const string Exploration = "exploration";
    public const string Endgame = "endgame";
    public const string Events = "events";
    public const string Currency = "currency";
    public const string Arbitration = "arbitration";
    public const string CurrencyWars = "currencyWars";
    public const string DivergentUniverse = "divergentUniverse";

    public static IReadOnlyList<string> Capabilities { get; } = Array.AsReadOnly(
    [
        Resources,
        Inventory,
        Builds,
        Achievements,
        Exploration,
        Endgame,
        Events,
        Currency,
        Arbitration,
        CurrencyWars,
        DivergentUniverse,
    ]);

    public static bool IsValid(HoyoLabGameBundle? bundle, DateTimeOffset utcNow)
    {
        if (bundle is null
            || bundle.SchemaVersion != SchemaVersion
            || !IsSupportedGame(bundle.GameId)
            || bundle.Roles is null
            || bundle.Roles.Count > MaximumRoles
            || bundle.Consents is null
            || bundle.CapabilityTombstones is null
            || bundle.RoleTombstones is null
            || bundle.CapabilityTombstones.Count > MaximumCapabilityTombstones
            || bundle.RoleTombstones.Count > MaximumRoleTombstones
            || bundle.Consents.Inventory
            || bundle.GameId != GenshinGameId && bundle.Consents.Exploration
            || bundle.Consents.Currency)
            return false;
        if (bundle.GameId != GameId && (bundle.Consents.Achievements || bundle.Consents.Arbitration || bundle.Consents.CurrencyWars || bundle.Consents.DivergentUniverse)
            || bundle.GameId == ZzzGameId && bundle.Consents.Events)
            return false;

        var active = new HashSet<PublisherRoleBinding>();
        foreach (var role in bundle.Roles)
        {
            if (!IsValidRole(bundle.GameId, role, bundle.Consents, utcNow)
                || !active.Add(role.Role.Binding))
                return false;
        }
        if (active.Count == 0)
        {
            if (bundle.SelectedRole is not null || bundle.RoleTombstones.Count == 0) return false;
        }
        else if (bundle.SelectedRole is null || !active.Contains(bundle.SelectedRole))
        {
            return false;
        }

        var capabilityIdentities = new HashSet<(PublisherRoleBinding, string)>();
        HoyoLabCapabilityTombstone? previousCapability = null;
        foreach (var tombstone in bundle.CapabilityTombstones)
        {
            if (tombstone is null
                || tombstone.Binding is null
                || !PublisherAccountCatalog.IsValidRoleBinding(bundle.GameId, tombstone.Binding)
                || !IsValidTombstoneCapability(bundle.GameId, tombstone.Capability)
                || !capabilityIdentities.Add((tombstone.Binding, tombstone.Capability))
                || !IsValidTimestamp(tombstone.DeletedAt, utcNow)
                || (previousCapability is not null
                    && Compare(previousCapability, tombstone) >= 0))
                return false;
            previousCapability = tombstone;
        }

        var roleTombstoneIdentities = new HashSet<PublisherRoleBinding>();
        HoyoLabRoleTombstone? previousRole = null;
        foreach (var tombstone in bundle.RoleTombstones)
        {
            if (tombstone is null
                || tombstone.Binding is null
                || !PublisherAccountCatalog.IsValidRoleBinding(bundle.GameId, tombstone.Binding)
                || active.Contains(tombstone.Binding)
                || !roleTombstoneIdentities.Add(tombstone.Binding)
                || !IsValidTimestamp(tombstone.DeletedAt, utcNow)
                || (previousRole is not null && Compare(previousRole, tombstone) >= 0))
                return false;
            previousRole = tombstone;
        }

        foreach (var tombstone in bundle.CapabilityTombstones)
        {
            if (!active.Contains(tombstone.Binding)
                && !roleTombstoneIdentities.Contains(tombstone.Binding))
                return false;
            var activeRole = bundle.Roles.FirstOrDefault(role => role.Role.Binding == tombstone.Binding);
            if (activeRole is null) continue;
            if (tombstone.Capability == Resources
                && (activeRole.Resource is not null
                    || activeRole.Observations.Resources is not null))
                return false;
            if (tombstone.Capability == Achievements
                && (activeRole.CompletedHsrAchievementIds is not null
                    || activeRole.Observations.Achievements is not null))
                return false;
            if (tombstone.Capability == Builds
                && (activeRole.GenshinBuilds is not null
                    || activeRole.HsrBuilds is not null
                    || activeRole.ZzzBuilds is not null
                    || activeRole.Observations.Builds is not null))
                return false;
            if (tombstone.Capability == Exploration
                && (activeRole.GenshinExploration is not null
                    || activeRole.Observations.Exploration is not null))
                return false;
            if (tombstone.Capability == Endgame
                && (activeRole.GenshinEndgame is not null || activeRole.HsrEndgame is not null
                    || activeRole.ZzzEndgame is not null || activeRole.Observations.Endgame is not null))
                return false;
            if (tombstone.Capability == Arbitration
                && (activeRole.HsrArbitration is not null || activeRole.Observations.Arbitration is not null))
                return false;
            if (tombstone.Capability == CurrencyWars
                && (activeRole.HsrCurrencyWars is not null || activeRole.Observations.CurrencyWars is not null))
                return false;
            if (tombstone.Capability == DivergentUniverse
                && (activeRole.HsrDivergentUniverse is not null || activeRole.Observations.DivergentUniverse is not null))
                return false;
            if (tombstone.Capability == Events
                && (activeRole.GenshinEvents is not null
                    || activeRole.HsrEvents is not null
                    || activeRole.Observations.Events is not null))
                return false;
        }
        return true;
    }

    public static HoyoLabGameBundle Normalize(HoyoLabGameBundle bundle) => bundle with
    {
        Roles = bundle.Roles.Select(static role => role with
        {
            Resource = role.Resource is null ? null : role.Resource with { IsStale = true },
            CompletedHsrAchievementIds = role.CompletedHsrAchievementIds?.ToArray(),
            GenshinBuilds = role.GenshinBuilds is null
                ? null
                : HoyoLabGenshinBuildRules.Normalize(role.GenshinBuilds),
            HsrBuilds = role.HsrBuilds is null
                ? null
                : HoyoLabHsrBuildRules.Normalize(role.HsrBuilds),
            GenshinExploration = role.GenshinExploration is null
                ? null
                : HoyoLabGenshinExplorationRules.Normalize(role.GenshinExploration),
            GenshinEvents = role.GenshinEvents is null
                ? null
                : HoyoLabGenshinEventsRules.Normalize(role.GenshinEvents),
            HsrEndgame = role.HsrEndgame is null ? null : HoyoLabHsrEndgameRules.Normalize(role.HsrEndgame),
            HsrArbitration = role.HsrArbitration is null ? null : HoyoLabHsrArbitrationRules.Normalize(role.HsrArbitration),
            HsrCurrencyWars = role.HsrCurrencyWars is null ? null : HoyoLabHsrCurrencyWarsRules.Normalize(role.HsrCurrencyWars),
            HsrDivergentUniverse = role.HsrDivergentUniverse is null ? null : HoyoLabHsrDivergentUniverseRules.Normalize(role.HsrDivergentUniverse),
            ZzzBuilds = role.ZzzBuilds is null ? null : HoyoLabZzzBuildRules.Normalize(role.ZzzBuilds),
            ZzzEndgame = role.ZzzEndgame is null ? null : HoyoLabZzzEndgameRules.Normalize(role.ZzzEndgame),
            GenshinEndgame = role.GenshinEndgame is null
                ? null
                : HoyoLabGenshinEndgameRules.Normalize(role.GenshinEndgame),
            HsrEvents = role.HsrEvents is null
                ? null
                : HoyoLabHsrEventsRules.Normalize(role.HsrEvents),
        }).ToArray(),
        CapabilityTombstones = bundle.CapabilityTombstones.ToArray(),
        RoleTombstones = bundle.RoleTombstones.ToArray(),
    };

    public static bool IsSupportedGame(string? gameId) => gameId is GameId or GenshinGameId or ZzzGameId;

    public static IReadOnlyList<string> SupportedGames { get; } = Array.AsReadOnly<string>([GameId, GenshinGameId, ZzzGameId]);

    public static bool SupportsLocalCapability(string gameId, string capability) =>
        IsSupportedGame(gameId)
        && (capability == Resources
            || capability == Builds
            || gameId != ZzzGameId && capability == Events
            || capability == Endgame
            || (gameId == GenshinGameId && capability == Exploration)
            || (gameId == GameId && capability is Achievements or Arbitration or CurrencyWars or DivergentUniverse));

    public static string ResourceName(string gameId) => gameId switch
    {
        GameId => "Trailblaze Power",
        GenshinGameId => "Original Resin",
        ZzzGameId => "Battery Charge",
        _ => string.Empty,
    };

    private static bool IsValidRole(
        string gameId,
        HoyoLabGameBundleRole? role,
        HoyoLabCapabilityConsentSet consents,
        DateTimeOffset utcNow)
    {
        if (role is null
            || role.Role is null
            || role.Observations is null
            || !PublisherRoleRecordRules.IsValid(gameId, role.Role)
            || !IsValidTimestamp(role.Observations.Resources, utcNow)
            || !IsValidTimestamp(role.Observations.Builds, utcNow)
            || !IsValidTimestamp(role.Observations.Achievements, utcNow)
            || !IsValidTimestamp(role.Observations.Exploration, utcNow)
            || !IsValidTimestamp(role.Observations.Events, utcNow)
            || role.Observations.Inventory is not null
            || !IsValidTimestamp(role.Observations.Endgame, utcNow)
            || !IsValidTimestamp(role.Observations.Arbitration, utcNow)
            || !IsValidTimestamp(role.Observations.CurrencyWars, utcNow)
            || !IsValidTimestamp(role.Observations.DivergentUniverse, utcNow)
            || role.Observations.Currency is not null)
            return false;

        if (role.Resource is { } resource
            && (!consents.Resources
                || resource.GameId != gameId
                || resource.ResourceName != ResourceName(gameId)
                || resource.Current is < 0 or > 10_000
                || resource.Maximum is <= 0 or > 10_000
                || resource.Current > resource.Maximum
                || resource.RecoverySeconds is < 0 or > 14 * 24 * 60 * 60
                || resource.Reserve is < 0 or > 10_000
                || !IsValidTimestamp(resource.ObservedAt, utcNow)
                || resource.ObservedAt != role.Observations.Resources))
            return false;
        if (role.Resource is null && role.Observations.Resources is not null)
            return false;

        if (role.Observations.Builds is not null)
        {
            if (!consents.Builds
                || gameId == GenshinGameId
                    && (role.HsrBuilds is not null || role.ZzzBuilds is not null
                        || !HoyoLabGenshinBuildRules.IsValid(role.GenshinBuilds))
                || gameId == GameId
                    && (role.GenshinBuilds is not null || role.ZzzBuilds is not null
                        || !HoyoLabHsrBuildRules.IsValid(role.HsrBuilds))
                || gameId == ZzzGameId
                    && (role.GenshinBuilds is not null || role.HsrBuilds is not null
                        || !HoyoLabZzzBuildRules.IsValid(role.ZzzBuilds)))
                return false;
        }
        else if (role.GenshinBuilds is not null || role.HsrBuilds is not null || role.ZzzBuilds is not null)
        {
            return false;
        }

        if (role.Observations.Exploration is not null)
        {
            if (gameId != GenshinGameId
                || !consents.Exploration
                || !HoyoLabGenshinExplorationRules.IsValid(role.GenshinExploration))
                return false;
        }
        else if (role.GenshinExploration is not null)
        {
            return false;
        }

        if (role.Observations.Endgame is not null)
        {
            if (!consents.Endgame
                || gameId == GenshinGameId && (role.HsrEndgame is not null || role.ZzzEndgame is not null || !HoyoLabGenshinEndgameRules.IsValid(role.GenshinEndgame))
                || gameId == GameId && (role.GenshinEndgame is not null || role.ZzzEndgame is not null || !HoyoLabHsrEndgameRules.IsValid(role.HsrEndgame))
                || gameId == ZzzGameId && (role.GenshinEndgame is not null || role.HsrEndgame is not null || !HoyoLabZzzEndgameRules.IsValid(role.ZzzEndgame))) return false;
        }
        else if (role.GenshinEndgame is not null || role.HsrEndgame is not null || role.ZzzEndgame is not null) return false;

        if (role.Observations.Arbitration is not null)
        {
            if (gameId != GameId || !consents.Arbitration || !HoyoLabHsrArbitrationRules.IsValid(role.HsrArbitration))
                return false;
        }
        else if (role.HsrArbitration is not null) return false;

        if (role.Observations.CurrencyWars is not null)
        {
            if (gameId != GameId || !consents.CurrencyWars || !HoyoLabHsrCurrencyWarsRules.IsValid(role.HsrCurrencyWars))
                return false;
        }
        else if (role.HsrCurrencyWars is not null) return false;

        if (role.Observations.DivergentUniverse is not null)
        {
            if (gameId != GameId || !consents.DivergentUniverse || !HoyoLabHsrDivergentUniverseRules.IsValid(role.HsrDivergentUniverse))
                return false;
        }
        else if (role.HsrDivergentUniverse is not null) return false;

        if (role.Observations.Events is not null)
        {
            if (!consents.Events || gameId == ZzzGameId
                || gameId == GenshinGameId
                    && (role.HsrEvents is not null || !HoyoLabGenshinEventsRules.IsValid(role.GenshinEvents))
                || gameId == GameId
                    && (role.GenshinEvents is not null || !HoyoLabHsrEventsRules.IsValid(role.HsrEvents)))
                return false;
        }
        else if (role.GenshinEvents is not null || role.HsrEvents is not null)
        {
            return false;
        }

        if (role.CompletedHsrAchievementIds is { } ids)
        {
            if (gameId != GameId
                || !consents.Achievements
                || role.Observations.Achievements is null
                || ids.Count > MaximumAchievementIds)
                return false;
            long previous = 0;
            foreach (var id in ids)
            {
                if (id <= previous || id > MaximumAchievementId) return false;
                previous = id;
            }
        }
        else if (role.Observations.Achievements is not null)
        {
            return false;
        }
        return true;
    }

    private static bool IsValidTombstoneCapability(string gameId, string capability) =>
        gameId == GameId
            ? Capabilities.Contains(capability, StringComparer.Ordinal)
            : gameId == GenshinGameId ? capability is Resources or Builds or Exploration or Endgame or Events
                : capability is Resources or Builds or Endgame;

    private static bool IsValidTimestamp(DateTimeOffset? value, DateTimeOffset utcNow) =>
        value is null || IsValidTimestamp(value.Value, utcNow);

    private static bool IsValidTimestamp(DateTimeOffset value, DateTimeOffset utcNow)
    {
        var now = utcNow.ToUniversalTime();
        var maximum = now > DateTimeOffset.MaxValue.AddMinutes(-5)
            ? DateTimeOffset.MaxValue
            : now.AddMinutes(5);
        return value.Offset == TimeSpan.Zero
            && value >= DateTimeOffset.UnixEpoch
            && value <= maximum
            && value.Ticks % TimeSpan.TicksPerSecond == 0;
    }

    private static int Compare(
        HoyoLabCapabilityTombstone left,
        HoyoLabCapabilityTombstone right)
    {
        var timestamp = left.DeletedAt.CompareTo(right.DeletedAt);
        if (timestamp != 0) return timestamp;
        var server = string.CompareOrdinal(left.Binding.Server, right.Binding.Server);
        if (server != 0) return server;
        var roleId = string.CompareOrdinal(left.Binding.RoleId, right.Binding.RoleId);
        return roleId != 0
            ? roleId
            : string.CompareOrdinal(left.Capability, right.Capability);
    }

    private static int Compare(HoyoLabRoleTombstone left, HoyoLabRoleTombstone right)
    {
        var timestamp = left.DeletedAt.CompareTo(right.DeletedAt);
        if (timestamp != 0) return timestamp;
        var server = string.CompareOrdinal(left.Binding.Server, right.Binding.Server);
        return server != 0
            ? server
            : string.CompareOrdinal(left.Binding.RoleId, right.Binding.RoleId);
    }
}
