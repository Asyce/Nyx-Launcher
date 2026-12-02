using System.Buffers;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Nyx.Desktop.Core.AccountStatus;

namespace Nyx.Desktop.Infrastructure.AccountStatus;

/// <summary>
/// Stores one bounded game data bundle below a HoYoLAB slot's protected root.
/// Publisher credentials and raw responses never enter this store.
/// </summary>
public sealed class HoyoLabGameBundleStore
{
    internal const int MaximumPlaintextBytes = 3 * 1024 * 1024;
    internal const int MaximumCiphertextBytes = 3 * 1024 * 1024;
    private static readonly UTF8Encoding StrictUtf8 = new(
        encoderShouldEmitUTF8Identifier: false,
        throwOnInvalidBytes: true);
    private readonly string protectedSlotRoot;
    private readonly string gameId;
    private readonly string root;
    private readonly string path;
    private readonly IPublisherRoleBindingProtector protector;
    private readonly IPublisherRoleBindingFileBoundary files;
    private readonly TimeProvider clock;
    private readonly string mutationMutexName;

    internal string MutationMutexName => mutationMutexName;
    internal string BundlePath => path;

    public HoyoLabGameBundleStore(string protectedSlotRoot)
        : this(
            protectedSlotRoot,
            new WindowsCurrentUserRoleBindingProtector(),
            new SystemPublisherRoleBindingFileBoundary(),
            TimeProvider.System,
            HoyoLabGameBundleRules.GameId)
    {
    }

    public HoyoLabGameBundleStore(string protectedSlotRoot, string gameId)
        : this(
            protectedSlotRoot,
            new WindowsCurrentUserRoleBindingProtector(),
            new SystemPublisherRoleBindingFileBoundary(),
            TimeProvider.System,
            gameId)
    {
    }

    internal HoyoLabGameBundleStore(
        string protectedSlotRoot,
        IPublisherRoleBindingProtector protector,
        IPublisherRoleBindingFileBoundary files,
        TimeProvider clock,
        string gameId = HoyoLabGameBundleRules.GameId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(protectedSlotRoot);
        if (!HoyoLabGameBundleRules.IsSupportedGame(gameId))
            throw new ArgumentOutOfRangeException(nameof(gameId));
        this.protectedSlotRoot = Path.GetFullPath(protectedSlotRoot);
        this.gameId = gameId;
        this.protector = protector ?? throw new ArgumentNullException(nameof(protector));
        this.files = files ?? throw new ArgumentNullException(nameof(files));
        this.clock = clock ?? throw new ArgumentNullException(nameof(clock));
        root = Path.GetFullPath(Path.Combine(
            this.protectedSlotRoot,
            ".protected-hoyolab-game-bundles"));
        path = Path.Combine(root, gameId + "-v2.bin");
        if (!IsContained(root) || !IsContained(path))
            throw new ArgumentException("Protected game bundle escaped its configured root.", nameof(protectedSlotRoot));
        mutationMutexName = "Local\\Pengo.Nyx.Desktop.HoyoLabGameBundle."
            + Convert.ToHexStringLower(SHA256.HashData(StrictUtf8.GetBytes(
                root.ToUpperInvariant())));
    }

    public HoyoLabGameBundle? TryLoad() => SerializeMutation<HoyoLabGameBundle?>(
        () =>
        {
            try
            {
                if (!ValidateExistingComponents(protectedSlotRoot)
                    || !ValidateExistingComponents(root)
                    || !ValidateExistingComponents(path))
                    return null;
                return ReadBundle(path);
            }
            catch (Exception exception) when (IsExpectedFailure(exception))
            {
                return null;
            }
        },
        null);

    public bool TrySave(HoyoLabGameBundle bundle) => SerializeMutation(
        () => TryWrite(bundle, requireMissing: false),
        false);

    public bool TryMigrateFromV1(
        PublisherRoleRecord role,
        PublisherResourceSnapshot? resource = null,
        PublisherRoleBinding? resourceBinding = null,
        CancellationToken cancellationToken = default,
        bool rememberGenshinBuilds = false,
        bool rememberHsrBuilds = false,
        bool rememberGenshinExploration = false,
        bool rememberGenshinEvents = false,
        bool rememberHsrEvents = false,
        bool rememberGenshinEndgame = false,
        bool rememberHsrEndgame = false,
        bool rememberZzzBuilds = false,
        bool rememberZzzEndgame = false) => SerializeMutation(
        () => TryMigrateFromV1Core(
            role,
            resource,
            resourceBinding,
            cancellationToken,
            rememberGenshinBuilds,
            rememberHsrBuilds,
            rememberGenshinExploration,
            rememberGenshinEvents,
            rememberHsrEvents,
            rememberGenshinEndgame,
            rememberHsrEndgame, rememberZzzBuilds, rememberZzzEndgame),
        false,
        cancellationToken);

    public bool TrySelectRole(
        PublisherRoleRecord role,
        CancellationToken cancellationToken = default)
    {
        if (role is null
            || !PublisherRoleRecordRules.IsValid(gameId, role))
            return false;
        return TryMutate(bundle => SelectRole(bundle, role), cancellationToken);
    }

    public bool TrySetCapabilityConsent(
        string capability,
        bool enabled,
        CancellationToken cancellationToken = default)
    {
        if (!HoyoLabGameBundleRules.SupportsLocalCapability(gameId, capability))
            return false;
        return TryMutate(
            bundle => SetCapabilityConsent(bundle, capability, enabled),
            cancellationToken);
    }

    public bool TryRecordResource(
        PublisherRoleBinding binding,
        PublisherResourceSnapshot resource,
        CancellationToken cancellationToken = default)
    {
        if (binding is null || resource is null || !IsExactUtcSecond(resource.ObservedAt))
            return false;
        return TryMutate(bundle => RecordResource(bundle, binding, resource), cancellationToken);
    }

    public bool TryRecordCompletedAchievements(
        PublisherRoleBinding binding,
        IReadOnlyList<long> completedIds,
        DateTimeOffset observedAt,
        CancellationToken cancellationToken = default)
    {
        if (binding is null
            || completedIds is null
            || gameId != HoyoLabGameBundleRules.GameId
            || completedIds.Count > HoyoLabGameBundleRules.MaximumAchievementIds
            || completedIds.Any(static id => id <= 0 || id > HoyoLabGameBundleRules.MaximumAchievementId)
            || !IsExactUtcSecond(observedAt))
            return false;
        var normalizedIds = completedIds.Distinct().Order().ToArray();
        return TryMutate(
            bundle => RecordAchievements(bundle, binding, normalizedIds, observedAt),
            cancellationToken);
    }

    public bool TryRecordZzzBuilds(
        PublisherRoleBinding binding,
        HoyoLabZzzBuildSnapshot builds,
        DateTimeOffset observedAt,
        CancellationToken cancellationToken = default)
    {
        if (binding is null
            || builds is null
            || gameId != HoyoLabGameBundleRules.ZzzGameId
            || !HoyoLabZzzBuildRules.IsValid(builds)
            || !IsExactUtcSecond(observedAt))
            return false;
        return TryMutate(
            bundle => RecordZzzBuilds(bundle, binding, builds, observedAt),
            cancellationToken);
    }

    public bool TryRecordGenshinBuilds(
        PublisherRoleBinding binding,
        HoyoLabGenshinBuildSnapshot builds,
        DateTimeOffset observedAt,
        CancellationToken cancellationToken = default)
    {
        if (binding is null
            || builds is null
            || gameId != HoyoLabGameBundleRules.GenshinGameId
            || !HoyoLabGenshinBuildRules.IsValid(builds)
            || !IsExactUtcSecond(observedAt))
            return false;
        return TryMutate(
            bundle => RecordGenshinBuilds(bundle, binding, builds, observedAt),
            cancellationToken);
    }

    public bool TryRecordHsrBuilds(
        PublisherRoleBinding binding,
        HoyoLabHsrBuildSnapshot builds,
        DateTimeOffset observedAt,
        CancellationToken cancellationToken = default)
    {
        if (binding is null
            || builds is null
            || gameId != HoyoLabGameBundleRules.GameId
            || !HoyoLabHsrBuildRules.IsValid(builds)
            || !IsExactUtcSecond(observedAt))
            return false;
        return TryMutate(
            bundle => RecordHsrBuilds(bundle, binding, builds, observedAt),
            cancellationToken);
    }

    public bool TryRecordGenshinExploration(
        PublisherRoleBinding binding,
        HoyoLabGenshinExplorationSnapshot exploration,
        DateTimeOffset observedAt,
        CancellationToken cancellationToken = default)
    {
        if (binding is null
            || gameId != HoyoLabGameBundleRules.GenshinGameId
            || !HoyoLabGenshinExplorationRules.IsValid(exploration)
            || !IsExactUtcSecond(observedAt))
            return false;
        return TryMutate(
            bundle => RecordGenshinExploration(bundle, binding, exploration, observedAt),
            cancellationToken);
    }

    public bool TryRecordGenshinEvents(
        PublisherRoleBinding binding,
        HoyoLabGenshinEventsSnapshot events,
        DateTimeOffset observedAt,
        CancellationToken cancellationToken = default)
    {
        if (binding is null
            || gameId != HoyoLabGameBundleRules.GenshinGameId
            || !HoyoLabGenshinEventsRules.IsValid(events)
            || !IsExactUtcSecond(observedAt))
            return false;
        return TryMutate(
            bundle => RecordGenshinEvents(bundle, binding, events, observedAt),
            cancellationToken);
    }

    public bool TryRecordGenshinEndgame(
        PublisherRoleBinding binding,
        HoyoLabGenshinEndgameSnapshot events,
        DateTimeOffset observedAt,
        CancellationToken cancellationToken = default)
    {
        if (binding is null
            || gameId != HoyoLabGameBundleRules.GenshinGameId
            || !HoyoLabGenshinEndgameRules.IsValid(events)
            || !IsExactUtcSecond(observedAt))
            return false;
        return TryMutate(
            bundle => RecordGenshinEndgame(bundle, binding, events, observedAt),
            cancellationToken);
    }

    public bool TryRecordZzzEndgame(
        PublisherRoleBinding binding,
        HoyoLabZzzEndgameSnapshot endgame,
        DateTimeOffset observedAt,
        CancellationToken cancellationToken = default)
    {
        if (binding is null
            || gameId != HoyoLabGameBundleRules.ZzzGameId
            || !HoyoLabZzzEndgameRules.IsValid(endgame)
            || !IsExactUtcSecond(observedAt))
            return false;
        return TryMutate(
            bundle => RecordZzzEndgame(bundle, binding, endgame, observedAt),
            cancellationToken);
    }

    public bool TryRecordHsrArbitration(
        PublisherRoleBinding binding,
        HoyoLabHsrArbitrationSnapshot arbitration,
        DateTimeOffset observedAt,
        CancellationToken cancellationToken = default)
    {
        if (binding is null
            || gameId != HoyoLabGameBundleRules.GameId
            || !HoyoLabHsrArbitrationRules.IsValid(arbitration)
            || !IsExactUtcSecond(observedAt))
            return false;
        return TryMutate(
            bundle => RecordHsrArbitration(bundle, binding, arbitration, observedAt),
            cancellationToken);
    }

    public bool TryRecordHsrCurrencyWars(
        PublisherRoleBinding binding,
        HoyoLabHsrCurrencyWarsSnapshot currencyWars,
        DateTimeOffset observedAt,
        CancellationToken cancellationToken = default)
    {
        if (binding is null
            || gameId != HoyoLabGameBundleRules.GameId
            || !HoyoLabHsrCurrencyWarsRules.IsValid(currencyWars)
            || !IsExactUtcSecond(observedAt))
            return false;
        return TryMutate(
            bundle => RecordHsrCurrencyWars(bundle, binding, currencyWars, observedAt),
            cancellationToken);
    }

