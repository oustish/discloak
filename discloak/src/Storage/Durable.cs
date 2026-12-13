namespace Discloak;

/// <summary>
/// Files that must survive a crash or a power cut. Windows keeps written data in memory for a while but may record a
/// rename on the disk at once, so "write a temp file, rename it" alone can leave a file of the right size full of zeros.
/// Everything here reaches the disk before it takes its final name: after a crash the old file is there or the new one,
/// whole either way.
/// </summary>
public static class Durable
{
    static readonly TimeSpan RetryFor = TimeSpan.FromSeconds(10);

    /// <summary>Writes a file through a temp file next to it.</summary>
    public static void WriteAllBytes(string path, ReadOnlySpan<byte> data)
    {
        string tmp = path + ".tmp";
        using (var output = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            output.Write(data);
            output.Flush(flushToDisk: true);
        }
        Replace(tmp, path);
    }

    /// <summary>Copies a file through a temp file next to the target (which is replaced if it exists).</summary>
    public static void Copy(string from, string to)
    {
        string tmp = to + ".tmp";
        CopyTo(from, tmp);
        Replace(tmp, to);
    }

    /// <summary>Copies a file straight to its place and to the disk (for new files nothing reads yet, and temp files).</summary>
    public static void CopyTo(string from, string to)
    {
        using var input = new FileStream(from, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, FileOptions.SequentialScan);
        using var output = new FileStream(to, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20);
        input.CopyTo(output);
        output.Flush(flushToDisk: true);
    }

    /// <summary>
    /// Gives a finished temp file its final name. Another process may have the old file open for a moment (a read-only
    /// command loading the catalog, a virus scanner): that is waited for.
    /// </summary>
    public static void Replace(string tmp, string path)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            try { File.Move(tmp, path, overwrite: true); return; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && watch.Elapsed < RetryFor && File.Exists(tmp)) { Thread.Sleep(50); }
        }
    }
}
