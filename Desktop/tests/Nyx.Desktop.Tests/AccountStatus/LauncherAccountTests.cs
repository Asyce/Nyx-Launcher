using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Nyx.Desktop.Infrastructure.Accounts;
using Nyx.Desktop.Infrastructure.AccountStatus;
using Nyx.Desktop.Infrastructure.Exports;

namespace Nyx.Desktop.Tests.AccountStatus;

public sealed class LauncherAccountTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "nyx-pengo-account-" + Guid.NewGuid().ToString("N"));
    private static readonly Uri Origin = new("http://127.0.0.1:8501/");
    private readonly string token = Guid.NewGuid().ToString("N");
    private static readonly LauncherAccountDevice Alice = new("fixtureAlice", "fixtureDevice", DateTimeOffset.UtcNow.AddDays(1), true);
    public void Dispose() { if (Directory.Exists(root)) Directory.Delete(root, true); }

    private LauncherAccountVault Vault => new(root, new WindowsCurrentUserRoleBindingProtector());
    private LauncherAccountClient Client(Func<HttpRequestMessage, Task<HttpResponseMessage>> handler) =>
        new(root, Origin, new Handler(handler), new WindowsCurrentUserRoleBindingProtector(), TimeProvider.System);
    private sealed class Handler(Func<HttpRequestMessage, Task<HttpResponseMessage>> handle) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) => handle(request);
    }
    private static HttpResponseMessage Reply(object value, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = JsonContent.Create(value) };
    private void Connect(LauncherAccountDevice device) =>
        Vault.Replace(null, new(LauncherAccountVault.Format, device, token));
    private (string Name, byte[] Bytes) Local(string? server = "os_euro", string uid = "700000001", string id = "11")
    {
        var buffer = JsonSerializer.SerializeToUtf8Bytes(new
        {
            format = 1,
            profile = new { game = "hsr", server, uid },
            source = "launcher",
            kind = "pulls",
            completeness = "partial",
            observedAt = DateTimeOffset.UtcNow.ToString("O"),
            payload = new { pulls = new[] { new { id, name = "Fixture", banner = "character", rank = 5, time = 1767261600000L } } },
        });
        var name = "hsr-pulls-" + LauncherAccountOutbox.Hash(buffer) + ".json";
        File.WriteAllBytes(Path.Combine(LocalAccountExportStore.GetAccountFolder(root), name), buffer);
        return (name, buffer);
    }
    private static string ProfileId(string user, string uid = "700000001")
    {
        var owner = LauncherAccountOutbox.Hash(JsonSerializer.SerializeToUtf8Bytes(new object[] { "nyx-registered-owner", 1, user }));
        return LauncherAccountOutbox.Hash(JsonSerializer.SerializeToUtf8Bytes(new object[] { "nyx-game-profile", 1, owner,
            new { game = "hsr", server = "os_euro", uid } }));
    }

    [Fact]
    public async Task Pairing_protects_the_grant_defaults_to_local_and_revokes_only_the_current_device()
    {
        var revoked = false;
        using var client = Client(async req =>
        {
            var path = req.RequestUri!.AbsolutePath;
            if (path.EndsWith("/capabilities")) return Reply(new { device = true });
            if (path.EndsWith("/device/code"))
            {
                Assert.Null(req.Headers.Authorization);
                return Reply(new
                {
                    user_code = "ABCD1234",
                    device_code = Guid.NewGuid().ToString("N"),
                    verification_uri = Origin + "nyx/accounts?pair=1",
                    interval = 5,
                    expires_in = 300
                });
            }
            if (path.EndsWith("/device/token")) return Reply(new { access_token = token });
            Assert.Equal(token, req.Headers.Authorization?.Parameter);
            if (path.EndsWith("/launcher/identity"))
                return Reply(new { ownerId = Alice.OwnerId, deviceId = Alice.DeviceId, expiresAt = Alice.ExpiresAt });
            Assert.Equal(HttpMethod.Delete, req.Method);
            var body = await req.Content!.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(Alice.DeviceId, body.GetProperty("deviceId").GetString());
            revoked = true;
            return Reply(new { revoked = true });
        });
        var request = await client.BeginPairingAsync(default);
        Assert.Equal("ABCD1234", request.DisplayCode);
        Assert.Equal(Origin + "nyx/accounts?pair=1", request.BrowserUri.AbsoluteUri);
        var device = await client.CompletePairingAsync(request, default);
        Assert.False(device.AutomaticBackup);
        foreach (var file in Directory.GetFiles(root, "*", SearchOption.AllDirectories))
            Assert.DoesNotContain(token, Encoding.UTF8.GetString(File.ReadAllBytes(file)));
        Assert.Equal(device, client.CurrentDevice);
        await client.RevokeAsync(device, default);
        Assert.True(revoked);
        Assert.Null(client.CurrentDevice);
    }

    [Fact]
    public async Task Off_site_verification_address_is_rejected_before_receiving_or_saving_a_grant()
    {
        using var client = Client(req => Task.FromResult(req.RequestUri!.AbsolutePath.EndsWith("/capabilities")
            ? Reply(new { device = true })
            : Reply(new
            {
                user_code = "ABCD1234",
                device_code = Guid.NewGuid().ToString("N"),
                verification_uri = "https://example.invalid/",
                interval = 5,
                expires_in = 300
            })));
        await Assert.ThrowsAsync<InvalidDataException>(() => client.BeginPairingAsync(default));
        Assert.Null(client.CurrentDevice);
    }

    [Fact]
    public async Task Retry_after_a_lost_receipt_preserves_operation_and_validates_actual_owner_profile()
    {
        Connect(Alice);
        var file = Local();
        string? operation = null;
        using (var first = Client(async req =>
        {
            var body = await req.Content!.ReadFromJsonAsync<JsonElement>();
            operation = body.GetProperty("operationId").GetString();
            throw new HttpRequestException("Synthetic offline response.");
        }))
        {
            Assert.True(first.Queue(Alice, file.Name, file.Bytes));
            await Assert.ThrowsAsync<HttpRequestException>(() => first.SendPendingAsync(default));
            Assert.Equal((1, 0), first.UploadCounts(Alice));
        }
        using var next = Client(async req =>
        {
            Assert.Equal(Alice.OwnerId, Assert.Single(req.Headers.GetValues("x-nyx-account-id")));
            var body = await req.Content!.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(operation, body.GetProperty("operationId").GetString());
            Assert.Equal(0, body.GetProperty("expectedRevision").GetInt32());
            return Reply(new { verified = true, operationId = operation, kind = "pulls", revision = 1, profileId = ProfileId(Alice.OwnerId) });
        });
        Assert.Equal(1, await next.SendPendingAsync(default));
        Assert.True(next.Queue(Alice, file.Name, file.Bytes));
        Assert.Equal((0, 0), next.UploadCounts(Alice));
        Assert.True(File.Exists(Path.Combine(LocalAccountExportStore.GetAccountFolder(root), file.Name)));
    }

    [Fact]
    public async Task A_retry_queued_behind_an_upload_cannot_send_for_a_different_owner()
    {
        Connect(Alice);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        using var client = Client(async req =>
        {
            Interlocked.Increment(ref calls);
            var body = await req.Content!.ReadFromJsonAsync<JsonElement>();
            started.TrySetResult();
            await release.Task.WaitAsync(TimeSpan.FromSeconds(10));
            return Reply(new
            {
                verified = true,
                operationId = body.GetProperty("operationId").GetString(),
                kind = "pulls",
                revision = 1,
                profileId = ProfileId(Alice.OwnerId)
            });
        });
        var file = Local();
        Assert.True(client.Queue(Alice, file.Name, file.Bytes));
        var active = client.SendPendingAsync(default);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var queued = client.SendPendingAsync(default);
        var bob = Alice with { OwnerId = "fixtureBob", DeviceId = "otherDevice" };
        try
        {
            Vault.Replace(Alice, new(LauncherAccountVault.Format, bob, Guid.NewGuid().ToString("N")));
            var next = Local(uid: "700000002");
            Assert.True(client.Queue(bob, next.Name, next.Bytes));
        }
        finally { release.TrySetResult(); }
        Assert.Equal(1, await active);
        Assert.Equal(0, await queued);
        Assert.Equal(1, calls);
        Assert.Equal((1, 0), client.UploadCounts(bob));
    }

    [Fact]
    public async Task Rejected_device_authorization_does_not_confirm_revocation_or_discard_the_pending_session()
    {
        Connect(Alice);
        using var client = Client(_ => Task.FromResult(Reply(new { error = "unauthorized" }, HttpStatusCode.Unauthorized)));
        await Assert.ThrowsAnyAsync<HttpRequestException>(() => client.RevokeAsync(Alice, default));
        Assert.Equal(Alice, client.CurrentDevice);
        client.DisconnectLocally(Alice);
        Assert.Null(client.CurrentDevice);
    }

    [Theory]
    [InlineData(502, "text/html", "<html>gateway unavailable</html>")]
    [InlineData(503, "application/json", "{")]
    [InlineData(429, "text/plain", "try again")]
    [InlineData(200, "application/json", "{")]
    public async Task Unreadable_service_replies_keep_the_same_pending_operation_for_retry(int status, string type, string body)
    {
        Connect(Alice);
        var file = Local();
        string? operation = null;
        using var client = Client(async req =>
        {
            var sent = await req.Content!.ReadFromJsonAsync<JsonElement>();
            if (operation is null)
            {
                operation = sent.GetProperty("operationId").GetString();
                return new HttpResponseMessage((HttpStatusCode)status) { Content = new StringContent(body, Encoding.UTF8, type) };
            }
            Assert.Equal(operation, sent.GetProperty("operationId").GetString());
            Assert.Equal(0, sent.GetProperty("expectedRevision").GetInt32());
            return Reply(new { verified = true, operationId = operation, kind = "pulls", revision = 1, profileId = ProfileId(Alice.OwnerId) });
        });
        Assert.True(client.Queue(Alice, file.Name, file.Bytes));
        await client.RetryWhenAvailableAsync();
        Assert.NotNull(operation);
        Assert.Equal((1, 0), client.UploadCounts(Alice));
        Assert.Equal(1, await client.SendPendingAsync(default));
        Assert.Equal((0, 0), client.UploadCounts(Alice));
    }

    [Fact]
    public async Task A_confirmed_revision_conflict_blocks_only_its_profile_and_keeps_both_local_files()
    {
        Connect(Alice);
        var first = Local();
        var later = Local(id: "12");
        var other = Local(uid: "700000002");
        var requests = 0;
        using var client = Client(async req =>
        {
            var body = await req.Content!.ReadFromJsonAsync<JsonElement>();
            if (++requests == 1) return Reply(new { error = "conflict" }, HttpStatusCode.Conflict);
            return Reply(new
            {
                verified = true,
                operationId = body.GetProperty("operationId").GetString(),
                kind = "pulls",
                revision = 1,
                profileId = ProfileId(Alice.OwnerId, "700000002")
            });
        });
        foreach (var item in new[] { first, later, other }) Assert.True(client.Queue(Alice, item.Name, item.Bytes));
        Assert.Equal(1, await client.SendPendingAsync(default));
        Assert.Equal(0, await client.SendPendingAsync(default));
        Assert.Equal(2, requests);
        Assert.Equal((0, 2), client.UploadCounts(Alice));
        foreach (var item in new[] { first, later }) Assert.Equal(item.Bytes, File.ReadAllBytes(Path.Combine(LocalAccountExportStore.GetAccountFolder(root), item.Name)));
    }

    [Fact]
    public async Task Account_switch_ambiguous_identity_and_modified_local_files_do_not_send()
    {
        Connect(Alice);
        using var client = Client(_ => throw new InvalidOperationException("Unexpected network request."));
        var ambiguous = Local(null);
        Assert.False(client.Queue(Alice, ambiguous.Name, ambiguous.Bytes));
        var file = Local();
        Assert.True(client.Queue(Alice, file.Name, file.Bytes));
        var bob = Alice with { OwnerId = "fixtureBob", DeviceId = "otherDevice" };
        Vault.Replace(Alice, new(LauncherAccountVault.Format, bob, Guid.NewGuid().ToString("N")));
        Assert.False(client.Queue(Alice, file.Name, file.Bytes));
        Assert.Equal(0, await client.SendPendingAsync(default));
        Assert.Equal((0, 0), client.UploadCounts(bob));
        Vault.Replace(bob, new(LauncherAccountVault.Format, Alice, token));
        File.AppendAllText(Path.Combine(LocalAccountExportStore.GetAccountFolder(root), file.Name), " ");
        Assert.Equal(0, await client.SendPendingAsync(default));
        Assert.Equal((0, 1), client.UploadCounts(Alice));
    }
}