    public bool TryRecordHsrDivergentUniverse(
        PublisherRoleBinding binding,
        HoyoLabHsrDivergentUniverseSnapshot divergentUniverse,
        DateTimeOffset observedAt,
        CancellationToken cancellationToken = default)
    {
        if (binding is null
            || gameId != HoyoLabGameBundleRules.GameId
            || !HoyoLabHsrDivergentUniverseRules.IsValid(divergentUniverse)
            || !IsExactUtcSecond(observedAt))
            return false;
        return TryMutate(
            bundle => RecordHsrDivergentUniverse(bundle, binding, divergentUniverse, observedAt),
            cancellationToken);
    }

    public bool TryRecordHsrEndgame(
        PublisherRoleBinding binding,
        HoyoLabHsrEndgameSnapshot endgame,
        DateTimeOffset observedAt,
        CancellationToken cancellationToken = default)
    {
        if (binding is null
            || gameId != HoyoLabGameBundleRules.GameId
            || !HoyoLabHsrEndgameRules.IsValid(endgame)
            || !IsExactUtcSecond(observedAt))
            return false;
        return TryMutate(
            bundle => RecordHsrEndgame(bundle, binding, endgame, observedAt),
            cancellationToken);
    }

    public bool TryRecordHsrEvents(
        PublisherRoleBinding binding,
        HoyoLabHsrEventsSnapshot events,
        DateTimeOffset observedAt,
        CancellationToken cancellationToken = default)
    {
        if (binding is null
            || gameId != HoyoLabGameBundleRules.GameId
            || !HoyoLabHsrEventsRules.IsValid(events)
            || !IsExactUtcSecond(observedAt))
            return false;
        return TryMutate(
            bundle => RecordHsrEvents(bundle, binding, events, observedAt),
            cancellationToken);
    }

    public bool TryDeleteRole(
        PublisherRoleBinding binding,
        CancellationToken cancellationToken = default)
    {
        if (binding is null
            || !PublisherAccountCatalog.IsValidRoleBinding(gameId, binding))
            return false;
        return TryMutate(bundle => DeleteRole(bundle, binding), cancellationToken);
    }

    public bool TryDelete() => SerializeMutation(TryDeleteCore, false);

    private bool TryMigrateFromV1Core(
        PublisherRoleRecord role,
        PublisherResourceSnapshot? resource,
        PublisherRoleBinding? resourceBinding,
        CancellationToken cancellationToken,
        bool rememberGenshinBuilds,
        bool rememberHsrBuilds,
        bool rememberGenshinExploration,
        bool rememberGenshinEvents,
        bool rememberHsrEvents,
        bool rememberGenshinEndgame,
        bool rememberHsrEndgame,
        bool rememberZzzBuilds,
        bool rememberZzzEndgame)
    {
        ArgumentNullException.ThrowIfNull(role);
        if (!PublisherRoleRecordRules.IsValid(gameId, role)
            || (resource is null) != (resourceBinding is null)
            || (resourceBinding is not null && resourceBinding != role.Binding))
            return false;

        var observedAt = resource?.ObservedAt;
        var migrated = new HoyoLabGameBundle(
            HoyoLabGameBundleRules.SchemaVersion,
            gameId,
            [
                new(
                    role,
                    new(
                        observedAt,
                        null,
                        null,
                        null,
                        null,
                        null,
                        null,
                        null),
                    resource,
                    null),
            ],
            role.Binding,
            new(
                Resources: true,
                Inventory: false,
                Builds: gameId == HoyoLabGameBundleRules.GenshinGameId && rememberGenshinBuilds
                    || gameId == HoyoLabGameBundleRules.GameId && rememberHsrBuilds
                    || gameId == HoyoLabGameBundleRules.ZzzGameId && rememberZzzBuilds,
                Achievements: gameId == HoyoLabGameBundleRules.GameId,
                Exploration: gameId == HoyoLabGameBundleRules.GenshinGameId && rememberGenshinExploration,
                Endgame: gameId == HoyoLabGameBundleRules.GenshinGameId && rememberGenshinEndgame
                    || gameId == HoyoLabGameBundleRules.GameId && rememberHsrEndgame
                    || gameId == HoyoLabGameBundleRules.ZzzGameId && rememberZzzEndgame,
                Events: gameId == HoyoLabGameBundleRules.GenshinGameId && rememberGenshinEvents
                    || gameId == HoyoLabGameBundleRules.GameId && rememberHsrEvents,
                Currency: false),
            Array.Empty<HoyoLabCapabilityTombstone>(),
            Array.Empty<HoyoLabRoleTombstone>());
        return TryWrite(
            migrated,
            requireMissing: true,
            cancellationToken: cancellationToken);
    }

    private bool TryMutate(
        Func<HoyoLabGameBundle, HoyoLabGameBundle?> mutation,
        CancellationToken cancellationToken = default) =>
        SerializeMutation(
            () =>
            {
                try
                {
                    var current = ReadBundle(path);
                    if (current is null) return false;
                    var updated = mutation(current);
                    return updated is not null
                        && (ReferenceEquals(updated, current)
                            || TryWrite(
                                updated,
                                requireMissing: false,
                                cancellationToken: cancellationToken));
                }
                catch (Exception exception) when (IsExpectedFailure(exception))
                {
                    return false;
                }
            },
            false,
            cancellationToken);

    private HoyoLabGameBundle? SelectRole(
        HoyoLabGameBundle bundle,
        PublisherRoleRecord role)
    {
        var now = UtcNowSecond();
        var roles = bundle.Roles.ToList();
        var index = roles.FindIndex(item => item.Role.Binding == role.Binding);
        if (index < 0)
        {
            if (roles.Count >= HoyoLabGameBundleRules.MaximumRoles) return null;
            roles.Add(new(role, EmptyObservations(), null, null));
        }
        else
        {
            roles[index] = roles[index] with { Role = role };
        }

        var exactTombstone = bundle.RoleTombstones.FirstOrDefault(item => item.Binding == role.Binding);
        if (exactTombstone is not null && exactTombstone.DeletedAt >= now) return null;
        var tombstones = bundle.RoleTombstones
            .Where(item => item.Binding != role.Binding)
            .ToArray();
        var capabilityTombstones = bundle.CapabilityTombstones.ToList();
        var protectedCapabilities = new HashSet<(PublisherRoleBinding, string)>();
        if (exactTombstone is not null)
        {
            foreach (var capability in SupportedCapabilities())
            {
                UpsertCapabilityTombstone(
                    capabilityTombstones,
                    role.Binding,
                    capability,
                    exactTombstone.DeletedAt);
                protectedCapabilities.Add((role.Binding, capability));
            }
        }
        if (index >= 0
            && roles[index].Role == bundle.Roles[index].Role
            && bundle.SelectedRole == role.Binding
            && tombstones.Length == bundle.RoleTombstones.Count)
            return bundle;
        var active = roles.Select(item => item.Role.Binding).ToHashSet();
        return bundle with
        {
            Roles = roles,
            SelectedRole = role.Binding,
            CapabilityTombstones = PruneCapabilityTombstones(
                capabilityTombstones,
                active,
                tombstones.Select(item => item.Binding).ToHashSet(),
                protectedCapabilities),
            RoleTombstones = tombstones,
        };
    }

    private HoyoLabGameBundle? SetCapabilityConsent(
        HoyoLabGameBundle bundle,
        string capability,
        bool enabled)
    {
        if (enabled)
        {
            if (bundle.Consents.IsEnabled(capability)) return bundle;
            return bundle with
            {
                Consents = SetConsent(bundle.Consents, capability, true),
            };
        }

        var now = UtcNowSecond();
        var protectedIdentities = bundle.Roles
            .Select(role => (role.Role.Binding, capability))
            .ToHashSet();
        var tombstones = bundle.CapabilityTombstones.ToList();
        foreach (var role in bundle.Roles)
        {
            var deletedAt = StrictDeletionTimestamp(
                now,
                ObservationFor(role, capability));
            if (deletedAt is null) return null;
            UpsertCapabilityTombstone(
                tombstones,
                role.Role.Binding,
                capability,
                deletedAt.Value);
        }
        return bundle with
        {
            Roles = bundle.Roles.Select(role => ClearCapability(role, capability)).ToArray(),
            Consents = SetConsent(bundle.Consents, capability, false),
            CapabilityTombstones = PruneCapabilityTombstones(
                tombstones,
                bundle.Roles.Select(role => role.Role.Binding).ToHashSet(),
                bundle.RoleTombstones.Select(item => item.Binding).ToHashSet(),
                protectedIdentities),
        };
    }

    private static HoyoLabGameBundle? RecordResource(
        HoyoLabGameBundle bundle,
        PublisherRoleBinding binding,
        PublisherResourceSnapshot resource)
    {
        if (!bundle.Consents.Resources) return null;
        var index = FindRole(bundle, binding);
        if (index < 0) return null;
        var role = bundle.Roles[index];
        var existingAt = role.Observations.Resources;
        var normalized = resource with { IsStale = true };
        if (existingAt > resource.ObservedAt) return null;
        if (existingAt == resource.ObservedAt)
            return role.Resource == normalized ? bundle : null;
        if (!CanReplaceTombstone(
                bundle.CapabilityTombstones,
                binding,
                HoyoLabGameBundleRules.Resources,
                resource.ObservedAt))
            return null;
        var roles = bundle.Roles.ToArray();
        roles[index] = role with
        {
            Observations = role.Observations with { Resources = resource.ObservedAt },
            Resource = normalized,
        };
        return bundle with
        {
            Roles = roles,
            CapabilityTombstones = RemoveOlderCapabilityTombstone(
                bundle.CapabilityTombstones,
                binding,
                HoyoLabGameBundleRules.Resources,
                resource.ObservedAt),
        };
    }

    private static HoyoLabGameBundle? RecordAchievements(
        HoyoLabGameBundle bundle,
        PublisherRoleBinding binding,
        IReadOnlyList<long> completedIds,
        DateTimeOffset observedAt)
    {
        if (!bundle.Consents.Achievements) return null;
        var index = FindRole(bundle, binding);
        if (index < 0) return null;
        var role = bundle.Roles[index];
        var existingAt = role.Observations.Achievements;
        if (existingAt > observedAt) return null;
        if (existingAt == observedAt)
            return role.CompletedHsrAchievementIds?.SequenceEqual(completedIds) == true
                ? bundle
                : null;
        if (!CanReplaceTombstone(
                bundle.CapabilityTombstones,
                binding,
                HoyoLabGameBundleRules.Achievements,
                observedAt))
            return null;
        var roles = bundle.Roles.ToArray();
        roles[index] = role with
        {
            Observations = role.Observations with { Achievements = observedAt },
            CompletedHsrAchievementIds = completedIds.ToArray(),
        };
        return bundle with
        {
            Roles = roles,
            CapabilityTombstones = RemoveOlderCapabilityTombstone(
                bundle.CapabilityTombstones,
                binding,
                HoyoLabGameBundleRules.Achievements,
                observedAt),
        };
    }

