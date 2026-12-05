using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;

namespace Nyx.Desktop.Infrastructure.Content;

public sealed partial class LauncherVisualsCache
{
    private readonly Dictionary<string, (FileStamp Stamp, string Hash)> verifiedVisualFiles = new(StringComparer.OrdinalIgnoreCase);

    private bool VerifyHistoryFile(string path, Asset asset)
    {
        if (!IsRegularFile(path)) return false;
        using var stream = File.OpenRead(path);
        return stream.Length == asset.Size && HasExpectedSignature(stream, asset.MediaType)
            && HasVerifiedHash(stream, path, asset.Sha256);
    }

    private bool HasVerifiedHash(FileStream stream, string path, string expectedHash)
    {
        // FileShare.Read holds this version stable during validation. An atomic replacement
        // changes its file ID. In-place writes also change the filesystem change time.
        var stamp = GetFileStamp(stream);
        if (stamp is { } current)
        {
            lock (verifiedVisualFiles)
                if (verifiedVisualFiles.TryGetValue(path, out var saved) && saved.Stamp == current && saved.Hash == expectedHash)
                    return true;
        }
        if (Convert.ToHexStringLower(SHA256.HashData(stream)) != expectedHash) return false;
        if (stamp is { } verified && verified == GetFileStamp(stream))
        {
            lock (verifiedVisualFiles)
            {
                if (verifiedVisualFiles.Count >= 128 && !verifiedVisualFiles.ContainsKey(path)) verifiedVisualFiles.Clear();
                verifiedVisualFiles[path] = (verified, expectedHash);
            }
        }
        return true;
    }

    private readonly record struct FileStamp(ulong Volume, Guid Id, long ChangeTime, long LastWriteTime, long Length);

    private static FileStamp? GetFileStamp(FileStream stream)
    {
        if (!OperatingSystem.IsWindows()
            || !ReadFileId(stream.SafeFileHandle, 18, out var id, (uint)Marshal.SizeOf<FileIdInfo>())
            || !ReadFileTimes(stream.SafeFileHandle, 0, out var times, (uint)Marshal.SizeOf<FileBasicInfo>())
            || id.Id == Guid.Empty || times.ChangeTime <= 0) return null;
        return new(id.Volume, id.Id, times.ChangeTime, times.LastWriteTime, stream.Length);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileIdInfo { public ulong Volume; public Guid Id; }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileBasicInfo { public long CreationTime, LastAccessTime, LastWriteTime, ChangeTime; public uint Attributes; }

    [DllImport("kernel32.dll", EntryPoint = "GetFileInformationByHandleEx", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ReadFileId(SafeFileHandle file, int infoClass, out FileIdInfo info, uint size);

    [DllImport("kernel32.dll", EntryPoint = "GetFileInformationByHandleEx", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ReadFileTimes(SafeFileHandle file, int infoClass, out FileBasicInfo info, uint size);
}
