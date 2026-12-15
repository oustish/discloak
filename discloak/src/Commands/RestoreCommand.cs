namespace Discloak;

public sealed class RestoreCommand : ICommand
{
    public string Name => "restore";
    public string Group => CommandGroup.Recovery;
    public string Summary => "Copy files back from mounted discs into a folder";
    public string Usage => "restore <destDir> <text|hashPrefix|*> --mount F:\\;G:\\ [--disc label] [--source alias] [--flat] [--overwrite] [--salvage]";
    public bool ReadOnlyFor(Options opt) => true;
    public bool Interruptible => true;
    public string Details => """
        Finds the files in the catalog, tells you which discs it needs, and copies them from the discs you mounted. Discs are
        recognised by their disc.json (or --disc for a single mount). Layout: <destDir>/<alias>/<path>, or --flat.

        How it reads:
          - only the parts of the packs a file needs are read and decrypted; every file is checked against its hash
          - a damaged spot costs only the files with data there: a file with a copy on another mounted disc is taken from
            there, the others are listed as FAILED, and the rest is restored
          - a read that fails is tried again from the disc itself (RE-READ when it then comes right); a copy that 'verify'
            found damaged is tried last

        --salvage: a file of which no intact copy is on the mounted discs is kept as far as it can be read, instead of not at all:
          - two damaged copies with different bad spots give the whole file back
          - otherwise it is written as <name>.damaged, with zeros where nothing could be read, and <name>.damaged.txt lists
            those places. A compressed file can only be unpacked up to the first of them
          - a split file is joined from the parts as they are
          - run again (another copy, another drive), it only fills the gaps of the .damaged file that is there
          Exit code 3 all the same. Without the option such a file is only reported.

        Progress: every file is printed when it is done, with the progress by bytes still to read, speed and time left; a
        status line shows how far a large file is (not written when the output is redirected).
        Ctrl+C stops after the file being copied (that one is removed; verified parts of split files are kept) and lists what
        is left; running the same command again continues (restored files show as EXISTS).
        """;

