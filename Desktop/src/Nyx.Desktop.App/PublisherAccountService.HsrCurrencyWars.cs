using Nyx.Desktop.Core.AccountStatus;

namespace Nyx_Desktop_App;

public sealed partial class PublisherAccountService
{
    // Independent opt-in capture; migrations never enable its consent.
    public static bool HsrCurrencyWarsAvailable => true;

    public async Task<HoyoLabHsrCurrencyWarsReadResult> RefreshHsrCurrencyWarsAsync(
        string expectedSlotId,
        PublisherRoleBinding expectedBinding,
        CancellationToken cancellationToken = default)
    {
        if (!HsrCurrencyWarsAvailable || !HoyoLabAccountSlotRules.IsValidSlotId(expectedSlotId)
            || !PublisherAccountCatalog.IsValidRoleBinding("hsr", expectedBinding)
            || !consent.IsEnabled("HoYoLAB") || !HasUsableHoyoAccount()
            || !OwnsProfile("HoYoLAB") || disposed)
            return new(HoyoLabHsrCurrencyWarsReadStatus.NotEnabled);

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
                return new(HoyoLabHsrCurrencyWarsReadStatus.NotEnabled);

            var before = hoyoGameBundle.TryLoad();
            if (before?.Consents.CurrencyWars != true || before.SelectedRole != expectedBinding
                || TryLoadRoleRecord("hsr", operation)?.Binding != expectedBinding)
                return new(HoyoLabHsrCurrencyWarsReadStatus.NotEnabled);

            await using var window = CreateWindow("HoYoLAB", operation);
            await window.InitializeAsync(
                PublisherAccountCatalog.Get("hsr").ResourceUri!,
                visible: false,
                purpose: PublisherSessionPurpose.Resource,
                gameId: "hsr",
                "Refresh Currency Wars records",
                token);
            var proof = await window.GetSessionProofAsync(token);
            if (proof != PublisherSessionProof.Authenticated)
                return new(proof == PublisherSessionProof.LoginRequired
                    ? HoyoLabHsrCurrencyWarsReadStatus.LoginRequired
                    : HoyoLabHsrCurrencyWarsReadStatus.NeedsReview);

            var result = await window.ReadHsrCurrencyWarsAsync(expectedBinding, token);
            if (result.Status != HoyoLabHsrCurrencyWarsReadStatus.Completed || result.Snapshot is null)
                return result;

            lock (sync)
            {
                if (!CanPublish("HoYoLAB", operation) || !CanUseGameBundle("hsr", operation)
                    || operation.HoyoContext?.SlotId != expectedSlotId)
                    return new(HoyoLabHsrCurrencyWarsReadStatus.Canceled);
                var current = hoyoGameBundle.TryLoad();
                if (current?.Consents.CurrencyWars != true || current.SelectedRole != expectedBinding
                    || TryLoadRoleRecord("hsr", operation)?.Binding != expectedBinding)
                    return new(HoyoLabHsrCurrencyWarsReadStatus.Canceled);
                var observedAt = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
                if (!hoyoGameBundle.TryRecordHsrCurrencyWars(expectedBinding, result.Snapshot, observedAt, token))
                    return new(HoyoLabHsrCurrencyWarsReadStatus.LocalStorageUnavailable);
                if (!CanPublish("HoYoLAB", operation))
                    return new(HoyoLabHsrCurrencyWarsReadStatus.Canceled);
            }
            _ = SyncHoyoAfterCaptureAsync("hsr", operation, fullRefresh: true);
            Updated?.Invoke(this, EventArgs.Empty);
            return result;
        }
        catch (OperationCanceledException)
        {
            return new(HoyoLabHsrCurrencyWarsReadStatus.Canceled);
        }
        catch (Exception)
        {
            // A failed refresh retains the last complete Currency Wars observation.
            return new(HoyoLabHsrCurrencyWarsReadStatus.NeedsReview);
        }
        finally
        {
            if (enteredGate) hoyoGate.Release();
        }
    }
}
