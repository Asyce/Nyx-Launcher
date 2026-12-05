using System.Security.Cryptography;
using System.Text.Json;
using Nyx.Desktop.Infrastructure.AccountStatus;
using Nyx.Desktop.Infrastructure.Exports;

namespace Nyx.Desktop.Infrastructure.Accounts;

public sealed record LauncherAccountDevice(string OwnerId, string DeviceId, DateTimeOffset ExpiresAt, bool AutomaticBackup);

internal sealed record ProtectedLauncherAccount(string Format, LauncherAccountDevice Device, string Token)
{
    public override string ToString() => nameof(ProtectedLauncherAccount);
}

internal sealed class LauncherAccountVault(string dataDirectory, IPublisherRoleBindingProtector protector)
{
    private const int MaxBytes = 16_384;
    internal const string Format = "nyx-pengo-account-device-v1";
    private readonly string root = Path.GetFullPath(dataDirectory);
    internal string DataRoot => root;
    internal string DirectoryPath => Path.Combine(root, "Accounts", "Connection");
    private string AccountPath => Path.Combine(DirectoryPath, "device.bin");

    public ProtectedLauncherAccount? Read()
    {
        UigfPullExportWriter.EnsureNoReparse(AccountPath, requireDirectory: false);
        if (!File.Exists(AccountPath)) return null;
        using var input = new FileStream(AccountPath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        if (input.Length is <= 0 or > MaxBytes) throw new InvalidDataException("Invalid device registration.");
        var buffer = new byte[(int)input.Length];
        input.ReadExactly(buffer);
        var plain = protector.Unprotect(buffer);
        try
        {
            if (plain.Length is 0 or > MaxBytes) throw new InvalidDataException("Invalid device registration.");
            var value = JsonSerializer.Deserialize<ProtectedLauncherAccount>(plain);
            if (value?.Format != Format || value.Device is null || !LauncherAccountClient.IsId(value.Device.OwnerId) ||
                !LauncherAccountClient.IsId(value.Device.DeviceId) || !LauncherAccountClient.IsToken(value.Token))
                throw new InvalidDataException("Invalid device registration.");
            return value;
        }
        finally { CryptographicOperations.ZeroMemory(plain); }
    }

    // Compare the identity under a cross-process file lease. A stale completion
    // can never replace a newer pairing or recreate a disconnected session.
    public void Replace(LauncherAccountDevice? expected, ProtectedLauncherAccount? next)
    {
        UigfPullExportWriter.EnsureSafeDestination(root, DirectoryPath);
        var leasePath = Path.Combine(DirectoryPath, ".update.lock");
        UigfPullExportWriter.EnsureNoReparse(leasePath, requireDirectory: false);
        using var lease = new FileStream(leasePath, FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
        var current = Read();
        if (current?.Device != expected) throw new InvalidOperationException("The selected account changed.");
        if (next is null)
        {
            if (current is not null) File.Delete(AccountPath);
            return;
        }
        var plain = JsonSerializer.SerializeToUtf8Bytes(next);
        try
        {
            var bytes = protector.Protect(plain);
            if (bytes.Length is 0 or > MaxBytes) throw new InvalidDataException("Invalid protected registration.");
            var temporary = Path.Combine(DirectoryPath, Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                    4096, FileOptions.WriteThrough))
                {
                    output.Write(bytes);
                    output.Flush(flushToDisk: true);
                }
                var check = protector.Unprotect(File.ReadAllBytes(temporary));
                try
                {
                    if (!CryptographicOperations.FixedTimeEquals(plain, check))
                        throw new InvalidDataException("Device registration could not be verified.");
                }
                finally { CryptographicOperations.ZeroMemory(check); }
                File.Move(temporary, AccountPath, overwrite: true);
            }
            finally { File.Delete(temporary); }
        }
        finally { CryptographicOperations.ZeroMemory(plain); }
    }
}