    private static HoyoLabGameBundle? RecordZzzBuilds(
        HoyoLabGameBundle bundle,
        PublisherRoleBinding binding,
        HoyoLabZzzBuildSnapshot builds,
        DateTimeOffset observedAt)
    {
        if (!bundle.Consents.Builds) return null;
        var index = FindRole(bundle, binding);
        if (index < 0) return null;
        var role = bundle.Roles[index];
        var existingAt = role.Observations.Builds;
        if (existingAt > observedAt) return null;
        if (existingAt == observedAt)
            return HoyoLabZzzBuildRules.ValuesEqual(role.ZzzBuilds, builds)
                ? bundle
                : null;
        if (!CanReplaceTombstone(
                bundle.CapabilityTombstones,
                binding,
                HoyoLabGameBundleRules.Builds,
                observedAt))
            return null;
        var roles = bundle.Roles.ToArray();
        roles[index] = role with
        {
            Observations = role.Observations with { Builds = observedAt },
            ZzzBuilds = HoyoLabZzzBuildRules.Normalize(builds),
        };
        return bundle with
        {
            Roles = roles,
            CapabilityTombstones = RemoveOlderCapabilityTombstone(
                bundle.CapabilityTombstones,
                binding,
                HoyoLabGameBundleRules.Builds,
                observedAt),
        };
    }

    private static HoyoLabGameBundle? RecordGenshinBuilds(
        HoyoLabGameBundle bundle,
        PublisherRoleBinding binding,
        HoyoLabGenshinBuildSnapshot builds,
        DateTimeOffset observedAt)
    {
        if (!bundle.Consents.Builds) return null;
        var index = FindRole(bundle, binding);
        if (index < 0) return null;
        var role = bundle.Roles[index];
        var existingAt = role.Observations.Builds;
        if (existingAt > observedAt) return null;
        if (existingAt == observedAt)
            return HoyoLabGenshinBuildRules.ValuesEqual(role.GenshinBuilds, builds)
                ? bundle
                : null;
        if (!CanReplaceTombstone(
                bundle.CapabilityTombstones,
                binding,
                HoyoLabGameBundleRules.Builds,
                observedAt))
            return null;
        var roles = bundle.Roles.ToArray();
        roles[index] = role with
        {
            Observations = role.Observations with { Builds = observedAt },
            GenshinBuilds = HoyoLabGenshinBuildRules.Normalize(builds),
        };
        return bundle with
        {
            Roles = roles,
            CapabilityTombstones = RemoveOlderCapabilityTombstone(
                bundle.CapabilityTombstones,
                binding,
                HoyoLabGameBundleRules.Builds,
                observedAt),
        };
    }

    private static HoyoLabGameBundle? RecordHsrBuilds(
        HoyoLabGameBundle bundle,
        PublisherRoleBinding binding,
        HoyoLabHsrBuildSnapshot builds,
        DateTimeOffset observedAt)
    {
        if (!bundle.Consents.Builds) return null;
        var index = FindRole(bundle, binding);
        if (index < 0) return null;
        var role = bundle.Roles[index];
        var existingAt = role.Observations.Builds;
        if (existingAt > observedAt) return null;
        if (existingAt == observedAt)
            return HoyoLabHsrBuildRules.ValuesEqual(role.HsrBuilds, builds)
                ? bundle
                : null;
        if (!CanReplaceTombstone(
                bundle.CapabilityTombstones,
                binding,
                HoyoLabGameBundleRules.Builds,
                observedAt))
            return null;
        var roles = bundle.Roles.ToArray();
        roles[index] = role with
        {
            Observations = role.Observations with { Builds = observedAt },
            HsrBuilds = HoyoLabHsrBuildRules.Normalize(builds),
        };
        return bundle with
        {
            Roles = roles,
            CapabilityTombstones = RemoveOlderCapabilityTombstone(
                bundle.CapabilityTombstones,
                binding,
                HoyoLabGameBundleRules.Builds,
                observedAt),
        };
    }

    private static HoyoLabGameBundle? RecordGenshinExploration(
        HoyoLabGameBundle bundle,
        PublisherRoleBinding binding,
        HoyoLabGenshinExplorationSnapshot exploration,
        DateTimeOffset observedAt)
    {
        if (!bundle.Consents.Exploration) return null;
        var index = FindRole(bundle, binding);
        if (index < 0) return null;
        var role = bundle.Roles[index];
        var existingAt = role.Observations.Exploration;
        if (existingAt > observedAt) return null;
        if (existingAt == observedAt)
            return HoyoLabGenshinExplorationRules.ValuesEqual(role.GenshinExploration, exploration)
                ? bundle
                : null;
        if (!CanReplaceTombstone(
                bundle.CapabilityTombstones,
                binding,
                HoyoLabGameBundleRules.Exploration,
                observedAt))
            return null;
        var roles = bundle.Roles.ToArray();
        roles[index] = role with
        {
            Observations = role.Observations with { Exploration = observedAt },
            GenshinExploration = HoyoLabGenshinExplorationRules.Normalize(exploration),
        };
        return bundle with
        {
            Roles = roles,
            CapabilityTombstones = RemoveOlderCapabilityTombstone(
                bundle.CapabilityTombstones,
                binding,
                HoyoLabGameBundleRules.Exploration,
                observedAt),
        };
    }

    private static HoyoLabGameBundle? RecordGenshinEvents(
        HoyoLabGameBundle bundle,
        PublisherRoleBinding binding,
        HoyoLabGenshinEventsSnapshot events,
        DateTimeOffset observedAt)
    {
        if (!bundle.Consents.Events) return null;
        var index = FindRole(bundle, binding);
        if (index < 0) return null;
        var role = bundle.Roles[index];
        var existingAt = role.Observations.Events;
        if (existingAt > observedAt) return null;
        if (existingAt == observedAt)
            return HoyoLabGenshinEventsRules.ValuesEqual(role.GenshinEvents, events)
                ? bundle
                : null;
        if (!CanReplaceTombstone(
                bundle.CapabilityTombstones,
                binding,
                HoyoLabGameBundleRules.Events,
                observedAt))
            return null;
        var roles = bundle.Roles.ToArray();
        roles[index] = role with
        {
            Observations = role.Observations with { Events = observedAt },
            GenshinEvents = HoyoLabGenshinEventsRules.Normalize(events),
        };
        return bundle with
        {
            Roles = roles,
            CapabilityTombstones = RemoveOlderCapabilityTombstone(
                bundle.CapabilityTombstones,
                binding,
                HoyoLabGameBundleRules.Events,
                observedAt),
        };
    }

    private static HoyoLabGameBundle? RecordGenshinEndgame(
        HoyoLabGameBundle bundle,
        PublisherRoleBinding binding,
        HoyoLabGenshinEndgameSnapshot events,
        DateTimeOffset observedAt)
    {
        if (!bundle.Consents.Endgame) return null;
        var index = FindRole(bundle, binding);
        if (index < 0) return null;
        var role = bundle.Roles[index];
        var existingAt = role.Observations.Endgame;
        if (existingAt > observedAt) return null;
        if (existingAt == observedAt)
            return HoyoLabGenshinEndgameRules.ValuesEqual(role.GenshinEndgame, events)
                ? bundle
                : null;
        if (!CanReplaceTombstone(
                bundle.CapabilityTombstones,
                binding,
                HoyoLabGameBundleRules.Endgame,
                observedAt))
            return null;
        var roles = bundle.Roles.ToArray();
        roles[index] = role with
        {
            Observations = role.Observations with { Endgame = observedAt },
            GenshinEndgame = HoyoLabGenshinEndgameRules.Normalize(events),
        };
        return bundle with
        {
            Roles = roles,
            CapabilityTombstones = RemoveOlderCapabilityTombstone(
                bundle.CapabilityTombstones,
                binding,
                HoyoLabGameBundleRules.Endgame,
                observedAt),
        };
    }

    private static HoyoLabGameBundle? RecordZzzEndgame(
        HoyoLabGameBundle bundle,
        PublisherRoleBinding binding,
        HoyoLabZzzEndgameSnapshot endgame,
        DateTimeOffset observedAt)
    {
        if (!bundle.Consents.Endgame) return null;
        var index = FindRole(bundle, binding);
        if (index < 0) return null;
        var role = bundle.Roles[index];
        var existingAt = role.Observations.Endgame;
        if (existingAt > observedAt) return null;
        if (existingAt == observedAt)
            return HoyoLabZzzEndgameRules.ValuesEqual(role.ZzzEndgame, endgame)
                ? bundle
                : null;
        if (!CanReplaceTombstone(
                bundle.CapabilityTombstones,
                binding,
                HoyoLabGameBundleRules.Endgame,
                observedAt))
            return null;
        var roles = bundle.Roles.ToArray();
        roles[index] = role with
        {
            Observations = role.Observations with { Endgame = observedAt },
            ZzzEndgame = HoyoLabZzzEndgameRules.Normalize(endgame),
        };
        return bundle with
        {
            Roles = roles,
            CapabilityTombstones = RemoveOlderCapabilityTombstone(
                bundle.CapabilityTombstones,
                binding,
                HoyoLabGameBundleRules.Endgame,
                observedAt),
        };
    }

    private static HoyoLabGameBundle? RecordHsrArbitration(
        HoyoLabGameBundle bundle,
        PublisherRoleBinding binding,
        HoyoLabHsrArbitrationSnapshot arbitration,
        DateTimeOffset observedAt)
    {
        if (!bundle.Consents.Arbitration) return null;
        var index = FindRole(bundle, binding);
        if (index < 0) return null;
        var role = bundle.Roles[index];
        var existingAt = role.Observations.Arbitration;
        if (existingAt > observedAt) return null;
        if (existingAt == observedAt)
            return HoyoLabHsrArbitrationRules.ValuesEqual(role.HsrArbitration, arbitration)
                ? bundle
                : null;
        if (!CanReplaceTombstone(
                bundle.CapabilityTombstones,
                binding,
                HoyoLabGameBundleRules.Arbitration,
                observedAt))
            return null;
        var roles = bundle.Roles.ToArray();
        roles[index] = role with
        {
            Observations = role.Observations with { Arbitration = observedAt },
            HsrArbitration = HoyoLabHsrArbitrationRules.Normalize(arbitration),
        };
        return bundle with
        {
            Roles = roles,
            CapabilityTombstones = RemoveOlderCapabilityTombstone(
                bundle.CapabilityTombstones,
                binding,
                HoyoLabGameBundleRules.Arbitration,
                observedAt),
        };
    }

    private static HoyoLabGameBundle? RecordHsrCurrencyWars(
        HoyoLabGameBundle bundle,
        PublisherRoleBinding binding,
        HoyoLabHsrCurrencyWarsSnapshot currencyWars,
        DateTimeOffset observedAt)
    {
        if (!bundle.Consents.CurrencyWars) return null;
        var index = FindRole(bundle, binding);
        if (index < 0) return null;
        var role = bundle.Roles[index];
        var existingAt = role.Observations.CurrencyWars;
        if (existingAt > observedAt) return null;
        if (existingAt == observedAt)
            return HoyoLabHsrCurrencyWarsRules.ValuesEqual(role.HsrCurrencyWars, currencyWars)
                ? bundle
                : null;
        if (!CanReplaceTombstone(
                bundle.CapabilityTombstones,
                binding,
                HoyoLabGameBundleRules.CurrencyWars,
                observedAt))
            return null;
        var roles = bundle.Roles.ToArray();
        roles[index] = role with
        {
            Observations = role.Observations with { CurrencyWars = observedAt },
            HsrCurrencyWars = HoyoLabHsrCurrencyWarsRules.Normalize(currencyWars),
        };
        return bundle with
        {
            Roles = roles,
            CapabilityTombstones = RemoveOlderCapabilityTombstone(
                bundle.CapabilityTombstones,
                binding,
                HoyoLabGameBundleRules.CurrencyWars,
                observedAt),
        };
    }

