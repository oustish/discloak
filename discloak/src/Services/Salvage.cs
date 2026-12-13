namespace Discloak;

/// <summary>
/// 'restore --salvage': what can still be read of a copy that does not come back intact. The stored bytes are read in the
/// pieces that are encrypted on their own (1 MiB), so one bad spot costs only its own; what one damaged copy lacks is
/// taken from the others that are mounted. The rest is left as zeros, and where that is, is written next to the file.
/// </summary>
public static class Salvage
{
    public const string Suffix = ".damaged", ReportSuffix = ".damaged.txt";
    static readonly Regex ReportLine = new(@"^\s*bytes (\d+)-(\d+)", RegexOptions.CultureInvariant | RegexOptions.Multiline);

    /// <summary>A stretch of a file that could not be read: [From, To).</summary>
    public readonly record struct Hole(long From, long To);

    /// <summary>Intact: the file's content is complete and right after all. Otherwise Holes (none: every byte was read, but the content is not the file's).</summary>
    public sealed record Result(bool Intact, List<Hole> Holes, int Copies);

    /// <summary>
    /// Writes into dst what the copies (all of the same content, all mounted) still give; null if that is nothing.
    /// expected = SHA-256 of the content. read: called with the stored bytes gone through so far.
    /// </summary>
    public static Result? Read(IReadOnlyList<BackupRef> copies, Func<BackupRef, PackReader> readerOf, string dst, string expected, CancellationToken ct, Action<long> read)
    {
        var first = copies[0];
        if (first.Compression > 0 && Compression.Unreadable(first.Codec) != null) return null;
        // copies stored the same way have the same stored bytes, wherever on their disc they lie
        var alike = copies.Where(c => c.StoredSize == first.StoredSize && c.Compression == first.Compression && c.Length == first.Length).ToList();
        string raw = first.Compression > 0 ? dst + ".stored" : dst;
        try
        {
            var holes = first.StoredSize > 0 ? new List<Hole> { new(0, first.StoredSize) } : [];
            int used = 0;
            using (var output = new FileStream(raw, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20))
            {
                output.SetLength(first.StoredSize);
                foreach (var copy in alike)
                {
                    if (holes.Count == 0) break;
                    var left = Fill(copy, readerOf(copy), output, holes, ct, read);
                    if (!left.SequenceEqual(holes)) used++;
                    holes = left;
                }
            }
            if (holes.Count == 1 && holes[0] == new Hole(0, first.StoredSize)) { File.Delete(raw); return null; }
            if (first.Compression > 0)
            {
                long plain = Unpack(raw, holes.Count == 0 ? first.StoredSize : holes[0].From, dst, first.Length, ct);
                File.Delete(raw);
                if (plain == 0) { File.Delete(dst); return null; }
                holes = plain < first.Length ? [new(plain, first.Length)] : [];
            }
            bool intact = holes.Count == 0 && Hashing.SameHash(Hashing.HashFile(dst, ct), expected);
            return new Result(intact, holes, used);
        }
        catch
        {
            foreach (string path in new[] { raw, dst }) if (File.Exists(path)) File.Delete(path);
            throw;
        }
    }

    /// <summary>Writes what `copy` has of the holes into output; returns what is still missing.</summary>
    static List<Hole> Fill(BackupRef copy, PackReader reader, FileStream output, List<Hole> holes, CancellationToken ct, Action<long> read)
    {
        var left = new List<Hole>();
        var buffer = new byte[DiscFormat.ChunkSize];
        foreach (var hole in holes)
            for (long pos = hole.From; pos < hole.To;)
            {
                ct.ThrowIfCancellationRequested();
                int n = (int)Math.Min(hole.To - pos, DiscFormat.ChunkSize - (copy.At + pos) % DiscFormat.ChunkSize);   // to the end of the encrypted chunk
                try
                {
                    using (var stored = reader.Open(copy.At + pos, n)) stored.ReadExactly(buffer, 0, n);
                    output.Position = pos;
                    output.Write(buffer, 0, n);
                }
                catch (InvalidDataException)
                {
                    if (left.Count > 0 && left[^1].To == pos) left[^1] = new Hole(left[^1].From, pos + n);
                    else left.Add(new Hole(pos, pos + n));
                }
                pos += n;
                read(pos);
            }
        return left;
    }

    /// <summary>Unpacks the first `good` stored bytes (zstd frames, the last of them perhaps cut off); the rest of dst are zeros. Returns the bytes unpacked.</summary>
    static long Unpack(string raw, long good, string dst, long length, CancellationToken ct)
    {
        using (var cut = new FileStream(raw, FileMode.Open, FileAccess.Write)) cut.SetLength(good);
        using var output = new FileStream(dst, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20);
        using var input = new FileStream(raw, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20);
        try { if (good > 0) StoredForm.Read(input, level: 1, codec: null, output, ct); }
        catch (InvalidDataException) { }   // the frame the damage cuts off
        long plain = Math.Min(output.Position, length);
        output.SetLength(length);
        return plain;
    }

    /// <summary>The note next to a damaged file. ReadReport reads the stretches back.</summary>
    public static void WriteReport(string path, string name, string sha256, IReadOnlyList<Hole> holes)
    {
        var text = new StringBuilder();
        text.AppendLine($"{name}: restored by 'discloak restore --salvage' on {DateTime.Now:yyyy-MM-dd HH:mm}, NOT intact.");
        text.AppendLine(holes.Count == 0
            ? "Every byte could be read, but the content is not what the catalog has for this file."
            : $"These {holes.Sum(h => h.To - h.From):N0} bytes could not be read; they are zeros in the file:");
        foreach (var h in holes) text.AppendLine($"  bytes {h.From}-{h.To - 1}");
        text.AppendLine($"SHA-256 of the intact file: {sha256}");
        File.WriteAllText(path, text.ToString());
    }

    public static List<Hole> ReadReport(string path) =>
        ReportLine.Matches(File.ReadAllText(path)).Select(m => new Hole(long.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture), long.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture) + 1)).ToList();
}
