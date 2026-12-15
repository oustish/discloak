namespace Discloak;

/// <summary>
/// 'restore --salvage': what can still be read of a copy that does not come back intact. The stored bytes are read in the
/// pieces that are encrypted on their own (1 MiB), so one bad spot costs only its own; what one damaged copy lacks is
/// taken from the others that are mounted. The rest is left as zeros, and where that is, is written next to the file.
/// </summary>
public static class Salvage
{
    public const string Suffix = ".damaged", ReportSuffix = ".damaged.txt";
    const string ReportHash = "SHA-256 of the intact file: ";
    static readonly Regex ReportLine = new(@"^\s*bytes (\d+)-(\d+)", RegexOptions.CultureInvariant | RegexOptions.Multiline);

    /// <summary>A stretch of a file that could not be read: [From, To).</summary>
    public readonly record struct Hole(long From, long To);

    /// <summary>
    /// Intact: the file's content is complete and right after all. Otherwise Holes (none: every byte was read, but the content is
    /// not the file's). Earlier: with what an earlier run had kept.
    /// </summary>
    public sealed record Result(bool Intact, List<Hole> Holes, int Copies, bool Earlier = false);

    /// <summary>
    /// What an earlier run kept of this same content next to `path`: where bytes are missing in path.damaged; null if there is
    /// none (or it is of another version, or its report does not fit it).
    /// </summary>
    public static List<Hole>? Earlier(string path, string sha256, long length)
    {
        string kept = path + Suffix, report = path + ReportSuffix;
        if (!File.Exists(kept) || new FileInfo(kept).Length != length || !IsReportOf(report, sha256)) return null;
        var holes = ReadReport(report).OrderBy(h => h.From).ToList();
        long end = 0;
        foreach (var h in holes)
        {
            if (h.From < end || h.To <= h.From || h.To > length) return null;
            end = h.To;
        }
        return holes;
    }

    static bool IsReportOf(string report, string sha256) =>
        File.Exists(report) && File.ReadAllText(report).Contains(ReportHash + sha256, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Keeps what was found (in `file`) as path.damaged, with its report. What an earlier run kept there is never made worse:
    /// the new bytes only fill its holes. If that completes the content, the result is Intact: it is in `file`, and nothing
    /// damaged is left. Otherwise `file` is gone and the result's Holes are those of path.damaged.
    /// </summary>
    public static Result Settle(string path, string file, Result found, string name, string sha256, long length, CancellationToken ct)
    {
        if (found.Intact) return found;
        string kept = path + Suffix;
        var before = Earlier(path, sha256, length);
        if (before == null || found.Holes.Count == 0)
        {
            File.Move(file, kept, overwrite: true);
            WriteReport(path + ReportSuffix, name, sha256, found.Holes);
            return found;
        }
        var left = before.Count == 0 ? before : Improve(path, before, file, 0, length, found.Holes, name, sha256, ct);
        File.Delete(file);
        if (before.Count == 0 || !IsComplete(path, left, sha256, ct)) return new Result(false, left, found.Copies, Earlier: true);
        File.Move(kept, file, overwrite: true);
        File.Delete(path + ReportSuffix);
        return new Result(true, [], found.Copies, Earlier: true);
    }

    /// <summary>
    /// Writes into path.damaged (which lacks `holes`) what `file` has of them: file holds the bytes from `offset` on, `length` of
    /// them, but for fileHoles. Nothing else in path.damaged changes; its report is written anew. Returns what is still missing.
    /// </summary>
    public static List<Hole> Improve(string path, List<Hole> holes, string file, long offset, long length, List<Hole> fileHoles, string name, string sha256, CancellationToken ct)
    {
        var left = new List<Hole>();
        var buffer = new byte[1 << 20];
        using (var input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read))
        using (var output = new FileStream(path + Suffix, FileMode.Open, FileAccess.Write, FileShare.None))
        {
            foreach (var hole in holes)
            {
                long at = hole.From;
                // the stretches that file does not have, then everything after it
                foreach (var gap in fileHoles.Select(h => new Hole(h.From + offset, h.To + offset)).Prepend(new Hole(long.MinValue, offset)).Append(new Hole(offset + length, long.MaxValue)))
                {
                    long from = Math.Max(at, gap.From), to = Math.Min(hole.To, gap.To);
                    Copy(at, Math.Min(from, hole.To));
                    if (to > from) left.Add(new Hole(from, to));
                    at = Math.Max(at, to);
                    if (at >= hole.To) break;
                }
            }
            output.Flush(flushToDisk: true);

            void Copy(long from, long to)
            {
                if (to <= from) return;
                input.Position = from - offset;
                output.Position = from;
                for (long pos = from; pos < to;)
                {
                    ct.ThrowIfCancellationRequested();
                    int n = (int)Math.Min(buffer.Length, to - pos);
                    input.ReadExactly(buffer, 0, n);
                    output.Write(buffer, 0, n);
                    pos += n;
                }
            }
        }
        if (!left.SequenceEqual(holes)) WriteReport(path + ReportSuffix, name, sha256, left);   // after the bytes: cut off here, it lists too much, never too little
        return left;
    }

    /// <summary>path.damaged lacks nothing any more, and its content is what it should be.</summary>
    public static bool IsComplete(string path, List<Hole> holes, string sha256, CancellationToken ct) =>
        holes.Count == 0 && Hashing.SameHash(Hashing.HashFile(path + Suffix, ct), sha256);

    /// <summary>The file was restored after all: what earlier runs kept of this same content next to it goes.</summary>
    public static void Forget(string path, string sha256)
    {
        if (!IsReportOf(path + ReportSuffix, sha256)) return;
        File.Delete(path + Suffix);
        File.Delete(path + ReportSuffix);
    }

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
        text.AppendLine(ReportHash + sha256);
        File.WriteAllText(path + ".tmp", text.ToString());
        File.Move(path + ".tmp", path, overwrite: true);
    }

    public static List<Hole> ReadReport(string path) =>
        ReportLine.Matches(File.ReadAllText(path)).Select(m => new Hole(long.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture), long.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture) + 1)).ToList();
}
