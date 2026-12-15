namespace Discloak;

/// <summary>
/// Repair data for the three files a disc is nothing without once the catalog is gone, in _repair\: the session's
/// manifest (which file lies where), discloak.key and disc.json. The same kind a catalog backup has (Rs): per-block hashes
/// and Reed-Solomon blocks, over the bytes as they are on the disc, so nothing here needs the password. Since 0.15.0;
/// older versions ignore the folder, and discs without it are read as before. The packs have none: 'copies' is for those.
/// </summary>
public static class DiscRepair
{
    public const string FolderName = "_repair";
    const int Percent = 25;

    static string[] FilesOf(int session) => [DiscFiles.ManifestFor(session), KeyFile.FileName, DiscFiles.InfoName];

    /// <summary>
    /// A manifest of several units of 64 MiB (some 200,000 files each) gets the same repair data in bytes as one of a
    /// single unit, so the space it takes is known before the disc is planned.
    /// </summary>
    static int PercentFor(long length) => (int)Math.Max(1, Percent / Math.Max(1, length / DiscFormat.PackData));

    /// <summary>The space to keep for the folder on every disc and session.</summary>
    public static long SpaceOnDisc()
    {
        long total = DiscSpace.Folder(0) + DiscSpace.FolderEntry;
        foreach (long length in new[] { FileCrypto.StoredSize(DiscFormat.PackData), 8192, 1024 })   // manifest, discloak.key, disc.json
        {
            var (blockSize, data, parity) = Rs.Layout(length, Percent);
            total += DiscSpace.OnDisc(((long)parity + 1) * blockSize) + DiscSpace.OnDisc(512 + 80 * (data + parity));
        }
        return total;
    }

    /// <summary>What the written folder takes (0: there is none).</summary>
    public static long SpaceOf(string discDir)
    {
        string dir = Path.Combine(discDir, FolderName);
        return Directory.Exists(dir) ? DiscSpace.Folder(dir) + DiscSpace.FolderEntry : 0;
    }

    /// <summary>
    /// Writes the folder for a staged session, as far as the disc has `room` bytes left for it (null: not known, all of it):
    /// without room for all of it, only the data of the two small files (some 25 KB). An added session always gets that, from
    /// the disc's reserve if need be: it replaces both files, and the data an earlier session left would be for the old ones.
    /// Returns the part of the room it takes (what is left out is said).
    /// </summary>
    public static long Write(string discDir, int session, long? room)
    {
        string dir = Path.Combine(discDir, FolderName), manifest = DiscFiles.ManifestFor(session);
        foreach (string name in FilesOf(session)) WriteFor(discDir, name);
        long space = SpaceOf(discDir);
        if (room is not long limit || space <= limit) return space;
        foreach (string file in new[] { ".par", ".repair.json" }) File.Delete(Path.Combine(dir, manifest + file));
        long small = SpaceOf(discDir);
        if (small <= limit || session > 1)
        {
            Console.WriteLine($"Note: {FolderName} has no repair data for {manifest}: the disc has no room left for it ({SizeText.Bytes(space - small)} bytes).");
            return Math.Clamp(limit, 0, small);
        }
        Directory.Delete(dir, true);
        Console.WriteLine($"Note: no {FolderName} folder: the disc has no room left for the repair data of its manifest and key file ({SizeText.Bytes(space)} bytes).");
        return 0;
    }

    /// <summary>
    /// The repair data of disc.json is of an earlier session than disc.json itself: a later one came without its own (0.15.0, if
    /// the disc had no room for it). Then what it has for discloak.key is of that session too.
    /// </summary>
    public static bool IsOfEarlierSession(string discDir, bool noCache = false)
    {
        try
        {
            return Read(discDir, DiscFiles.InfoName, noCache) is { } bytes && JsonStore.ParseObject<DiscInfo>(bytes, DiscFiles.InfoName) is { } then &&
                   JsonStore.ReadObject<DiscInfo>(Path.Combine(discDir, DiscFiles.InfoName)) is { } now &&
                   then.Label.Equals(now.Label, StringComparison.OrdinalIgnoreCase) && then.Sessions < now.Sessions;
        }
        catch (Exception ex) when (ex is JsonException or IOException) { return false; }
    }

    /// <summary>The repair data of one file in the disc folder, as the file is now.</summary>
    public static void WriteFor(string discDir, string name)
    {
        byte[] data = File.ReadAllBytes(Path.Combine(discDir, name));
        var meta = Rs.Protect(name, data, PercentFor(data.Length), out byte[] parity);
        string dir = Path.Combine(discDir, FolderName);
        Directory.CreateDirectory(dir);
        File.WriteAllBytes(Path.Combine(dir, name + ".par"), parity);
        JsonStore.WriteObject(Path.Combine(dir, name + ".repair.json"), meta);
    }

    /// <summary>The file as it was written, if its repair data is there and enough of both is readable; else null.</summary>
    public static byte[]? Read(string discDir, string name, bool noCache = false)
    {
        string dir = Path.Combine(discDir, FolderName);
        if (!File.Exists(Path.Combine(dir, name + ".repair.json"))) return null;
        try
        {
            var r = CatalogCommand.Load(discDir, name, noCache, repairDir: dir);
            return r.Status == RsStatus.Unrecoverable ? null : r.Data;
        }
        catch (Exception ex) when (ex is UserException or IOException or UnauthorizedAccessException) { return null; }
    }
}