    /// <summary>Copies files back from mounted discs. Layout under destDir: source alias/relative path (or --flat).</summary>
    public int Run(Ctx c)
    {
        if (c.Args.Count != 2) throw new UserException("Usage: " + Usage);
        string dest = Path.GetFullPath(c.Args[0]);
        string query = c.Args[1];
        string destPrefix = dest.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        bool flat = c.Opt.Has("flat"), overwrite = c.Opt.Has("overwrite");

        // which disc is mounted where (identified by disc.json written at stage time)
        var mounts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var mp in (c.Opt.Get("mount") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var discInfo = DiscFiles.ReadInfo(mp);
            string? lbl = discInfo?.Label ?? c.Opt.Get("disc");
            if (lbl == null) { Console.WriteLine($"Ignoring {mp}: no disc.json there (for a single mount you can pass --disc <label>)."); continue; }
            if (discInfo?.KeyId != null && !c.Keys.Contains(discInfo.KeyId))
            {
                Console.WriteLine($"Ignoring {mp}: {lbl} is encrypted with another key. " + DiscFiles.OtherCatalogHint(mp));
                continue;
            }
            if (discInfo?.Unreadable() is { } why) { Console.WriteLine($"Ignoring {mp}: {why}."); continue; }
            mounts[lbl] = mp;
        }

        var dead = c.Arc.DeadDiscs();
        string? sourceFilter = c.Opt.Get("source");
        var wanted = c.Cat.Files.Where(f => Archive.Matches(f, query))
            .Where(f => sourceFilter == null || f.RootName.Equals(sourceFilter, StringComparison.OrdinalIgnoreCase))
            .OrderBy(f => f.RootName, StringComparer.Ordinal).ThenBy(f => f.RelPath, StringComparer.Ordinal)
            .ToList();
        if (wanted.Count == 0) { Console.WriteLine("No file in the catalog matches."); return 1; }

        // pick the copy to restore (live discs only): the current version first, then the newest other version.
        // A split copy needs every one of its parts.
        // A file with several copies ('copies') is on several discs: each piece comes from a mounted one if it can.
        var jobs = new List<(FileRecord File, List<BackupRef> Copy)>();
        var noCopy = new List<FileRecord>();
        List<BackupRef>? Choose(List<BackupRef> live, string version) =>
            Archive.CompleteCopy(live, version)?.Select(piece => Candidates(live, piece).First()).ToList();
        IEnumerable<BackupRef> Candidates(List<BackupRef> live, BackupRef piece)
        {
            var same = live.Where(b => Hashing.SameHash(b.Sha256, piece.Sha256) && b.Part == piece.Part && b.Parts == piece.Parts &&
                                       (!b.IsPart || SplitLayout.PartSizeOf(b) == SplitLayout.PartSizeOf(piece))).ToList();
            // a part stored from another version of the file reads back fine and is still the wrong one: only if there is no other
            if (same.Any(b => !b.IsOtherVersion)) same.RemoveAll(b => b.IsOtherVersion);
            return same.OrderByDescending(b => mounts.ContainsKey(b.Disc)).ThenBy(b => b.IsDamaged)   // a copy verify found damaged: last
                .ThenByDescending(b => b.BackedUpUtc != null).ThenBy(b => b.Alias);
        }
        foreach (var f in wanted)
        {
            var live = f.Backups.Where(x => !dead.Contains(x.Disc)).ToList();
            var best = live.AsEnumerable().Reverse().Select(b => b.Sha256).Prepend(f.Sha256)
                .Where(v => v.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase)
                .Select(v => Choose(live, v)).FirstOrDefault(set => set != null);
            if (best != null) jobs.Add((f, best));
            else if (!(f.Ignored && f.Backups.Count == 0)) noCopy.Add(f);   // ignored and never backed up: nothing was lost
        }

        bool salvage = c.Opt.Has("salvage");
        int done = 0, failed = 0, skipped = 0, waiting = 0, damaged = 0;
        var needDiscs = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var readers = new Dictionary<string, PackReader>(StringComparer.OrdinalIgnoreCase);

        // progress by the bytes to read from the mounted discs; a file that is not read (it exists, its disc is not
        // mounted) is taken out of the total, so speed and time left stay true
        long ToRead(List<BackupRef> copy) => copy.Where(p => mounts.ContainsKey(p.Disc)).Sum(p => p.Length);
        var meter = new ProgressMeter(jobs.Sum(j => ToRead(j.Copy)));
        if (jobs.Count > 0)
            Console.WriteLine($"Restoring {jobs.Count:N0} file(s) into {dest}: {SizeText.Bytes(meter.Total)} bytes to read from " +
                              (mounts.Count == 0 ? "the discs (none mounted)" : string.Join(", ", mounts.Select(m => $"{m.Key} ({m.Value})"))));
        int handled = 0;
        long jobRead = 0;   // bytes of the file in hand read so far (earlier parts of a split file)
        string Head() => $"  [{StatusLine.Count(handled, jobs.Count)}  {meter.Rate()}]";

        PackReader ReaderOf(BackupRef copy)
        {
            if (!readers.TryGetValue(copy.Disc, out var reader)) readers[copy.Disc] = reader = new PackReader(mounts[copy.Disc], c.Keys)
                { Reread = note => meter.WriteLine($"RE-READ  {copy.Disc}: {note}"), RememberBadPacks = salvage };
            return reader;
        }

        // --salvage: what the mounted copies still give, into dst (null: nothing, or no --salvage)
        Salvage.Result? Keep(IEnumerable<BackupRef> options, string dst, string expected, string what)
        {
            var copies = options.Where(o => mounts.ContainsKey(o.Disc)).DistinctBy(o => (o.Disc, o.At)).ToList();
            if (!salvage || copies.Count == 0) return null;
            return Salvage.Read(copies, ReaderOf, dst, expected, Interrupt.Token,
                read => meter.Show(StatusLine.Count(handled, jobs.Count), $"{what}: reading what is left of it", jobRead));
        }

        // the stored copy, read from its disc's packs into dst; returns the plaintext hash (InvalidDataException: damaged)
        string Fetch(BackupRef copy, string dst, string what)
        {
            var reader = ReaderOf(copy);
            using var output = new FileStream(dst, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 20);
            using var stored = reader.Open(copy.At, copy.StoredSize);
            return StoredForm.Read(stored, copy.Compression, copy.Codec, output, Interrupt.Token,
                read => meter.Show(StatusLine.Count(handled, jobs.Count), $"{what} ({StatusLine.Percent(read, copy.Length)}) from {copy.Disc}", jobRead + read));
        }

        // the first mounted copy among `options` that comes back intact, into dst; null = none (each failure is printed)
        BackupRef? FetchAny(IEnumerable<BackupRef> options, string dst, string expected, string what)
        {
            foreach (var copy in options.Where(o => mounts.ContainsKey(o.Disc)).DistinctBy(o => (o.Disc, o.At)))
            {
                if (File.Exists(dst)) File.Delete(dst);
                try
                {
                    if (Hashing.SameHash(Fetch(copy, dst, what), expected)) return copy;
                    meter.WriteLine($"CORRUPT  {what} on {copy.Disc} (hash mismatch)");
                }
                catch (InvalidDataException ex) { meter.WriteLine($"DAMAGED  {what} on {copy.Disc}: {ex.Message}"); }
                catch (IOException ex) { meter.WriteLine($"FAILED   {what} on {copy.Disc}: {ex.Message}"); }
                if (File.Exists(dst)) File.Delete(dst);
            }
            return null;
        }

        try
        {
            foreach (var (f, copy) in jobs.OrderBy(j => j.Copy[0].Disc, StringComparer.Ordinal).ThenBy(j => j.Copy[0].At))
            {
                if (Interrupt.Requested) break;
                handled++;
                long toRead = ToRead(copy);
                jobRead = 0;
                var live = f.Backups.Where(x => !dead.Contains(x.Disc)).ToList();
                string rel = flat ? Path.GetFileName(f.RelPath) : f.RootName + "/" + f.RelPath;
                string target = Path.GetFullPath(Path.Combine(dest, rel));
                if (!target.StartsWith(destPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    meter.Total -= toRead;
                    meter.WriteLine($"{Head()} SKIPPED (path escapes destination)  {rel}");
                    failed++;
                    continue;
                }
                if (File.Exists(target) && !overwrite)
                {
                    meter.Total -= toRead;
                    meter.WriteLine($"{Head()} EXISTS   {rel}  (use --overwrite)");
                    skipped++;
                    continue;
                }
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                // the file's bytes count as read once it is done with, however it ended
                void Finished(string text)
                {
                    meter.Done += toRead;
                    toRead = 0;
                    meter.WriteLine($"{Head()} {text}");
                }

                // a file that is not intact, kept under a name that says so, with the list of what is missing (Salvage.Settle)
                void KeptDamaged(List<Salvage.Hole> holes)
                {
                    string name = Path.GetFileName(target);
                    damaged++;
                    failed++;
                    Finished($"DAMAGED  {rel}: kept as {name}{Salvage.Suffix}, " + (holes.Count == 0 ? "its content is not what it should be"
                             : $"{SizeText.Bytes(holes.Sum(h => h.To - h.From))} bytes of it could not be read (see {name}{Salvage.ReportSuffix})"));
                }
                void Restored(string file, string sha, string how)
                {
                    if (Hashing.SameHash(sha, f.Sha256)) File.SetLastWriteTimeUtc(file, f.ModifiedUtc);
                    File.Move(file, target, overwrite: true);
                    Salvage.Forget(target, sha);
                    done++;
                    Finished($"restored {rel}{how}");
                }

                string? inProgress = null;   // half-written file to remove if something throws
                try
                {
                    if (!copy[0].IsPart)
                    {
                        var whole = copy[0];
                        if (!mounts.ContainsKey(whole.Disc)) { needDiscs[whole.Disc] = needDiscs.GetValueOrDefault(whole.Disc) + 1; continue; }

                        inProgress = target + ".part";
                        string how = "";
                        if (FetchAny(Candidates(live, whole).Prepend(whole), inProgress, whole.Sha256, rel) == null)
                        {
                            var kept = Keep(Candidates(live, whole).Prepend(whole), inProgress, whole.Sha256, rel);
                            if (kept != null) kept = Salvage.Settle(target, inProgress, kept, rel, whole.Sha256, whole.Length, Interrupt.Token);
                            if (kept is not { Intact: true })
                            {
                                inProgress = null;
                                if (kept != null) { KeptDamaged(kept.Holes); continue; }
                                failed++;
                                Finished($"FAILED   {rel}: no intact copy on the mounted discs" + (!salvage ? "  (--salvage keeps what can be read)"
                                    : ", and nothing of it can be read" + (Salvage.Earlier(target, whole.Sha256, whole.Length) != null ? $" (what an earlier run kept as *{Salvage.Suffix} stays)" : "")));
                                continue;
                            }
                            how = kept.Earlier ? $"  (what an earlier run had kept as *{Salvage.Suffix} is complete now)"
                                               : $"  (put together from what is intact in {kept.Copies} damaged copies)";
                        }
                        Restored(inProgress, whole.Sha256, how);
                        inProgress = null;
                        continue;
                    }

                    // split file, joined with damaged parts by an earlier run: only the parts something is missing of are read again
                    if (salvage && Salvage.Earlier(target, copy[0].Sha256, copy.Sum(p => p.Length)) is { Count: > 0 } missing)
                    {
                        string joined = copy[0].Sha256;
                        foreach (var p in copy)
                        {
                            bool mounted = mounts.ContainsKey(p.Disc);
                            if (!missing.Any(h => h.From < p.Offset + p.Length && h.To > p.Offset))
                            {
                                if (mounted) { meter.Total -= p.Length; toRead -= p.Length; }
                                continue;
                            }
                            if (!mounted) { needDiscs[p.Disc] = needDiscs.GetValueOrDefault(p.Disc) + 1; continue; }
                            inProgress = target + ".part";
                            string what = $"{rel} part {p.Part}/{p.Parts}";
                            var fresh = FetchAny(Candidates(live, p).Prepend(p), inProgress, p.ContentSha256, what) != null ? new Salvage.Result(true, [], 1)
                                        : Keep(Candidates(live, p).Prepend(p), inProgress, p.ContentSha256, what);
                            jobRead += p.Length;
                            if (fresh != null && (fresh.Intact || fresh.Holes.Count > 0))   // every byte read and still not the part: nothing to take
                                missing = Salvage.Improve(target, missing, inProgress, p.Offset, p.Length, fresh.Holes, rel, joined, Interrupt.Token);
                            File.Delete(inProgress);
                            inProgress = null;
                        }
                        if (Salvage.IsComplete(target, missing, joined, Interrupt.Token))
                            Restored(target + Salvage.Suffix, joined, $"  (what an earlier run had kept as *{Salvage.Suffix} is complete now)");
                        else KeptDamaged(missing);
                        continue;
                    }

                    // split file: the parts usually sit on different discs that are mounted one after another, so each
                    // verified part waits next to the target as <target>.discloak-part.NNN until the last one is there
                    var held = copy.Select(p => target + ".discloak-part" + SplitLayout.Suffix(p.Part, p.Parts)).ToList();
                    bool bad = false;
                    for (int i = 0; i < copy.Count; i++)
                    {
                        var p = copy[i];
                        if (File.Exists(held[i]))   // fetched in an earlier run (kept only after its hash matched)
                        {
                            if (mounts.ContainsKey(p.Disc)) { meter.Total -= p.Length; toRead -= p.Length; }   // not read again
                            continue;
                        }
                        bool keptBefore = salvage && File.Exists(held[i] + Salvage.Suffix);   // a damaged part of an earlier run
                        if (!mounts.ContainsKey(p.Disc) && keptBefore) continue;
                        if (!mounts.ContainsKey(p.Disc)) { needDiscs[p.Disc] = needDiscs.GetValueOrDefault(p.Disc) + 1; continue; }

                        inProgress = held[i] + ".tmp";
                        string partName = $"{rel} part {p.Part}/{p.Parts}";
                        bool got = FetchAny(Candidates(live, p).Prepend(p), inProgress, p.ContentSha256, partName) != null;
                        if (!got && Keep(Candidates(live, p).Prepend(p), inProgress, p.ContentSha256, partName) is { } kept)
                            got = Salvage.Settle(held[i], inProgress, kept, partName, p.ContentSha256, p.Length, Interrupt.Token).Intact;
                        jobRead += p.Length;
                        if (!got) { bad = true; continue; }
                        File.Move(inProgress, held[i]);
                        foreach (string old in new[] { held[i] + Salvage.Suffix, held[i] + Salvage.ReportSuffix }) File.Delete(old);   // of an earlier run
                        inProgress = null;
                    }

                    var sources = held.Select(h => !File.Exists(h) && salvage && File.Exists(h + Salvage.Suffix) ? h + Salvage.Suffix : h).ToList();
                    int have = sources.Count(File.Exists);
                    if (have < copy.Count)
                    {
                        Finished($"PARTIAL  {rel}: {have} of {copy.Count} parts restored so far (kept next to it; run again with the other discs)");
                        if (bad) failed++; else waiting++;
                        continue;
                    }

                    // all parts there: join them and check the whole file
                    inProgress = target + ".part";
                    if (File.Exists(inProgress)) File.Delete(inProgress);
                    string joinedHash;
                    using (var output = new FileStream(inProgress, FileMode.CreateNew, FileAccess.Write))
                    using (var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
                    {
                        var buf = new byte[1 << 20];
                        foreach (string h in sources)
                        {
                            using var input = File.OpenRead(h);
                            int n;
                            while ((n = input.Read(buf, 0, buf.Length)) > 0)
                            {
                                Interrupt.Token.ThrowIfCancellationRequested();
                                hash.AppendData(buf, 0, n);
                                output.Write(buf, 0, n);
                            }
                        }
                        joinedHash = Convert.ToHexString(hash.GetHashAndReset());
                    }
                    if (sources.Any(h => h.EndsWith(Salvage.Suffix, StringComparison.Ordinal)))   // some parts are damaged: so is the whole
                    {
                        var holes = sources.Select((h, i) => (File: h, Part: copy[i])).Where(x => x.File.EndsWith(Salvage.Suffix, StringComparison.Ordinal))
                            .SelectMany(x => Salvage.ReadReport(x.File + ".txt").Select(o => new Salvage.Hole(o.From + x.Part.Offset, o.To + x.Part.Offset))).ToList();
                        File.Move(inProgress, target + Salvage.Suffix, overwrite: true);
                        Salvage.WriteReport(target + Salvage.ReportSuffix, rel, copy[0].Sha256, holes);
                        inProgress = null;
                        foreach (string h in sources) File.Delete(h);
                        foreach (string h in held) File.Delete(h + Salvage.ReportSuffix);
                        KeptDamaged(holes);
                        continue;
                    }
                    if (!Hashing.SameHash(joinedHash, copy[0].Sha256))
                    {
                        File.Delete(inProgress);
                        Finished($"CORRUPT  {rel}: every part is intact, but joined they do not match the file's hash " +
                                 "(the source changed while it was being staged?). The parts are kept next to it; delete them before trying other copies.");
                        failed++;
                        continue;
                    }
                    Restored(inProgress, copy[0].Sha256, $"  (joined {copy.Count} parts)");
                    inProgress = null;
                    foreach (string h in held) File.Delete(h);
                }
                catch (OperationCanceledException)
                {
                    if (inProgress != null && File.Exists(inProgress)) File.Delete(inProgress);
                    meter.Total -= toRead;
                    meter.WriteLine($"{Head()} STOPPED  {rel}  (Ctrl+C, not restored)");
                    handled--;
                    break;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
                {
                    Finished($"FAILED   {rel}: {ex.Message}");
                    if (inProgress != null && File.Exists(inProgress)) File.Delete(inProgress);
                    failed++;
                }
            }
        }
        finally
        {
            meter.Clear();
            foreach (var r in readers.Values) r.Dispose();
        }

        Console.WriteLine($"\n{done:N0} restored, {skipped:N0} skipped (already exist), {failed:N0} failed" +
                          (damaged > 0 ? $" ({damaged:N0} of them kept as *{Salvage.Suffix})" : "") +
                          (waiting > 0 ? $", {waiting:N0} waiting for more parts." : "."));
        if (Interrupt.Requested)
        {
            Console.WriteLine($"Stopped by Ctrl+C: {jobs.Count - handled:N0} file(s) were not looked at. Run the same command again to continue " +
                              "(files already restored show as EXISTS).");
            return Interrupt.ExitCode;
        }
        if (needDiscs.Count > 0)
        {
            Console.WriteLine("Insert / mount these discs and run the same command again with --mount:");
            foreach (var kv in needDiscs)
                Console.WriteLine($"  {kv.Key}  ({kv.Value:N0} file(s))");
            if (jobs.Any(j => j.File.Backups.Where(b => !dead.Contains(b.Disc)).Select(b => b.Disc).Distinct().Count() > j.Copy.Count))
                Console.WriteLine("Some of these files have copies on other discs too ('find' lists them); any disc with a copy will do.");
        }
        if (failed > 0 && jobs.Any(j => j.File.Backups.Any(b => !dead.Contains(b.Disc) && !mounts.ContainsKey(b.Disc))))
            Console.WriteLine("Files that failed may have copies on discs that are not mounted ('find' lists them).");
        if (noCopy.Count > 0)
        {
            Console.WriteLine($"\n{noCopy.Count:N0} file(s) have no surviving copy on any disc:");
            foreach (var f in noCopy.Take(50)) Console.WriteLine($"  {f.RootName}/{f.RelPath}");
        }
        return failed > 0 ? 3 : needDiscs.Count > 0 || noCopy.Count > 0 || waiting > 0 ? 2 : 0;
    }
}
