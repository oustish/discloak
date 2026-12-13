namespace Discloak;

/// <summary>
/// One command at a time changes a catalog: it holds catalog.lock in the catalog folder open from before it loads the
/// catalog until it is done (a second one would save over what the first one saved). Windows closes the file when the
/// process ends, however it ends, and the file goes with it, so a lock is never left behind. Commands that only read do
/// not take it (ICommand.LocksCatalogFor). What the file says is only for the message to whoever has to wait.
/// </summary>
public sealed class CatalogLock : IDisposable
{
    public const string FileName = "catalog.lock";
    readonly FileStream file;
    readonly string? createdDir;

    CatalogLock(FileStream file, string? createdDir) { this.file = file; this.createdDir = createdDir; }

    /// <summary>The lock of the catalog in dir, or a UserException that says who holds it.</summary>
    public static CatalogLock Take(string dir, string command) =>
        TryTake(dir, command) ?? throw new UserException(
            $"The catalog in {dir} is being changed by another command: {Holder(dir) ?? "it does not say which"}. Nothing was done. " +
            "Run this again once that one has finished (commands that only read, such as status, find and restore, work meanwhile).");

    /// <summary>The lock, or null if another command holds it.</summary>
    public static CatalogLock? TryTake(string dir, string command)
    {
        string path = Path.Combine(dir, FileName);
        string? created = Directory.Exists(dir) ? null : dir;
        if (created != null) Directory.CreateDirectory(dir);
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                var file = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read, 1, FileOptions.DeleteOnClose);
                file.Write(Encoding.UTF8.GetBytes($"'{command}' (process {Environment.ProcessId} on {Environment.MachineName}, since {DateTime.Now:yyyy-MM-dd HH:mm})"));
                file.Flush();
                return new CatalogLock(file, created);
            }
            // a lock just given up is still being deleted for a moment ("access denied"); a held one stays held
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && attempt < 5) { Thread.Sleep(50); }
            catch (IOException) when (IsHeld(dir)) { return null; }
        }
    }

    /// <summary>Whether a command that changes the catalog is running.</summary>
    public static bool IsHeld(string dir)
    {
        string path = Path.Combine(dir, FileName);
        if (!File.Exists(path)) return false;
        try
        {
            using var probe = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
            return false;   // the holder lets others only read
        }
        catch (FileNotFoundException) { return false; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return true; }
    }

    /// <summary>The command that holds the lock, as it describes itself, or null.</summary>
    public static string? Holder(string dir)
    {
        try
        {
            using var input = new FileStream(Path.Combine(dir, FileName), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return new StreamReader(input, Encoding.UTF8).ReadToEnd() is { Length: > 0 } text ? text : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    public void Dispose()
    {
        file.Dispose();
        if (createdDir == null) return;
        // the folder was made for this command, which then made no catalog in it (a refused password, say)
        try { if (!Directory.EnumerateFileSystemEntries(createdDir).Any()) Directory.Delete(createdDir); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
