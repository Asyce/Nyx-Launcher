using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Nyx.Desktop.Infrastructure.AccountStatus;

namespace Nyx.Desktop.Infrastructure.Accounts;

public sealed class LauncherPairingRequest
{
    internal LauncherPairingRequest(string deviceCode, string displayCode, Uri browserUri,
        DateTimeOffset deadline, TimeSpan interval, LauncherAccountDevice? previous)
        => (DeviceCode, DisplayCode, BrowserUri, Deadline, Interval, Previous) =
            (deviceCode, displayCode, browserUri, deadline, interval, previous);

    internal string DeviceCode { get; }
    internal TimeSpan Interval { get; }
    internal LauncherAccountDevice? Previous { get; }
    public string DisplayCode { get; }
    public Uri BrowserUri { get; }
    public DateTimeOffset Deadline { get; }
}

public sealed partial class LauncherAccountClient : IDisposable
{
    private const string Api = "api/registered/";
    private readonly HttpClient http;
    private readonly LauncherAccountVault vault;
    private readonly TimeProvider clock;
    private readonly Uri browserUri;

    public LauncherAccountClient(string dataDirectory) : this(dataDirectory, new Uri("https://pengo.gg/"),
        new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false },
        new WindowsCurrentUserRoleBindingProtector(), TimeProvider.System)
    { }

    internal LauncherAccountClient(string dataDirectory, Uri origin, HttpMessageHandler handler,
        IPublisherRoleBindingProtector protector, TimeProvider clock)
    {
        if (origin != new Uri("https://pengo.gg/") &&
            !(origin.Scheme == "http" && origin.Host == "127.0.0.1" && origin.PathAndQuery == "/" && origin.UserInfo.Length == 0 && origin.Fragment.Length == 0))
            throw new ArgumentException("Unsupported account origin.", nameof(origin));
        http = new HttpClient(handler) { BaseAddress = origin, Timeout = TimeSpan.FromSeconds(20) };
        vault = new LauncherAccountVault(dataDirectory, protector);
        this.clock = clock;
        browserUri = new Uri(origin, "nyx/accounts?pair=1");
    }

    public LauncherAccountDevice? CurrentDevice => vault.Read()?.Device;
    public void DisconnectLocally(LauncherAccountDevice expected) => vault.Replace(expected, null);
    internal static bool IsId(string? value) => value is { Length: > 0 and <= 128 } &&
        value.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-');
    internal static bool IsToken(string? value) => value is { Length: >= 8 and <= 2048 } &&
        value.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '+' or '/' or '=' or '.' or '~');

    public async Task<LauncherPairingRequest> BeginPairingAsync(CancellationToken cancellationToken)
    {
        var previous = CurrentDevice;
        if (previous is not null) throw new InvalidOperationException("Disconnect the previous launcher account first.");
        var capabilities = await RequestAsync(HttpMethod.Get, "capabilities", null, null, cancellationToken).ConfigureAwait(false);
        if (!capabilities.TryGetProperty("device", out var enabled) || enabled.ValueKind != JsonValueKind.True)
            throw new InvalidOperationException("Launcher pairing is unavailable.");
        var grant = await RequestAsync(HttpMethod.Post, "auth/device/code", new { client_id = "nyx-launcher" }, null, cancellationToken).ConfigureAwait(false);
        var deviceCode = grant.GetProperty("device_code").GetString();
        var userCode = grant.GetProperty("user_code").GetString() ?? "";
        var seconds = grant.GetProperty("expires_in").GetInt32();
        var interval = grant.GetProperty("interval").GetInt32();
        if (!IsToken(deviceCode) || !(userCode.Length == 8 || userCode.Length == 9 && userCode[4] == '-') ||
            userCode.Replace("-", "").Length != 8 || !userCode.Replace("-", "").All(char.IsAsciiLetterOrDigit) ||
            grant.GetProperty("verification_uri").GetString() != browserUri.AbsoluteUri || seconds is < 1 or > 600 ||
            interval is < 1 or > 60) throw new InvalidDataException("Invalid pairing request.");
        return new LauncherPairingRequest(deviceCode!, userCode, browserUri, clock.GetUtcNow().AddSeconds(seconds),
            TimeSpan.FromSeconds(Math.Max(5, interval)), previous);
    }

    public async Task<LauncherAccountDevice> CompletePairingAsync(LauncherPairingRequest pending, CancellationToken cancellationToken)
    {
        var delay = pending.Interval;
        while (clock.GetUtcNow().Add(delay) < pending.Deadline)
        {
            await Task.Delay(delay, clock, cancellationToken).ConfigureAwait(false);
            if (clock.GetUtcNow() >= pending.Deadline) break;
            JsonElement grant;
            try
            {
                grant = await RequestAsync(HttpMethod.Post, "auth/device/token", new
                {
                    client_id = "nyx-launcher",
                    device_code = pending.DeviceCode,
                    grant_type = "urn:ietf:params:oauth:grant-type:device_code",
                }, null, cancellationToken).ConfigureAwait(false);
            }
            catch (AccountResponseException e) when (e.Code is "authorization_pending" or "slow_down")
            {
                if (e.Code == "slow_down") delay += TimeSpan.FromSeconds(5);
                continue;
            }
            var token = grant.GetProperty("access_token").GetString();
            if (!IsToken(token)) throw new InvalidDataException("Invalid launcher grant.");
            var identity = await RequestAsync(HttpMethod.Get, "launcher/identity", null, token, cancellationToken).ConfigureAwait(false);
            var owner = identity.GetProperty("ownerId").GetString();
            var id = identity.GetProperty("deviceId").GetString();
            var expires = identity.GetProperty("expiresAt").GetDateTimeOffset();
            if (!IsId(owner) || !IsId(id) || expires <= clock.GetUtcNow())
                throw new InvalidDataException("Invalid device identity.");
            var device = new LauncherAccountDevice(owner!, id!, expires, false);
            cancellationToken.ThrowIfCancellationRequested();
            vault.Replace(pending.Previous, new ProtectedLauncherAccount(LauncherAccountVault.Format, device, token!));
            return device;
        }
        throw new TimeoutException("The device code expired.");
    }

    public async Task RevokeAsync(LauncherAccountDevice expected, CancellationToken cancellationToken)
    {
        var account = vault.Read();
        if (account?.Device != expected) throw new InvalidOperationException("The selected account changed.");
        try
        {
            var result = await RequestAsync(HttpMethod.Delete, "launcher/devices", new { deviceId = expected.DeviceId },
                account.Token, cancellationToken, expected.OwnerId).ConfigureAwait(false);
            if (!result.GetProperty("revoked").GetBoolean()) throw new InvalidDataException("Revocation unconfirmed.");
        }
        catch (AccountResponseException e) when (e.StatusCode == HttpStatusCode.Unauthorized) { }
        vault.Replace(expected, null);
    }

    private async Task<JsonElement> RequestAsync(HttpMethod method, string path, object? body, string? token,
        CancellationToken cancellationToken, string? owner = null, int limit = 16_384)
    {
        using var request = new HttpRequestMessage(method, Api + path);
        if (body is not null) request.Content = JsonContent.Create(body);
        if (token is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (owner is not null) request.Headers.Add("x-nyx-account-id", owner);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
        var length = response.Content.Headers.ContentLength;
        if (length > limit || response.Content.Headers.ContentType?.MediaType != "application/json")
            throw new InvalidDataException("Account service is unavailable.");
        await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
        using var buffer = new MemoryStream();
        var block = new byte[8192];
        while (true)
        {
            var count = await stream.ReadAsync(block, timeout.Token).ConfigureAwait(false);
            if (count == 0) break;
            if (buffer.Length + count > limit) throw new InvalidDataException("Account response exceeds its limit.");
            buffer.Write(block, 0, count);
        }
        buffer.Position = 0;
        using var json = await JsonDocument.ParseAsync(buffer, cancellationToken: timeout.Token).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            var code = json.RootElement.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.String ? error.GetString() : null;
            throw new AccountResponseException(response.StatusCode, IsId(code) ? code! : "request_failed");
        }
        return json.RootElement.Clone();
    }

    private sealed class AccountResponseException(HttpStatusCode status, string code)
        : HttpRequestException("Account request did not complete.", null, status)
    {
        internal string Code { get; } = code;
    }

    public void Dispose()
    {
        stopping.Cancel();
        http.Dispose();
    }
}