    private static HoyoLabGameBundle? RecordHsrDivergentUniverse(
        HoyoLabGameBundle bundle,
        PublisherRoleBinding binding,
        HoyoLabHsrDivergentUniverseSnapshot divergentUniverse,
        DateTimeOffset observedAt)
    {
        if (!bundle.Consents.DivergentUniverse) return null;
        var index = FindRole(bundle, binding);
        if (index < 0) return null;
        var role = bundle.Roles[index];
        var existingAt = role.Observations.DivergentUniverse;
        if (existingAt > observedAt) return null;
        if (existingAt == observedAt)
            return HoyoLabHsrDivergentUniverseRules.ValuesEqual(role.HsrDivergentUniverse, divergentUniverse)
                ? bundle
                : null;
        if (!CanReplaceTombstone(
                bundle.CapabilityTombstones,
                binding,
                HoyoLabGameBundleRules.DivergentUniverse,
                observedAt))
            return null;
        var roles = bundle.Roles.ToArray();
        roles[index] = role with
        {
            Observations = role.Observations with { DivergentUniverse = observedAt },
            HsrDivergentUniverse = HoyoLabHsrDivergentUniverseRules.Normalize(divergentUniverse),
        };
        return bundle with
        {
            Roles = roles,
            CapabilityTombstones = RemoveOlderCapabilityTombstone(
                bundle.CapabilityTombstones,
                binding,
                HoyoLabGameBundleRules.DivergentUniverse,
                observedAt),
        };
    }

    private static HoyoLabGameBundle? RecordHsrEndgame(
        HoyoLabGameBundle bundle,
        PublisherRoleBinding binding,
        HoyoLabHsrEndgameSnapshot endgame,
        DateTimeOffset observedAt)
    {
        if (!bundle.Consents.Endgame) return null;
        var index = FindRole(bundle, binding);
        if (index < 0) return null;
        var role = bundle.Roles[index];
        var existingAt = role.Observations.Endgame;
        if (existingAt > observedAt) return null;
        if (existingAt == observedAt)
            return HoyoLabHsrEndgameRules.ValuesEqual(role.HsrEndgame, endgame)
                ? bundle
                : null;
        if (!CanReplaceTombstone(
                bundle.CapabilityTombstones,
                binding,
                HoyoLabGameBundleRules.Endgame,
                observedAt))
            return null;
        var roles = bundle.Roles.ToArray();
        roles[index] = role with
        {
            Observations = role.Observations with { Endgame = observedAt },
            HsrEndgame = HoyoLabHsrEndgameRules.Normalize(endgame),
        };
        return bundle with
        {
            Roles = roles,
            CapabilityTombstones = RemoveOlderCapabilityTombstone(
                bundle.CapabilityTombstones,
                binding,
                HoyoLabGameBundleRules.Endgame,
                observedAt),
        };
    }

    private static HoyoLabGameBundle? RecordHsrEvents(
        HoyoLabGameBundle bundle,
        PublisherRoleBinding binding,
        HoyoLabHsrEventsSnapshot events,
        DateTimeOffset observedAt)
    {
        if (!bundle.Consents.Events) return null;
        var index = FindRole(bundle, binding);
        if (index < 0) return null;
        var role = bundle.Roles[index];
        var existingAt = role.Observations.Events;
        if (existingAt > observedAt) return null;
        if (existingAt == observedAt)
            return HoyoLabHsrEventsRules.ValuesEqual(role.HsrEvents, events)
                ? bundle
                : null;
        if (!CanReplaceTombstone(
                bundle.CapabilityTombstones,
                binding,
                HoyoLabGameBundleRules.Events,
                observedAt))
            return null;
        var roles = bundle.Roles.ToArray();
        roles[index] = role with
        {
            Observations = role.Observations with { Events = observedAt },
            HsrEvents = HoyoLabHsrEventsRules.Normalize(events),
        };
        return bundle with
        {
            Roles = roles,
            CapabilityTombstones = RemoveOlderCapabilityTombstone(
                bundle.CapabilityTombstones,
                binding,
                HoyoLabGameBundleRules.Events,
                observedAt),
        };
    }

    private HoyoLabGameBundle? DeleteRole(
        HoyoLabGameBundle bundle,
        PublisherRoleBinding binding)
    {
        if (!bundle.Roles.Any(role => role.Role.Binding == binding)) return null;
        var now = UtcNowSecond();
        var deletedRole = bundle.Roles.Single(role => role.Role.Binding == binding);
        var capabilityDeletions = SupportedCapabilities()
            .Select(capability => (
                capability,
                DeletedAt: StrictDeletionTimestamp(now, ObservationFor(deletedRole, capability))))
            .ToArray();
        var roleDeletedAt = StrictDeletionTimestamp(
            now,
            capabilityDeletions.Select(item => ObservationFor(deletedRole, item.capability)).Max());
        if (roleDeletedAt is null || capabilityDeletions.Any(item => item.DeletedAt is null))
            return null;
        var roles = bundle.Roles.Where(role => role.Role.Binding != binding).ToArray();
        var roleTombstones = bundle.RoleTombstones.ToList();
        UpsertRoleTombstone(
            roleTombstones,
            binding,
            roleDeletedAt.Value);
        var protectedRole = new HashSet<PublisherRoleBinding> { binding };
        var prunedRoles = PruneRoleTombstones(roleTombstones, protectedRole);

        var capabilityTombstones = bundle.CapabilityTombstones.ToList();
        var protectedCapabilities = new HashSet<(PublisherRoleBinding, string)>();
        foreach (var (capability, deletedAt) in capabilityDeletions)
        {
            UpsertCapabilityTombstone(
                capabilityTombstones,
                binding,
                capability,
                deletedAt!.Value);
            protectedCapabilities.Add((binding, capability));
        }
        var active = roles.Select(role => role.Role.Binding).ToHashSet();
        var deleted = prunedRoles.Select(item => item.Binding).ToHashSet();
        var selected = bundle.SelectedRole != binding
            ? bundle.SelectedRole
            : roles
                .OrderBy(role => role.Role.Binding.Server, StringComparer.Ordinal)
                .ThenBy(role => role.Role.Binding.RoleId, StringComparer.Ordinal)
                .Select(role => role.Role.Binding)
                .FirstOrDefault();
        return bundle with
        {
            Roles = roles,
            SelectedRole = selected,
            CapabilityTombstones = PruneCapabilityTombstones(
                capabilityTombstones,
                active,
                deleted,
                protectedCapabilities),
            RoleTombstones = prunedRoles,
        };
    }

