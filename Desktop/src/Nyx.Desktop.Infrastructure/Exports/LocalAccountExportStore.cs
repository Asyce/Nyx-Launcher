using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Nyx.Desktop.Core.Exports;
using Nyx.Desktop.Infrastructure.Accounts;

namespace Nyx.Desktop.Infrastructure.Exports;

// Only completed, user-armed exports enter this device-local folder. An Accounts
// snapshot is also an ordinary file that the website can import offline.
public sealed class LocalAccountExportStore(Func<string> exportsDirectory, string dataDirectory,
    LauncherAccountClient? accounts = null) : ILocalAccountExportStore
{
    private LauncherAccountDevice? target;
    private const int MaximumInput = 16 * 1024 * 1024;
    internal const int MaximumSnapshot = 2 * 1024 * 1024;
    internal const int MaximumFiles = 128;
    internal const long MaximumStoredBytes = 64L * 1024 * 1024;
    public static string GetAccountFolder(string dataDirectory)
    {
        var folder = Path.Combine(Path.GetFullPath(dataDirectory), "Accounts", "This device");
        UigfPullExportWriter.EnsureSafeDestination(dataDirectory, folder);
        return folder;
    }

    public ILocalAccountExportStore BindLaunch()
    {
        if (accounts is null) return this;
        try { return new LocalAccountExportStore(exportsDirectory, dataDirectory, accounts) { target = accounts.CaptureDevice() }; }
        catch (Exception) { return new LocalAccountExportStore(exportsDirectory, dataDirectory); }
    }

    public async ValueTask<LocalAccountSave> SaveAsync(string gameId, ExportArtifactMetadata artifact, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (artifact.OutputPath is null || !Path.IsPathFullyQualified(artifact.OutputPath) ||
            artifact.ByteCount is <= 0 or > MaximumInput || artifact.ItemCount is < 0 or > 30000 ||
            !artifact.IsHandoffCurrent)
            throw new InvalidDataException("Local account export unavailable.");
        var root = Path.GetFullPath(exportsDirectory());
        var source = Path.GetFullPath(artifact.OutputPath);
        var folder = gameId switch
        {
            "gi" => "Genshin Impact",
            "hsr" => "Honkai Star Rail",
            "zzz" => "Zenless Zone Zero",
            "wuwa" => "Wuthering Waves",
            "ae" => "Arknights Endfield",
            _ => throw new InvalidDataException("Unsupported game."),
        };
        if (!string.Equals(Path.GetDirectoryName(source), Path.Combine(root, folder), StringComparison.OrdinalIgnoreCase) ||
            !source.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Unexpected account export folder.");
        UigfPullExportWriter.EnsureNoReparse(source, requireDirectory: false);
        await using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read,
            64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        if (input.Length != artifact.ByteCount) throw new InvalidDataException("Account export changed.");
        var bytes = new byte[checked((int)input.Length)];
        await input.ReadExactlyAsync(bytes, cancellationToken).ConfigureAwait(false);
        var sourceHash = Convert.ToHexStringLower(SHA256.HashData(bytes));
        // Unknown identities are per original. Equal UIDs on unknown servers and
        // anonymous files with identical records must stay independently removable.
        var evidence = SHA256.HashData(Encoding.UTF8.GetBytes(source.ToUpperInvariant() + "\n" + sourceHash));
        var legacyId = new Guid(evidence.AsSpan(0, 16)).ToString("D");
        var normalized = LocalAccountSnapshot.FromExport(gameId, artifact, bytes, legacyId);
        if (normalized.Length > MaximumSnapshot) throw new InvalidDataException("Account snapshot is too large.");

        var destination = GetAccountFolder(dataDirectory);
        var lockPath = Path.Combine(destination, ".writer.lock");
        UigfPullExportWriter.EnsureNoReparse(lockPath, requireDirectory: false);
        await using var lease = await AcquireWriterAsync(lockPath, cancellationToken).ConfigureAwait(false);
        var id = Convert.ToHexStringLower(SHA256.HashData(normalized));
        var target = Path.Combine(destination, gameId + "-" + artifact.Kind + "-" + id + ".json");
        UigfPullExportWriter.EnsureNoReparse(target, requireDirectory: false);
        if (File.Exists(target))
        {
            if (new FileInfo(target).Length != normalized.Length ||
                !(await File.ReadAllBytesAsync(target, cancellationToken).ConfigureAwait(false)).AsSpan().SequenceEqual(normalized))
                throw new InvalidDataException("Existing account snapshot could not be verified.");
            return QueueIfRequested();
        }
        var size = 0L;
        var count = 0;
        foreach (var existing in new DirectoryInfo(destination).EnumerateFiles("*.json"))
        {
            if ((existing.Attributes & FileAttributes.ReparsePoint) != 0 ||
                ++count >= MaximumFiles || (size += existing.Length) + normalized.Length > MaximumStoredBytes)
                throw new IOException("Local Accounts storage is full or unavailable.");
        }
        var temporary = Path.Combine(destination, "." + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            await using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                64 * 1024, FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                await output.WriteAsync(normalized, cancellationToken).ConfigureAwait(false);
                output.Flush(flushToDisk: true);
            }
            if (!(await File.ReadAllBytesAsync(temporary, cancellationToken).ConfigureAwait(false)).AsSpan().SequenceEqual(normalized))
                throw new IOException("Local account readback failed.");
            void Publish()
            {
                cancellationToken.ThrowIfCancellationRequested();
                UigfPullExportWriter.EnsureNoReparse(destination, requireDirectory: true);
                File.Move(temporary, target, overwrite: false);
            }
            if (artifact.HandoffAuthority is null) Publish();
            else if (artifact.HandoffAuthority is not IAchievementExportPublishAuthority authority || !authority.TryPublish(Publish))
                throw new InvalidOperationException("The account export approval expired.");
        }
        finally { File.Delete(temporary); }
        return QueueIfRequested();

        LocalAccountSave QueueIfRequested()
        {
            if (this.target is null || accounts is null) return LocalAccountSave.Saved;
            try
            {
                if (!artifact.IsHandoffCurrent || !accounts.Queue(this.target, Path.GetFileName(target), normalized))
                    return LocalAccountSave.SavedNeedsReview;
                _ = Task.Run(() => accounts.RetryWhenAvailableAsync(this.target));
                return LocalAccountSave.SavedForBackup;
            }
            catch (Exception) { return LocalAccountSave.SavedNeedsReview; }
        }
    }

    private static async Task<FileStream> AcquireWriterAsync(string path, CancellationToken token)
    {
        for (var attempt = 0; ; attempt++)
        {
            token.ThrowIfCancellationRequested();
            try { return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException ex) when (attempt < 20 && (ex.HResult & 0xFFFF) is 32 or 33)
            {
                await Task.Delay(50, token).ConfigureAwait(false);
            }
        }
    }
}
