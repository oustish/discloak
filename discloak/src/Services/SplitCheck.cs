namespace Discloak;

/// <summary>
/// The hashes of a split file's parts, taken while the whole file is read: only a read of the whole file shows that it is
/// still the content 'scan' hashed, and so what each part of that content has to be.
/// </summary>
public sealed class PartHasher(long partSize) : IDisposable
{
    readonly IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    readonly List<string> parts = new();
    long inPart;

    public long PartSize { get; } = partSize;

    public void Append(ReadOnlySpan<byte> bytes)
    {
        while (bytes.Length > 0)
        {
            int n = (int)Math.Min(bytes.Length, PartSize - inPart);
            hash.AppendData(bytes[..n]);
            bytes = bytes[n..];
            inPart += n;
            if (inPart == PartSize) EndPart();
        }
    }

    /// <summary>The parts' SHA-256, in order, once the whole file was appended.</summary>
    public string[] Complete()
    {
        if (inPart > 0) EndPart();
        return parts.ToArray();
    }

    void EndPart()
    {
        parts.Add(Convert.ToHexString(hash.GetHashAndReset()));
        inPart = 0;
    }

    public void Dispose() => hash.Dispose();
}

/// <summary>
/// Split files: their parts are stored one by one, often in different runs, and each is intact on its own even if the file
/// was changed in between by a program that keeps its time (a VeraCrypt container). Such parts never make the file again.
/// </summary>
public static class SplitCheck
{
    /// <summary>The sizes of the parts this file's content is stored in on discs (usually one, or none).</summary>
    public static long[] PartSizes(FileRecord f) =>
        f.Backups.Where(b => b.IsPart && Hashing.SameHash(b.Sha256, f.Sha256)).Select(SplitLayout.PartSizeOf).Distinct().ToArray();

    /// <summary>
    /// Marks the parts on discs that are not what content `sha` has at their place (hashes: what it has, for parts of this
    /// size): they were stored from another version of the file. They no longer count, so those parts are pending again.
    /// Returns them, one per disc and place.
    /// </summary>
    public static List<BackupRef> MarkOtherVersions(Catalog cat, string sha, long partSize, string[] hashes)
    {
        var found = new Dictionary<(string, Place), BackupRef>();
        foreach (var b in cat.Files.SelectMany(f => f.Backups))
        {
            if (!b.IsPart || b.PartSha256 == null || b.IsOtherVersion || !Hashing.SameHash(b.Sha256, sha) || SplitLayout.PartSizeOf(b) != partSize) continue;
            if (b.Part <= hashes.Length && Hashing.SameHash(b.PartSha256, hashes[b.Part - 1])) continue;
            b.MarkOtherVersion();
            found.TryAdd((b.Disc, b.Place), b);
        }
        return found.Values.OrderBy(b => b.Part).ThenBy(b => b.Disc, StringComparer.Ordinal).ToList();
    }
}