    private bool TryDeleteCore()
    {
        try
        {
            if (!ValidateExistingComponents(protectedSlotRoot)
                || !ValidateExistingComponents(root)
                || !ValidateExistingComponents(path))
                return false;
            var entryExists = files.EntryExists(path);
            var fileExists = files.Exists(path);
            if (!entryExists && !fileExists) return true;
            if (entryExists != fileExists
                || (files.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                return false;
            files.Delete(path);
            return !files.EntryExists(path);
        }
        catch (Exception exception) when (IsExpectedFailure(exception))
        {
            return false;
        }
    }

    private DateTimeOffset UtcNowSecond()
    {
        var now = clock.GetUtcNow().ToUniversalTime();
        return new DateTimeOffset(
            now.Ticks - now.Ticks % TimeSpan.TicksPerSecond,
            TimeSpan.Zero);
    }

    private static bool IsExactUtcSecond(DateTimeOffset value) =>
        value.Offset == TimeSpan.Zero
        && value.Ticks % TimeSpan.TicksPerSecond == 0;

    private static HoyoLabCapabilityObservations EmptyObservations() => new(
        null, null, null, null, null, null, null, null);

    private IReadOnlyList<string> SupportedCapabilities() =>
        gameId == HoyoLabGameBundleRules.ZzzGameId
            ? [HoyoLabGameBundleRules.Resources, HoyoLabGameBundleRules.Builds, HoyoLabGameBundleRules.Endgame]
            : gameId == HoyoLabGameBundleRules.GameId
            ? [HoyoLabGameBundleRules.Resources, HoyoLabGameBundleRules.Builds,
                HoyoLabGameBundleRules.Achievements, HoyoLabGameBundleRules.Events, HoyoLabGameBundleRules.Endgame, HoyoLabGameBundleRules.Arbitration, HoyoLabGameBundleRules.CurrencyWars, HoyoLabGameBundleRules.DivergentUniverse]
            : [HoyoLabGameBundleRules.Resources, HoyoLabGameBundleRules.Builds,
                HoyoLabGameBundleRules.Exploration, HoyoLabGameBundleRules.Events, HoyoLabGameBundleRules.Endgame];

    private static int FindRole(HoyoLabGameBundle bundle, PublisherRoleBinding binding) =>
        bundle.Roles.ToList().FindIndex(role => role.Role.Binding == binding);

    private static HoyoLabCapabilityConsentSet SetConsent(
        HoyoLabCapabilityConsentSet consents,
        string capability,
        bool value) => capability switch
        {
            HoyoLabGameBundleRules.Resources => consents with { Resources = value },
            HoyoLabGameBundleRules.Builds => consents with { Builds = value },
            HoyoLabGameBundleRules.Exploration => consents with { Exploration = value },
            HoyoLabGameBundleRules.Events => consents with { Events = value },
            HoyoLabGameBundleRules.Endgame => consents with { Endgame = value },
            HoyoLabGameBundleRules.Arbitration => consents with { Arbitration = value },
            HoyoLabGameBundleRules.CurrencyWars => consents with { CurrencyWars = value },
            HoyoLabGameBundleRules.DivergentUniverse => consents with { DivergentUniverse = value },
            HoyoLabGameBundleRules.Achievements => consents with { Achievements = value },
            _ => consents,
        };

    private static HoyoLabGameBundleRole ClearCapability(
        HoyoLabGameBundleRole role,
        string capability) => capability switch
        {
            HoyoLabGameBundleRules.Resources => role with
            {
                Observations = role.Observations with { Resources = null },
                Resource = null,
            },
            HoyoLabGameBundleRules.Builds => role with
            {
                Observations = role.Observations with { Builds = null },
                GenshinBuilds = null,
                HsrBuilds = null,
                ZzzBuilds = null,
            },
            HoyoLabGameBundleRules.Exploration => role with
            {
                Observations = role.Observations with { Exploration = null },
                GenshinExploration = null,
            },
            HoyoLabGameBundleRules.Endgame => role with
            {
                Observations = role.Observations with { Endgame = null },
                GenshinEndgame = null,
                HsrEndgame = null,
                ZzzEndgame = null,
            },
            HoyoLabGameBundleRules.Events => role with
            {
                Observations = role.Observations with { Events = null },
                GenshinEvents = null,
                HsrEvents = null,
            },
            HoyoLabGameBundleRules.Arbitration => role with
            {
                Observations = role.Observations with { Arbitration = null },
                HsrArbitration = null,
            },
            HoyoLabGameBundleRules.CurrencyWars => role with
            {
                Observations = role.Observations with { CurrencyWars = null },
                HsrCurrencyWars = null,
            },
            HoyoLabGameBundleRules.DivergentUniverse => role with
            {
                Observations = role.Observations with { DivergentUniverse = null },
                HsrDivergentUniverse = null,
            },
            HoyoLabGameBundleRules.Achievements => role with
            {
                Observations = role.Observations with { Achievements = null },
                CompletedHsrAchievementIds = null,
            },
            _ => role,
        };

    private static DateTimeOffset? ObservationFor(
        HoyoLabGameBundleRole role,
        string capability) => capability switch
        {
            HoyoLabGameBundleRules.Resources => role.Observations.Resources,
            HoyoLabGameBundleRules.Builds => role.Observations.Builds,
            HoyoLabGameBundleRules.Exploration => role.Observations.Exploration,
            HoyoLabGameBundleRules.Events => role.Observations.Events,
            HoyoLabGameBundleRules.Endgame => role.Observations.Endgame,
            HoyoLabGameBundleRules.Arbitration => role.Observations.Arbitration,
            HoyoLabGameBundleRules.CurrencyWars => role.Observations.CurrencyWars,
            HoyoLabGameBundleRules.DivergentUniverse => role.Observations.DivergentUniverse,
            HoyoLabGameBundleRules.Achievements => role.Observations.Achievements,
            _ => null,
        };

    internal static DateTimeOffset? StrictDeletionTimestamp(
        DateTimeOffset now,
        DateTimeOffset? observation)
    {
        var candidateNow = now < DateTimeOffset.UnixEpoch
            ? DateTimeOffset.UnixEpoch
            : now;
        var maximum = now > DateTimeOffset.MaxValue.AddMinutes(-5)
            ? DateTimeOffset.MaxValue
            : now.AddMinutes(5);
        if (candidateNow > maximum) return null;
        if (observation is null || observation < candidateNow) return candidateNow;
        if (observation >= maximum
            || observation > DateTimeOffset.MaxValue.AddSeconds(-1))
            return null;
        return observation.Value.AddSeconds(1);
    }

    private static bool CanReplaceTombstone(
        IReadOnlyList<HoyoLabCapabilityTombstone> tombstones,
        PublisherRoleBinding binding,
        string capability,
        DateTimeOffset observedAt) => tombstones.All(item =>
        item.Binding != binding
        || item.Capability != capability
        || item.DeletedAt < observedAt);

    private static IReadOnlyList<HoyoLabCapabilityTombstone> RemoveOlderCapabilityTombstone(
        IReadOnlyList<HoyoLabCapabilityTombstone> tombstones,
        PublisherRoleBinding binding,
        string capability,
        DateTimeOffset observedAt) => tombstones
        .Where(item => item.Binding != binding
            || item.Capability != capability
            || item.DeletedAt >= observedAt)
        .ToArray();

    private static void UpsertCapabilityTombstone(
        List<HoyoLabCapabilityTombstone> tombstones,
        PublisherRoleBinding binding,
        string capability,
        DateTimeOffset deletedAt)
    {
        var existing = tombstones.FindIndex(item =>
            item.Binding == binding && item.Capability == capability);
        if (existing >= 0)
            deletedAt = tombstones[existing].DeletedAt > deletedAt
                ? tombstones[existing].DeletedAt
                : deletedAt;
        tombstones.RemoveAll(item => item.Binding == binding && item.Capability == capability);
        tombstones.Add(new(binding, capability, deletedAt));
    }

    private static void UpsertRoleTombstone(
        List<HoyoLabRoleTombstone> tombstones,
        PublisherRoleBinding binding,
        DateTimeOffset deletedAt)
    {
        var existing = tombstones.FindIndex(item => item.Binding == binding);
        if (existing >= 0)
            deletedAt = tombstones[existing].DeletedAt > deletedAt
                ? tombstones[existing].DeletedAt
                : deletedAt;
        tombstones.RemoveAll(item => item.Binding == binding);
        tombstones.Add(new(binding, deletedAt));
    }

    private static IReadOnlyList<HoyoLabRoleTombstone> PruneRoleTombstones(
        IEnumerable<HoyoLabRoleTombstone> tombstones,
        IReadOnlySet<PublisherRoleBinding> protectedBindings)
    {
        var ordered = tombstones
            .OrderBy(item => item.DeletedAt)
            .ThenBy(item => item.Binding.Server, StringComparer.Ordinal)
            .ThenBy(item => item.Binding.RoleId, StringComparer.Ordinal)
            .ToList();
        while (ordered.Count > HoyoLabGameBundleRules.MaximumRoleTombstones)
        {
            var index = ordered.FindIndex(item => !protectedBindings.Contains(item.Binding));
            if (index < 0) break;
            ordered.RemoveAt(index);
        }
        return ordered;
    }

    private static IReadOnlyList<HoyoLabCapabilityTombstone> PruneCapabilityTombstones(
        IEnumerable<HoyoLabCapabilityTombstone> tombstones,
        IReadOnlySet<PublisherRoleBinding> activeBindings,
        IReadOnlySet<PublisherRoleBinding> deletedBindings,
        IReadOnlySet<(PublisherRoleBinding, string)> protectedIdentities)
    {
        var ordered = tombstones
            .Where(item => activeBindings.Contains(item.Binding) || deletedBindings.Contains(item.Binding))
            .OrderBy(item => item.DeletedAt)
            .ThenBy(item => item.Binding.Server, StringComparer.Ordinal)
            .ThenBy(item => item.Binding.RoleId, StringComparer.Ordinal)
            .ThenBy(item => item.Capability, StringComparer.Ordinal)
            .ToList();
        while (ordered.Count > HoyoLabGameBundleRules.MaximumCapabilityTombstones)
        {
            var index = ordered.FindIndex(item =>
                !protectedIdentities.Contains((item.Binding, item.Capability)));
            if (index < 0) break;
            ordered.RemoveAt(index);
        }
        return ordered;
    }

    private bool TryWrite(
        HoyoLabGameBundle bundle,
        bool requireMissing,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(bundle);
        var now = clock.GetUtcNow().ToUniversalTime();
        if (bundle.GameId != gameId || !HoyoLabGameBundleRules.IsValid(bundle, now)) return false;
        var normalized = HoyoLabGameBundleRules.Normalize(bundle);
        if (!HoyoLabGameBundleRules.IsValid(normalized, now)) return false;

        byte[]? plaintext = null;
        byte[]? ciphertext = null;
        string? temporary = null;
        try
        {
            EnsureRoot();
            var entryExists = files.EntryExists(path);
            var fileExists = files.Exists(path);
            if (entryExists != fileExists
                || !ValidateExistingComponents(path)
                || (fileExists
                    && (files.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0))
                return false;
            if (entryExists)
            {
                if (requireMissing || ReadBundle(path) is null) return false;
            }

            plaintext = SerializeBundle(normalized);
            if (plaintext.Length is <= 0 or > MaximumPlaintextBytes) return false;
            ciphertext = protector.Protect(plaintext);
            if (ciphertext.Length is <= 0 or > MaximumCiphertextBytes) return false;
            temporary = path + ".tmp." + Guid.NewGuid().ToString("N");
            using (var stream = files.CreateNewWriteThrough(temporary))
            {
                stream.Write(ciphertext);
                stream.Flush(flushToDisk: true);
            }
            if (!VerifyTemporary(temporary, plaintext, normalized, now)) return false;
            if (!ValidateExistingComponents(path)) return false;
            if (requireMissing || !entryExists)
            {
                if (files.EntryExists(path)) return false;
                cancellationToken.ThrowIfCancellationRequested();
                files.MoveNew(temporary, path);
            }
            else
            {
                cancellationToken.ThrowIfCancellationRequested();
                files.MoveOverwrite(temporary, path);
            }
            temporary = null;
            return true;
        }
        catch (Exception exception) when (IsExpectedFailure(exception))
        {
            return false;
        }
        finally
        {
            if (temporary is not null)
            {
                try { files.Delete(temporary); } catch (Exception) { }
            }
            if (plaintext is not null) CryptographicOperations.ZeroMemory(plaintext);
            if (ciphertext is not null) CryptographicOperations.ZeroMemory(ciphertext);
        }
    }

    private HoyoLabGameBundle? ReadBundle(string candidate)
    {
        if (!ValidateExistingComponents(candidate)) return null;
        var entryExists = files.EntryExists(candidate);
        var fileExists = files.Exists(candidate);
        if (!entryExists || !fileExists || entryExists != fileExists
            || (files.GetAttributes(candidate) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
            return null;
        using var stream = files.OpenRead(candidate);
        if (stream.Length is <= 0 or > MaximumCiphertextBytes) return null;
        var ciphertext = new byte[stream.Length];
        stream.ReadExactly(ciphertext);
        byte[]? plaintext = null;
        try
        {
            plaintext = protector.Unprotect(ciphertext);
            return TryParseBundle(plaintext, clock.GetUtcNow().ToUniversalTime(), out var bundle)
                && bundle?.GameId == gameId
                ? bundle
                : null;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(ciphertext);
            if (plaintext is not null) CryptographicOperations.ZeroMemory(plaintext);
        }
    }

    private bool VerifyTemporary(
        string temporary,
        byte[] expectedPlaintext,
        HoyoLabGameBundle expectedBundle,
        DateTimeOffset now)
    {
        if (!ValidateExistingComponents(temporary)
            || !files.Exists(temporary)
            || (files.GetAttributes(temporary) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
            return false;
        using var stream = files.OpenRead(temporary);
        if (stream.Length is <= 0 or > MaximumCiphertextBytes) return false;
        var ciphertext = new byte[stream.Length];
        stream.ReadExactly(ciphertext);
        byte[]? plaintext = null;
        byte[]? semantic = null;
        try
        {
            plaintext = protector.Unprotect(ciphertext);
            if (!plaintext.AsSpan().SequenceEqual(expectedPlaintext)
                || !TryParseBundle(plaintext, now, out var parsed)
                || parsed?.GameId != gameId)
                return false;
            semantic = SerializeBundle(parsed);
            return semantic.AsSpan().SequenceEqual(expectedPlaintext)
                && HoyoLabGameBundleRules.IsValid(expectedBundle, now);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(ciphertext);
            if (plaintext is not null) CryptographicOperations.ZeroMemory(plaintext);
            if (semantic is not null) CryptographicOperations.ZeroMemory(semantic);
        }
    }

    private void EnsureRoot()
    {
        if (!ValidateExistingComponents(protectedSlotRoot)
            || !ValidateExistingComponents(root))
            throw new IOException("Protected game bundle path cannot contain a reparse point.");
        files.CreateDirectory(protectedSlotRoot);
        if (!ValidateExistingComponents(protectedSlotRoot))
            throw new IOException("Protected slot root cannot be a reparse point.");
        files.CreateDirectory(root);
        if (!ValidateExistingComponents(root)
            || (files.GetAttributes(root) & (FileAttributes.Directory | FileAttributes.ReparsePoint))
                != FileAttributes.Directory)
            throw new IOException("Protected game bundle root cannot be a reparse point.");
    }

    private bool ValidateExistingComponents(string candidate)
    {
        var fullPath = Path.GetFullPath(candidate);
        if (!IsContained(fullPath)) return false;
        var volumeRoot = Path.GetPathRoot(fullPath);
        if (string.IsNullOrEmpty(volumeRoot)) return false;
        var current = volumeRoot;
        foreach (var component in fullPath[volumeRoot.Length..].Split(
            [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
            StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, component);
            if (!files.EntryExists(current)) continue;
            if ((files.GetAttributes(current) & FileAttributes.ReparsePoint) != 0) return false;
        }
        return true;
    }

    private bool IsContained(string candidate)
    {
        var fullPath = Path.GetFullPath(candidate);
        return string.Equals(fullPath, protectedSlotRoot, StringComparison.OrdinalIgnoreCase)
            || fullPath.StartsWith(
                protectedSlotRoot + Path.DirectorySeparatorChar,
                StringComparison.OrdinalIgnoreCase);
    }

    private T SerializeMutation<T>(
        Func<T> mutation,
        T failure,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Mutex? mutex = null;
        var acquired = false;
        try
        {
            mutex = new Mutex(initiallyOwned: false, mutationMutexName);
            try
            {
                var signaled = cancellationToken.CanBeCanceled
                    ? WaitHandle.WaitAny(
                        [mutex, cancellationToken.WaitHandle],
                        TimeSpan.FromSeconds(10))
                    : mutex.WaitOne(TimeSpan.FromSeconds(10)) ? 0 : WaitHandle.WaitTimeout;
                if (signaled == 1) throw new OperationCanceledException(cancellationToken);
                acquired = signaled == 0;
            }
            catch (AbandonedMutexException exception) when (exception.MutexIndex is 0 or -1)
            {
                acquired = true;
            }
            if (!acquired) return failure;
            cancellationToken.ThrowIfCancellationRequested();
            return mutation();
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or WaitHandleCannotBeOpenedException)
        {
            return failure;
        }
        finally
        {
            if (acquired)
            {
                try { mutex?.ReleaseMutex(); } catch (ApplicationException) { }
            }
            try { mutex?.Dispose(); } catch (Exception) { }
        }
    }

    internal static byte[] SerializeBundle(HoyoLabGameBundle bundle) =>
        SerializeBundle(bundle, null);

    internal static byte[] SerializeBundle(
        HoyoLabGameBundle bundle,
        Action<ReadOnlyMemory<byte>>? clearedBufferObserver)
    {
        using var owner = new BoundedSensitiveBuffer(clearedBufferObserver);
        using (var writer = new Utf8JsonWriter(owner, new JsonWriterOptions { Indented = false }))
        {
            writer.WriteStartObject();
            writer.WriteNumber("schemaVersion", bundle.SchemaVersion);
            writer.WriteString("gameId", bundle.GameId);
            writer.WriteStartArray("roles");
            foreach (var role in bundle.Roles)
            {
                writer.WriteStartObject();
                WriteBinding(writer, "binding", role.Role.Binding);
                if (role.Role.Nickname is null) writer.WriteNull("nickname");
                else writer.WriteString("nickname", role.Role.Nickname);
                writer.WriteString("region", role.Role.ReadableRegion);
                WriteObservations(writer, role.Observations);
                WriteResource(writer, role.Resource);
                if (role.CompletedHsrAchievementIds is null)
                {
                    writer.WriteNull("completedAchievementIds");
                }
                else
                {
                    writer.WriteStartArray("completedAchievementIds");
                    foreach (var id in role.CompletedHsrAchievementIds) writer.WriteNumberValue(id);
                    writer.WriteEndArray();
                }
                if (role.GenshinBuilds is { } builds)
                {
                    writer.WritePropertyName("genshinBuilds");
                    builds.Characters.WriteTo(writer);
                }
                if (role.HsrBuilds is { } hsrBuilds)
                {
                    writer.WritePropertyName("hsrBuilds");
                    hsrBuilds.Characters.WriteTo(writer);
                }
                if (role.GenshinExploration is { } exploration)
                {
                    writer.WritePropertyName("genshinExploration");
                    exploration.Data.WriteTo(writer);
                }
                if (role.GenshinEvents is { } events)
                {
                    writer.WritePropertyName("genshinEvents");
                    events.Data.WriteTo(writer);
                }
                if (role.GenshinEndgame is { } endgame)
                {
                    writer.WritePropertyName("genshinEndgame");
                    endgame.Data.WriteTo(writer);
                }
                if (role.ZzzBuilds is { } zzzBuilds)
                {
                    writer.WritePropertyName("zzzBuilds");
                    zzzBuilds.Data.WriteTo(writer);
                }
                if (role.ZzzEndgame is { } zzzEndgame)
                {
                    writer.WritePropertyName("zzzEndgame");
                    zzzEndgame.Data.WriteTo(writer);
                }
                if (role.HsrEndgame is { } hsrEndgame)
                {
                    writer.WritePropertyName("hsrEndgame");
                    hsrEndgame.Data.WriteTo(writer);
                }
                if (role.HsrArbitration is { } hsrArbitration)
                {
                    writer.WritePropertyName("hsrArbitration");
                    hsrArbitration.Data.WriteTo(writer);
                }
                if (role.HsrCurrencyWars is { } hsrCurrencyWars)
                {
                    writer.WritePropertyName("hsrCurrencyWars");
                    hsrCurrencyWars.Data.WriteTo(writer);
                }
                if (role.HsrDivergentUniverse is { } hsrDivergentUniverse)
                {
                    writer.WritePropertyName("hsrDivergentUniverse");
                    hsrDivergentUniverse.Data.WriteTo(writer);
                }
                if (role.HsrEvents is { } hsrEvents)
                {
                    writer.WritePropertyName("hsrEvents");
                    hsrEvents.Data.WriteTo(writer);
                }
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
            if (bundle.SelectedRole is null) writer.WriteNull("selectedRole");
            else WriteBinding(writer, "selectedRole", bundle.SelectedRole);
            WriteConsents(writer, bundle.Consents);
            writer.WriteStartArray("capabilityTombstones");
            foreach (var tombstone in bundle.CapabilityTombstones)
            {
                writer.WriteStartObject();
                WriteBinding(writer, "binding", tombstone.Binding);
                writer.WriteString("capability", tombstone.Capability);
                WriteTimestamp(writer, "deletedAt", tombstone.DeletedAt);
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
            writer.WriteStartArray("roleTombstones");
            foreach (var tombstone in bundle.RoleTombstones)
            {
                writer.WriteStartObject();
                WriteBinding(writer, "binding", tombstone.Binding);
                WriteTimestamp(writer, "deletedAt", tombstone.DeletedAt);
                writer.WriteEndObject();
            }
            writer.WriteEndArray();
            writer.WriteEndObject();
        }
        return owner.WrittenSpan.ToArray();
    }

    internal static bool TryParseBundle(
        byte[] plaintext,
        DateTimeOffset utcNow,
        out HoyoLabGameBundle? bundle)
    {
        bundle = null;
        if (plaintext.Length is <= 0 or > MaximumPlaintextBytes) return false;
        try
        {
            using var document = JsonDocument.Parse(plaintext, new JsonDocumentOptions
            {
                AllowTrailingCommas = false,
                CommentHandling = JsonCommentHandling.Disallow,
                // Bundle > role > Abyss period > floor > chamber > battle > avatar.
                MaxDepth = 16,
            });
            var root = document.RootElement;
            if (!HasExactProperties(
                    root,
                    "schemaVersion",
                    "gameId",
                    "roles",
                    "selectedRole",
                    "consents",
                    "capabilityTombstones",
                    "roleTombstones")
                || !root.GetProperty("schemaVersion").TryGetInt32(out var schemaVersion)
                || schemaVersion is not (2 or 3 or 4 or HoyoLabGameBundleRules.SchemaVersion)
                || root.GetProperty("gameId").ValueKind != JsonValueKind.String
                || root.GetProperty("gameId").GetString() is not { } gameId
                || !HoyoLabGameBundleRules.IsSupportedGame(gameId)
                || !TryParseRoles(root.GetProperty("roles"), gameId, schemaVersion, out var roles)
                || !TryParseNullableBinding(root.GetProperty("selectedRole"), out var selected)
                || !TryParseConsents(root.GetProperty("consents"), schemaVersion, out var consents)
                || !TryParseCapabilityTombstones(
                    root.GetProperty("capabilityTombstones"),
                    out var capabilityTombstones)
                || !TryParseRoleTombstones(root.GetProperty("roleTombstones"), out var roleTombstones)
                || capabilityTombstones.Count > HoyoLabGameBundleRules.MaximumRoles * SchemaCapabilities(schemaVersion).Length
                || capabilityTombstones.Any(tombstone => !SchemaCapabilities(schemaVersion).Contains(tombstone.Capability, StringComparer.Ordinal)))
                return false;
            var candidate = new HoyoLabGameBundle(
                HoyoLabGameBundleRules.SchemaVersion,
                gameId,
                roles,
                selected,
                consents!,
                capabilityTombstones,
                roleTombstones);
            if (!HoyoLabGameBundleRules.IsValid(candidate, utcNow)) return false;
            bundle = candidate;
            return true;
        }
        catch (Exception exception) when (exception is JsonException
            or InvalidOperationException
            or FormatException
            or OverflowException)
        {
            return false;
        }
    }

    private static bool TryParseRoles(
        JsonElement element,
        string gameId,
        int schemaVersion,
        out IReadOnlyList<HoyoLabGameBundleRole> roles)
    {
        roles = Array.Empty<HoyoLabGameBundleRole>();
        if (element.ValueKind != JsonValueKind.Array
            || element.GetArrayLength() > HoyoLabGameBundleRules.MaximumRoles)
            return false;
        var parsed = new List<HoyoLabGameBundleRole>(element.GetArrayLength());
        foreach (var item in element.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) return false;
            var hasGenshinBuilds = item.TryGetProperty("genshinBuilds", out var genshinBuildsElement);
            var hasHsrBuilds = item.TryGetProperty("hsrBuilds", out var hsrBuildsElement);
            var hasExploration = item.TryGetProperty("genshinExploration", out var explorationElement);
            var hasEvents = item.TryGetProperty("genshinEvents", out var eventsElement);
            var hasHsrEvents = item.TryGetProperty("hsrEvents", out var hsrEventsElement);
            var hasEndgame = item.TryGetProperty("genshinEndgame", out var endgameElement);
            var hasHsrEndgame = item.TryGetProperty("hsrEndgame", out var hsrEndgameElement);
            var hasHsrArbitration = item.TryGetProperty("hsrArbitration", out var hsrArbitrationElement);
            var hasHsrCurrencyWars = item.TryGetProperty("hsrCurrencyWars", out var hsrCurrencyWarsElement);
            var hasHsrDivergentUniverse = item.TryGetProperty("hsrDivergentUniverse", out var hsrDivergentUniverseElement);
            var hasZzzBuilds = item.TryGetProperty("zzzBuilds", out var zzzBuildsElement);
            var hasZzzEndgame = item.TryGetProperty("zzzEndgame", out var zzzEndgameElement);
            var fields = new List<string>
            {
                "binding", "nickname", "region", "observations", "resource", "completedAchievementIds",
            };
            if (hasGenshinBuilds && gameId == HoyoLabGameBundleRules.GenshinGameId) fields.Add("genshinBuilds");
            if (hasHsrBuilds && gameId == HoyoLabGameBundleRules.GameId) fields.Add("hsrBuilds");
            if (hasExploration && gameId == HoyoLabGameBundleRules.GenshinGameId) fields.Add("genshinExploration");
            if (hasEvents && gameId == HoyoLabGameBundleRules.GenshinGameId) fields.Add("genshinEvents");
            if (hasHsrEvents && gameId == HoyoLabGameBundleRules.GameId) fields.Add("hsrEvents");
            if (hasEndgame && gameId == HoyoLabGameBundleRules.GenshinGameId) fields.Add("genshinEndgame");
            if (hasHsrEndgame && gameId == HoyoLabGameBundleRules.GameId) fields.Add("hsrEndgame");
            if (hasHsrArbitration && schemaVersion >= 3 && gameId == HoyoLabGameBundleRules.GameId) fields.Add("hsrArbitration");
            if (hasHsrCurrencyWars && schemaVersion >= 4 && gameId == HoyoLabGameBundleRules.GameId) fields.Add("hsrCurrencyWars");
            if (hasHsrDivergentUniverse && schemaVersion >= 5 && gameId == HoyoLabGameBundleRules.GameId) fields.Add("hsrDivergentUniverse");
            if (hasZzzBuilds && gameId == HoyoLabGameBundleRules.ZzzGameId) fields.Add("zzzBuilds");
            if (hasZzzEndgame && gameId == HoyoLabGameBundleRules.ZzzGameId) fields.Add("zzzEndgame");
            HoyoLabZzzBuildSnapshot? zzzBuilds = null;
            HoyoLabZzzEndgameSnapshot? zzzEndgame = null;
            HoyoLabHsrEndgameSnapshot? hsrEndgame = null;
            HoyoLabHsrArbitrationSnapshot? hsrArbitration = null;
            HoyoLabHsrCurrencyWarsSnapshot? hsrCurrencyWars = null;
            HoyoLabHsrDivergentUniverseSnapshot? hsrDivergentUniverse = null;
            HoyoLabGenshinEndgameSnapshot? endgame = null;
            HoyoLabGenshinBuildSnapshot? genshinBuilds = null;
            HoyoLabHsrBuildSnapshot? hsrBuilds = null;
            HoyoLabGenshinExplorationSnapshot? exploration = null;
            HoyoLabGenshinEventsSnapshot? events = null;
            HoyoLabHsrEventsSnapshot? hsrEvents = null;
            if (!HasExactProperties(item, fields.ToArray())
                || !TryParseBinding(item.GetProperty("binding"), out var binding)
                || !TryParseNullableString(item.GetProperty("nickname"), out var nickname)
                || item.GetProperty("region").ValueKind != JsonValueKind.String
                || item.GetProperty("region").GetString() is not { } region
                || !TryParseObservations(item.GetProperty("observations"), schemaVersion, out var observations)
                || !TryParseResource(item.GetProperty("resource"), gameId, out var resource)
                || !TryParseAchievementIds(
                    item.GetProperty("completedAchievementIds"),
                     out var achievementIds)
                 || hasGenshinBuilds
                     && !TryParseGenshinBuilds(genshinBuildsElement, gameId, out genshinBuilds)
                 || hasHsrBuilds
                     && !TryParseHsrBuilds(hsrBuildsElement, gameId, out hsrBuilds)
                 || hasExploration
                     && !TryParseGenshinExploration(explorationElement, gameId, out exploration)
                 || hasEvents
                     && !TryParseGenshinEvents(eventsElement, gameId, out events)
                 || hasHsrEvents
                     && !TryParseHsrEvents(hsrEventsElement, gameId, out hsrEvents)
                 || hasEndgame && !TryParseGenshinEndgame(endgameElement, gameId, out endgame)
                 || hasHsrEndgame && !TryParseHsrEndgame(hsrEndgameElement, gameId, out hsrEndgame)
                 || hasHsrArbitration && !TryParseHsrArbitration(hsrArbitrationElement, gameId, out hsrArbitration)
                 || hasHsrCurrencyWars && !TryParseHsrCurrencyWars(hsrCurrencyWarsElement, gameId, out hsrCurrencyWars)
                 || hasHsrDivergentUniverse && !TryParseHsrDivergentUniverse(hsrDivergentUniverseElement, gameId, out hsrDivergentUniverse)
                 || hasZzzBuilds && !TryParseZzzBuilds(zzzBuildsElement, gameId, out zzzBuilds)
                 || hasZzzEndgame && !TryParseZzzEndgame(zzzEndgameElement, gameId, out zzzEndgame))
                return false;
            parsed.Add(new(
                new(binding!, nickname, region),
                observations!,
                resource,
                achievementIds,
                genshinBuilds,
                hsrBuilds,
                exploration,
                events,
                hsrEvents,
                endgame,
                hsrEndgame, zzzBuilds, zzzEndgame, hsrArbitration, hsrCurrencyWars, hsrDivergentUniverse));
        }
        roles = parsed.AsReadOnly();
        return true;
    }

    private static bool TryParseBinding(JsonElement element, out PublisherRoleBinding? binding)
    {
        binding = null;
        if (!HasExactProperties(element, "roleId", "server")
            || element.GetProperty("roleId").ValueKind != JsonValueKind.String
            || element.GetProperty("roleId").GetString() is not { } roleId
            || element.GetProperty("server").ValueKind != JsonValueKind.String
            || element.GetProperty("server").GetString() is not { } server)
            return false;
        binding = new(roleId, server);
        return true;
    }

    private static bool TryParseNullableBinding(
        JsonElement element,
        out PublisherRoleBinding? binding)
    {
        binding = null;
        return element.ValueKind == JsonValueKind.Null || TryParseBinding(element, out binding);
    }

    private static bool TryParseObservations(
        JsonElement element,
        int schemaVersion,
        out HoyoLabCapabilityObservations? observations)
    {
        observations = null;
        var capabilities = SchemaCapabilities(schemaVersion);
        if (!HasExactProperties(element, capabilities)) return false;
        var values = new DateTimeOffset?[HoyoLabGameBundleRules.Capabilities.Count];
        for (var index = 0; index < capabilities.Length; index++)
        {
            if (!TryParseNullableTimestamp(
                    element.GetProperty(capabilities[index]),
                    out values[index]))
                return false;
        }
        observations = new(
            values[0], values[1], values[2], values[3],
            values[4], values[5], values[6], values[7], values[8], values[9], values[10]);
        return true;
    }

    private static bool TryParseResource(
        JsonElement element,
        string gameId,
        out PublisherResourceSnapshot? resource)
    {
        resource = null;
        if (element.ValueKind == JsonValueKind.Null) return true;
        if (!HasExactProperties(
                element,
                "name",
                "current",
                "maximum",
                "observedAt",
                "recoverySeconds",
                "reserve")
            || element.GetProperty("name").ValueKind != JsonValueKind.String
            || element.GetProperty("name").GetString() is not { } name
            || !element.GetProperty("current").TryGetInt32(out var current)
            || !element.GetProperty("maximum").TryGetInt32(out var maximum)
            || !TryParseTimestamp(element.GetProperty("observedAt"), out var observedAt)
            || !element.GetProperty("recoverySeconds").TryGetInt32(out var recovery)
            || !TryParseNullableInt32(element.GetProperty("reserve"), out var reserve))
            return false;
        resource = new(
            gameId,
            name,
            current,
            maximum,
            observedAt,
            IsStale: true,
            RecoverySeconds: recovery,
            Reserve: reserve);
        return true;
    }

    private static bool TryParseAchievementIds(JsonElement element, out IReadOnlyList<long>? ids)
    {
        ids = null;
        if (element.ValueKind == JsonValueKind.Null) return true;
        if (element.ValueKind != JsonValueKind.Array
            || element.GetArrayLength() > HoyoLabGameBundleRules.MaximumAchievementIds)
            return false;
        var parsed = new List<long>(element.GetArrayLength());
        foreach (var item in element.EnumerateArray())
        {
            if (!item.TryGetInt64(out var id)) return false;
            parsed.Add(id);
        }
        ids = parsed.AsReadOnly();
        return true;
    }

    private static bool TryParseZzzBuilds(
        JsonElement element,
        string gameId,
        out HoyoLabZzzBuildSnapshot? builds)
    {
        builds = null;
        if (gameId != HoyoLabGameBundleRules.ZzzGameId
            || element.ValueKind != JsonValueKind.Object)
            return false;
        var candidate = new HoyoLabZzzBuildSnapshot(element.Clone());
        if (!HoyoLabZzzBuildRules.IsValid(candidate)) return false;
        builds = candidate;
        return true;
    }

    private static bool TryParseGenshinBuilds(
        JsonElement element,
        string gameId,
        out HoyoLabGenshinBuildSnapshot? builds)
    {
        builds = null;
        if (gameId != HoyoLabGameBundleRules.GenshinGameId
            || element.ValueKind != JsonValueKind.Array)
            return false;
        var candidate = new HoyoLabGenshinBuildSnapshot(element.Clone());
        if (!HoyoLabGenshinBuildRules.IsValid(candidate)) return false;
        builds = candidate;
        return true;
    }

    private static bool TryParseHsrBuilds(
        JsonElement element,
        string gameId,
        out HoyoLabHsrBuildSnapshot? builds)
    {
        builds = null;
        if (gameId != HoyoLabGameBundleRules.GameId
            || element.ValueKind != JsonValueKind.Array)
            return false;
        var candidate = new HoyoLabHsrBuildSnapshot(element.Clone());
        if (!HoyoLabHsrBuildRules.IsValid(candidate)) return false;
        builds = candidate;
        return true;
    }

    private static bool TryParseGenshinExploration(
        JsonElement element,
        string gameId,
        out HoyoLabGenshinExplorationSnapshot? exploration)
    {
        exploration = null;
        if (gameId != HoyoLabGameBundleRules.GenshinGameId) return false;
        var candidate = new HoyoLabGenshinExplorationSnapshot(element);
        if (!HoyoLabGenshinExplorationRules.IsValid(candidate)) return false;
        exploration = HoyoLabGenshinExplorationRules.Normalize(candidate);
        return true;
    }

    private static bool TryParseGenshinEvents(
        JsonElement element,
        string gameId,
        out HoyoLabGenshinEventsSnapshot? events)
    {
        events = null;
        if (gameId != HoyoLabGameBundleRules.GenshinGameId) return false;
        var candidate = new HoyoLabGenshinEventsSnapshot(element);
        if (!HoyoLabGenshinEventsRules.IsValid(candidate)) return false;
        events = HoyoLabGenshinEventsRules.Normalize(candidate);
        return true;
    }

    private static bool TryParseGenshinEndgame(
        JsonElement element,
        string gameId,
        out HoyoLabGenshinEndgameSnapshot? events)
    {
        events = null;
        if (gameId != HoyoLabGameBundleRules.GenshinGameId) return false;
        var candidate = new HoyoLabGenshinEndgameSnapshot(element);
        if (!HoyoLabGenshinEndgameRules.IsValid(candidate)) return false;
        events = HoyoLabGenshinEndgameRules.Normalize(candidate);
        return true;
    }

    private static bool TryParseZzzEndgame(
        JsonElement element,
        string gameId,
        out HoyoLabZzzEndgameSnapshot? endgame)
    {
        endgame = null;
        if (gameId != HoyoLabGameBundleRules.ZzzGameId) return false;
        var candidate = new HoyoLabZzzEndgameSnapshot(element);
        if (!HoyoLabZzzEndgameRules.IsValid(candidate)) return false;
        endgame = HoyoLabZzzEndgameRules.Normalize(candidate);
        return true;
    }

    private static bool TryParseHsrArbitration(
        JsonElement element,
        string gameId,
        out HoyoLabHsrArbitrationSnapshot? arbitration)
    {
        arbitration = null;
        if (gameId != HoyoLabGameBundleRules.GameId) return false;
        var candidate = new HoyoLabHsrArbitrationSnapshot(element);
        if (!HoyoLabHsrArbitrationRules.IsValid(candidate)) return false;
        arbitration = HoyoLabHsrArbitrationRules.Normalize(candidate);
        return true;
    }

    private static bool TryParseHsrCurrencyWars(
        JsonElement element,
        string gameId,
        out HoyoLabHsrCurrencyWarsSnapshot? currencyWars)
    {
        currencyWars = null;
        if (gameId != HoyoLabGameBundleRules.GameId) return false;
        var candidate = new HoyoLabHsrCurrencyWarsSnapshot(element);
        if (!HoyoLabHsrCurrencyWarsRules.IsValid(candidate)) return false;
        currencyWars = HoyoLabHsrCurrencyWarsRules.Normalize(candidate);
        return true;
    }

    private static bool TryParseHsrDivergentUniverse(
        JsonElement element,
        string gameId,
        out HoyoLabHsrDivergentUniverseSnapshot? divergentUniverse)
    {
        divergentUniverse = null;
        if (gameId != HoyoLabGameBundleRules.GameId) return false;
        var candidate = new HoyoLabHsrDivergentUniverseSnapshot(element);
        if (!HoyoLabHsrDivergentUniverseRules.IsValid(candidate)) return false;
        divergentUniverse = HoyoLabHsrDivergentUniverseRules.Normalize(candidate);
        return true;
    }

    private static bool TryParseHsrEndgame(
        JsonElement element,
        string gameId,
        out HoyoLabHsrEndgameSnapshot? endgame)
    {
        endgame = null;
        if (gameId != HoyoLabGameBundleRules.GameId) return false;
        var candidate = new HoyoLabHsrEndgameSnapshot(element);
        if (!HoyoLabHsrEndgameRules.IsValid(candidate)) return false;
        endgame = HoyoLabHsrEndgameRules.Normalize(candidate);
        return true;
    }

    private static bool TryParseHsrEvents(
        JsonElement element,
        string gameId,
        out HoyoLabHsrEventsSnapshot? events)
    {
        events = null;
        if (gameId != HoyoLabGameBundleRules.GameId) return false;
        var candidate = new HoyoLabHsrEventsSnapshot(element);
        if (!HoyoLabHsrEventsRules.IsValid(candidate)) return false;
        events = HoyoLabHsrEventsRules.Normalize(candidate);
        return true;
    }

    private static string[] SchemaCapabilities(int schemaVersion) => HoyoLabGameBundleRules.Capabilities
        .Where(capability => (schemaVersion >= 3 || capability != HoyoLabGameBundleRules.Arbitration)
            && (schemaVersion >= 4 || capability != HoyoLabGameBundleRules.CurrencyWars)
            && (schemaVersion >= 5 || capability != HoyoLabGameBundleRules.DivergentUniverse)).ToArray();

    private static bool TryParseConsents(JsonElement element, int schemaVersion, out HoyoLabCapabilityConsentSet? consents)
    {
        consents = null;
        var capabilities = SchemaCapabilities(schemaVersion);
        if (!HasExactProperties(element, capabilities)) return false;
        var values = new bool[HoyoLabGameBundleRules.Capabilities.Count];
        for (var index = 0; index < capabilities.Length; index++)
        {
            var property = element.GetProperty(capabilities[index]);
            if (property.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) return false;
            values[index] = property.GetBoolean();
        }
        consents = new(
            values[0], values[1], values[2], values[3],
            values[4], values[5], values[6], values[7], values[8], values[9], values[10]);
        return true;
    }

    private static bool TryParseCapabilityTombstones(
        JsonElement element,
        out IReadOnlyList<HoyoLabCapabilityTombstone> tombstones)
    {
        tombstones = Array.Empty<HoyoLabCapabilityTombstone>();
        if (element.ValueKind != JsonValueKind.Array
            || element.GetArrayLength() > HoyoLabGameBundleRules.MaximumCapabilityTombstones)
            return false;
        var parsed = new List<HoyoLabCapabilityTombstone>(element.GetArrayLength());
        foreach (var item in element.EnumerateArray())
        {
            if (!HasExactProperties(item, "binding", "capability", "deletedAt")
                || !TryParseBinding(item.GetProperty("binding"), out var binding)
                || item.GetProperty("capability").ValueKind != JsonValueKind.String
                || item.GetProperty("capability").GetString() is not { } capability
                || !TryParseTimestamp(item.GetProperty("deletedAt"), out var deletedAt))
                return false;
            parsed.Add(new(binding!, capability, deletedAt));
        }
        tombstones = parsed.AsReadOnly();
        return true;
    }

    private static bool TryParseRoleTombstones(
        JsonElement element,
        out IReadOnlyList<HoyoLabRoleTombstone> tombstones)
    {
        tombstones = Array.Empty<HoyoLabRoleTombstone>();
        if (element.ValueKind != JsonValueKind.Array
            || element.GetArrayLength() > HoyoLabGameBundleRules.MaximumRoleTombstones)
            return false;
        var parsed = new List<HoyoLabRoleTombstone>(element.GetArrayLength());
        foreach (var item in element.EnumerateArray())
        {
            if (!HasExactProperties(item, "binding", "deletedAt")
                || !TryParseBinding(item.GetProperty("binding"), out var binding)
                || !TryParseTimestamp(item.GetProperty("deletedAt"), out var deletedAt))
                return false;
            parsed.Add(new(binding!, deletedAt));
        }
        tombstones = parsed.AsReadOnly();
        return true;
    }

    private static void WriteBinding(
        Utf8JsonWriter writer,
        string propertyName,
        PublisherRoleBinding binding)
    {
        writer.WriteStartObject(propertyName);
        writer.WriteString("roleId", binding.RoleId);
        writer.WriteString("server", binding.Server);
        writer.WriteEndObject();
    }

    private static void WriteObservations(
        Utf8JsonWriter writer,
        HoyoLabCapabilityObservations observations)
    {
        writer.WriteStartObject("observations");
        WriteNullableTimestamp(writer, HoyoLabGameBundleRules.Resources, observations.Resources);
        WriteNullableTimestamp(writer, HoyoLabGameBundleRules.Inventory, observations.Inventory);
        WriteNullableTimestamp(writer, HoyoLabGameBundleRules.Builds, observations.Builds);
        WriteNullableTimestamp(writer, HoyoLabGameBundleRules.Achievements, observations.Achievements);
        WriteNullableTimestamp(writer, HoyoLabGameBundleRules.Exploration, observations.Exploration);
        WriteNullableTimestamp(writer, HoyoLabGameBundleRules.Endgame, observations.Endgame);
        WriteNullableTimestamp(writer, HoyoLabGameBundleRules.Events, observations.Events);
        WriteNullableTimestamp(writer, HoyoLabGameBundleRules.Currency, observations.Currency);
        WriteNullableTimestamp(writer, HoyoLabGameBundleRules.Arbitration, observations.Arbitration);
        WriteNullableTimestamp(writer, HoyoLabGameBundleRules.CurrencyWars, observations.CurrencyWars);
        WriteNullableTimestamp(writer, HoyoLabGameBundleRules.DivergentUniverse, observations.DivergentUniverse);
        writer.WriteEndObject();
    }

    private static void WriteResource(Utf8JsonWriter writer, PublisherResourceSnapshot? resource)
    {
        if (resource is null)
        {
            writer.WriteNull("resource");
            return;
        }
        writer.WriteStartObject("resource");
        writer.WriteString("name", resource.ResourceName);
        writer.WriteNumber("current", resource.Current);
        writer.WriteNumber("maximum", resource.Maximum);
        WriteTimestamp(writer, "observedAt", resource.ObservedAt);
        writer.WriteNumber("recoverySeconds", resource.RecoverySeconds);
        if (resource.Reserve is null) writer.WriteNull("reserve");
        else writer.WriteNumber("reserve", resource.Reserve.Value);
        writer.WriteEndObject();
    }

    private static void WriteConsents(Utf8JsonWriter writer, HoyoLabCapabilityConsentSet consents)
    {
        writer.WriteStartObject("consents");
        writer.WriteBoolean(HoyoLabGameBundleRules.Resources, consents.Resources);
        writer.WriteBoolean(HoyoLabGameBundleRules.Inventory, consents.Inventory);
        writer.WriteBoolean(HoyoLabGameBundleRules.Builds, consents.Builds);
        writer.WriteBoolean(HoyoLabGameBundleRules.Achievements, consents.Achievements);
        writer.WriteBoolean(HoyoLabGameBundleRules.Exploration, consents.Exploration);
        writer.WriteBoolean(HoyoLabGameBundleRules.Endgame, consents.Endgame);
        writer.WriteBoolean(HoyoLabGameBundleRules.Events, consents.Events);
        writer.WriteBoolean(HoyoLabGameBundleRules.Currency, consents.Currency);
        writer.WriteBoolean(HoyoLabGameBundleRules.Arbitration, consents.Arbitration);
        writer.WriteBoolean(HoyoLabGameBundleRules.CurrencyWars, consents.CurrencyWars);
        writer.WriteBoolean(HoyoLabGameBundleRules.DivergentUniverse, consents.DivergentUniverse);
        writer.WriteEndObject();
    }

    private static void WriteNullableTimestamp(
        Utf8JsonWriter writer,
        string propertyName,
        DateTimeOffset? value)
    {
        if (value is null) writer.WriteNull(propertyName);
        else WriteTimestamp(writer, propertyName, value.Value);
    }

    private static void WriteTimestamp(
        Utf8JsonWriter writer,
        string propertyName,
        DateTimeOffset value) => writer.WriteString(
            propertyName,
            value.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture));

    private static bool TryParseNullableTimestamp(JsonElement element, out DateTimeOffset? value)
    {
        value = null;
        if (element.ValueKind == JsonValueKind.Null) return true;
        if (!TryParseTimestamp(element, out var parsed)) return false;
        value = parsed;
        return true;
    }

    private static bool TryParseTimestamp(JsonElement element, out DateTimeOffset value)
    {
        value = default;
        return element.ValueKind == JsonValueKind.String
            && DateTimeOffset.TryParseExact(
                element.GetString(),
                "yyyy-MM-dd'T'HH:mm:ss'Z'",
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out value);
    }

    private static bool TryParseNullableString(JsonElement element, out string? value)
    {
        value = null;
        if (element.ValueKind == JsonValueKind.Null) return true;
        if (element.ValueKind != JsonValueKind.String) return false;
        value = element.GetString();
        return value is not null;
    }

    private static bool TryParseNullableInt32(JsonElement element, out int? value)
    {
        value = null;
        if (element.ValueKind == JsonValueKind.Null) return true;
        if (!element.TryGetInt32(out var parsed)) return false;
        value = parsed;
        return true;
    }

    private static bool HasExactProperties(JsonElement element, params string[] expected)
    {
        if (element.ValueKind != JsonValueKind.Object) return false;
        var names = new HashSet<string>(expected, StringComparer.Ordinal);
        var count = 0;
        foreach (var property in element.EnumerateObject())
        {
            count++;
            if (!names.Remove(property.Name)) return false;
        }
        return count == expected.Length && names.Count == 0;
    }

    private sealed class BoundedSensitiveBuffer(
        Action<ReadOnlyMemory<byte>>? clearedBufferObserver) : IBufferWriter<byte>, IDisposable
    {
        private byte[]? buffer = ArrayPool<byte>.Shared.Rent(MaximumPlaintextBytes);
        private int written;

        public ReadOnlySpan<byte> WrittenSpan =>
            (buffer ?? throw new ObjectDisposedException(nameof(BoundedSensitiveBuffer)))
            .AsSpan(0, written);

        public void Advance(int count)
        {
            if (count < 0 || count > MaximumPlaintextBytes - written)
                throw new InvalidOperationException("Bundle serialization exceeded its fixed limit.");
            written += count;
        }

        public Memory<byte> GetMemory(int sizeHint = 0)
        {
            var requested = Math.Max(1, sizeHint);
            if (requested > MaximumPlaintextBytes - written)
                throw new InvalidOperationException("Bundle serialization exceeded its fixed limit.");
            return (buffer ?? throw new ObjectDisposedException(nameof(BoundedSensitiveBuffer)))
                .AsMemory(written, MaximumPlaintextBytes - written);
        }

        public Span<byte> GetSpan(int sizeHint = 0) => GetMemory(sizeHint).Span;

        public void Dispose()
        {
            var rented = Interlocked.Exchange(ref buffer, null);
            if (rented is null) return;
            CryptographicOperations.ZeroMemory(rented);
            var observer = clearedBufferObserver;
            var clearedProof = observer is null
                ? null
                : rented.AsMemory(0, MaximumPlaintextBytes).ToArray();
            ArrayPool<byte>.Shared.Return(rented, clearArray: false);
            if (clearedProof is not null) observer!(clearedProof);
        }
    }

    private static bool IsExpectedFailure(Exception exception) => exception is IOException
        or UnauthorizedAccessException
        or CryptographicException
        or InvalidDataException
        or JsonException
        or EncoderFallbackException
        or InvalidOperationException;
}
