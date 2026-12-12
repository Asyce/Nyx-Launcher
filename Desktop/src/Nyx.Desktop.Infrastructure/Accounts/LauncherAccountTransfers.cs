using System.Net;
using System.Text.Json;

namespace Nyx.Desktop.Infrastructure.Accounts;

public sealed partial class LauncherAccountClient
{
    private readonly SemaphoreSlim sending = new(1, 1);
    private readonly CancellationTokenSource stopping = new();
    private string AccountDataRoot => vault.DataRoot;

    public void SetAutomaticBackup(LauncherAccountDevice expected, bool enabled)
    {
        var account = vault.Read();
        if (account?.Device != expected) throw new InvalidOperationException("The selected account changed.");
        vault.Replace(expected, account with { Device = expected with { AutomaticBackup = enabled } });
    }

    internal LauncherAccountDevice? CaptureDevice()
    {
        var device = CurrentDevice;
        return device is { AutomaticBackup: true } && device.ExpiresAt > clock.GetUtcNow() ? device : null;
    }

    internal bool Queue(LauncherAccountDevice expected, string name, byte[] snapshot)
    {
        if (CaptureDevice() != expected) return false;
        using var value = JsonDocument.Parse(snapshot);
        return new LauncherAccountOutbox(AccountDataRoot, expected.OwnerId).Enqueue(name, value.RootElement);
    }

    public (int Waiting, int Review) UploadCounts(LauncherAccountDevice device)
    {
        if (device != CurrentDevice) throw new InvalidOperationException("The selected account changed.");
        return new LauncherAccountOutbox(AccountDataRoot, device.OwnerId).Counts();
    }

    public Task<int> SendPendingAsync(CancellationToken cancellationToken) =>
        SendPendingAsync(CaptureDevice(), cancellationToken);

    public async Task<int> SendPendingAsync(LauncherAccountDevice? expected, CancellationToken cancellationToken)
    {
        // A retry belongs to the device that requested it, even while another upload is finishing.
        if (expected is not { AutomaticBackup: true }) return 0;
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, stopping.Token);
        var token = linked.Token;
        await sending.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (CaptureDevice() != expected) return 0;
            var outbox = new LauncherAccountOutbox(AccountDataRoot, expected.OwnerId);
            if (outbox.Counts().Waiting == 0) return 0;
            var sent = 0;
            for (var n = 0; n < 128; n++)
            {
                token.ThrowIfCancellationRequested();
                var account = vault.Read();
                if (account?.Device != expected || expected.ExpiresAt <= clock.GetUtcNow()) break;
                var item = outbox.Prepare();
                if (item is null) break;
                JsonElement snapshot;
                try { snapshot = await outbox.ReadSnapshotAsync(item, token).ConfigureAwait(false); }
                catch (Exception e) when (e is FileNotFoundException or InvalidDataException or JsonException)
                {
                    outbox.Finish(item, null);
                    continue;
                }

                // An unreadable response is an unconfirmed delivery. Keep its exact operation for retry.
                if (CaptureDevice() != expected) break;
                try
                {
                    var reply = await RequestAsync(HttpMethod.Post, "launcher/backups", new
                    {
                        expectedRevision = item.ExpectedRevision,
                        operationId = item.OperationId,
                        snapshot,
                    }, account.Token, token, expected.OwnerId).ConfigureAwait(false);
                    var profile = snapshot.GetProperty("profile");
                    var ownerKey = LauncherAccountOutbox.Hash(JsonSerializer.SerializeToUtf8Bytes(new object[] { "nyx-registered-owner", 1, expected.OwnerId }));
                    var profileId = LauncherAccountOutbox.Hash(JsonSerializer.SerializeToUtf8Bytes(new object[] { "nyx-game-profile", 1, ownerKey,
                        new { game = profile.GetProperty("game"), server = profile.GetProperty("server"), uid = profile.GetProperty("uid") } }));
                    if (!reply.GetProperty("verified").GetBoolean() || reply.GetProperty("profileId").GetString() != profileId ||
                        reply.GetProperty("operationId").GetString() != item.OperationId ||
                        reply.GetProperty("kind").GetString() != snapshot.GetProperty("kind").GetString() ||
                        reply.GetProperty("revision").GetInt32() != item.ExpectedRevision + 1)
                    {
                        outbox.Finish(item, null);
                        continue;
                    }
                    outbox.Finish(item, reply.GetProperty("revision").GetInt32());
                    sent++;
                }
                catch (AccountResponseException e) when (e.StatusCode is HttpStatusCode.Conflict
                    or HttpStatusCode.BadRequest or HttpStatusCode.RequestEntityTooLarge)
                {
                    // Keep the original and the pending operation. An unrelated
                    // identified profile may still be sent by this account.
                    outbox.Finish(item, null);
                }
            }
            return sent;
        }
        finally { sending.Release(); }
    }

    public Task RetryWhenAvailableAsync() => RetryWhenAvailableAsync(null);

    public async Task RetryWhenAvailableAsync(LauncherAccountDevice? expected)
    {
        try { await SendPendingAsync(expected ?? CaptureDevice(), stopping.Token).ConfigureAwait(false); }
        catch (Exception) { /* Network, quota and local failures leave durable work for a later explicit retry or launch. */ }
    }
}
