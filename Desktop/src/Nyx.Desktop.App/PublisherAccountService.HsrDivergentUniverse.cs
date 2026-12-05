using Nyx.Desktop.Core.AccountStatus;

namespace Nyx_Desktop_App;

public sealed partial class PublisherAccountService
{
    // Retired product feature. Keep the legacy snapshot/consent codecs so older
    // backups remain recoverable, but expose no control or new capture path.
    public static bool HsrDivergentUniverseAvailable => false;

    public async Task<HoyoLabHsrDivergentUniverseReadResult> RefreshHsrDivergentUniverseAsync(
        string expectedSlotId,
        PublisherRoleBinding expectedBinding,
        CancellationToken cancellationToken = default)
    {
        if (!HsrDivergentUniverseAvailable || !HoyoLabAccountSlotRules.IsValidSlotId(expectedSlotId)
            || !PublisherAccountCatalog.IsValidRoleBinding("hsr", expectedBinding)
            || !consent.IsEnabled("HoYoLAB") || !HasUsableHoyoAccount()
            || !OwnsProfile("HoYoLAB") || disposed)
            return new(HoyoLabHsrDivergentUniverseReadStatus.NotEnabled);

        using var operation = CreateOperation("HoYoLAB", cancellationToken);
        var token = operation.Cancellation.Token;
        var enteredGate = false;
        try
        {
            await hoyoGate.WaitAsync(token);
            enteredGate = true;
            if (!ProfileAccessAllowedAfterGate("HoYoLAB", consentRequired: true, operation)
                || !CanUseGameBundle("hsr", operation)
                || operation.HoyoContext?.SlotId != expectedSlotId)
                return new(HoyoLabHsrDivergentUniverseReadStatus.NotEnabled);

            var before = hoyoGameBundle.TryLoad();
            if (before?.Consents.DivergentUniverse != true || before.SelectedRole != expectedBinding
                || TryLoadRoleRecord("hsr", operation)?.Binding != expectedBinding)
                return new(HoyoLabHsrDivergentUniverseReadStatus.NotEnabled);

            await using var window = CreateWindow("HoYoLAB", operation);
            await window.InitializeAsync(
                PublisherAccountCatalog.Get("hsr").ResourceUri!,
                visible: false,
                purpose: PublisherSessionPurpose.Resource,
                gameId: "hsr",
                "Refresh Divergent Universe records",
                token);
            var proof = await window.GetSessionProofAsync(token);
            if (proof != PublisherSessionProof.Authenticated)
                return new(proof == PublisherSessionProof.LoginRequired
                    ? HoyoLabHsrDivergentUniverseReadStatus.LoginRequired
                    : HoyoLabHsrDivergentUniverseReadStatus.NeedsReview);

            var result = await window.ReadHsrDivergentUniverseAsync(expectedBinding, token);
            if (result.Status != HoyoLabHsrDivergentUniverseReadStatus.Completed || result.Snapshot is null)
                return result;

            lock (sync)
            {
                if (!CanPublish("HoYoLAB", operation) || !CanUseGameBundle("hsr", operation)
                    || operation.HoyoContext?.SlotId != expectedSlotId)
                    return new(HoyoLabHsrDivergentUniverseReadStatus.Canceled);
                var current = hoyoGameBundle.TryLoad();
                if (current?.Consents.DivergentUniverse != true || current.SelectedRole != expectedBinding
                    || TryLoadRoleRecord("hsr", operation)?.Binding != expectedBinding)
                    return new(HoyoLabHsrDivergentUniverseReadStatus.Canceled);
                var observedAt = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
                if (!hoyoGameBundle.TryRecordHsrDivergentUniverse(expectedBinding, result.Snapshot, observedAt, token))
                    return new(HoyoLabHsrDivergentUniverseReadStatus.LocalStorageUnavailable);
                if (!CanPublish("HoYoLAB", operation))
                    return new(HoyoLabHsrDivergentUniverseReadStatus.Canceled);
            }
            _ = SyncHoyoAfterCaptureAsync("hsr", operation, fullRefresh: true);
            Updated?.Invoke(this, EventArgs.Empty);
            return result;
        }
        catch (OperationCanceledException)
        {
            return new(HoyoLabHsrDivergentUniverseReadStatus.Canceled);
        }
        catch (Exception)
        {
            // A failed refresh retains the last complete Divergent Universe observation.
            return new(HoyoLabHsrDivergentUniverseReadStatus.NeedsReview);
        }
        finally
        {
            if (enteredGate) hoyoGate.Release();
        }
    }
}
