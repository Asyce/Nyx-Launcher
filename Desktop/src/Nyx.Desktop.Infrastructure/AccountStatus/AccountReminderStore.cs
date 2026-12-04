using System.Text.Json;
using Nyx.Desktop.Core.AccountStatus;

namespace Nyx.Desktop.Infrastructure.AccountStatus;

/// <summary>One atomic, opaque local marker per account and cycle; no credentials or UID are stored.</summary>
public sealed class AccountReminderStore
{
    private readonly string dataRoot;
    private readonly string directory;
    public AccountReminderStore(string dataDirectory)
    {
        dataRoot = Path.GetFullPath(dataDirectory);
        directory = Path.Combine(dataRoot, "Reminders");
    }

    public bool IsDone(string key, AccountReminder reminder, DateTimeOffset now)
    {
        if (now < reminder.Start || now >= reminder.End) return false;
        try
        {
            var value = Read(EntryPath(key));
            return value?.Version == 1 && value.End == reminder.End && value.MarkedAt >= reminder.Start && value.MarkedAt <= now;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException) { return false; }
    }

    public void SetDone(string key, AccountReminder reminder, bool done, DateTimeOffset now)
    {
        if (now < reminder.Start || now >= reminder.End) throw new InvalidOperationException("This period has ended. Refresh its schedule.");
        var path = EntryPath(key);
        if (Read(path) is { Version: not 1 }) throw new InvalidDataException("This reminder belongs to a newer Nyx version.");
        if (!done) { File.Delete(path); return; }
        Directory.CreateDirectory(directory);
        ValidatePath(directory);
        var active = 0;
        foreach (var file in Directory.EnumerateFiles(directory, "*.json").Take(1025))
        {
            if (!IsKey(Path.GetFileNameWithoutExtension(file))) continue;
            ValidatePath(file);
            Marker? old;
            try { old = Read(file); } catch (JsonException) { old = null; }
            if (old?.Version == 1 && old.End <= now) File.Delete(file);
            else active++;
        }
        if (active >= 512 && !File.Exists(path)) throw new IOException("Too many saved reminders.");
        var temporary = path + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, new Marker(1, reminder.End, now));
                stream.Flush(flushToDisk: true);
            }
            ValidatePath(path);
            File.Move(temporary, path, overwrite: true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    private string EntryPath(string key)
    {
        if (!IsKey(key)) throw new ArgumentException("Invalid reminder key.");
        ValidatePath(dataRoot);
        ValidatePath(directory);
        var result = Path.Combine(directory, key + ".json");
        ValidatePath(result);
        return result;
    }

    private static void ValidatePath(string path)
    {
        try
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) throw new IOException("Reminder path is unavailable.");
        }
        catch (FileNotFoundException) { }
        catch (DirectoryNotFoundException) { }
    }

    private static bool IsKey(string key) => key.Length == 64 && key.All(char.IsAsciiHexDigitLower);

    private static Marker? Read(string path)
    {
        if (!File.Exists(path)) return null;
        if (new FileInfo(path).Length > 1024) throw new IOException("Reminder is too large.");
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        return JsonSerializer.Deserialize<Marker>(stream);
    }

    private sealed record Marker(int Version, DateTimeOffset End, DateTimeOffset MarkedAt);
}
