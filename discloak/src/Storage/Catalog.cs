namespace Discloak;

public enum IntegrityState
{
    Fresh,    // nothing there yet
    Ok,       // every catalog file matches the recorded hash, and the record its HMAC
    Broken    // a file is missing, damaged, altered, from another save or another key, or unlisted
}

public sealed class IntegrityReport
{
    public IntegrityState State { get; set; } = IntegrityState.Fresh;
    public List<string> Problems { get; } = new();
    public DateTime? RecordedUtc { get; set; }
}

/// <summary>catalog.hash.json: SHA-256 of each stored (encrypted) catalog file, and an HMAC over all of it.</summary>
public sealed class IntegrityManifest
{
    public DateTime CreatedUtc { get; set; }
    public string? KeyId { get; set; }
    public long Generation { get; set; }                                  // save counter
    public Dictionary<string, string> Files { get; set; } = new();       // stored file name -> SHA-256
    public string? Mac { get; set; }                                      // HMAC-SHA256 (key from the master key)
    public bool? Unverified { get; set; }                                 // a plaintext snapshot that was already damaged when it was encrypted

    public string ComputeMac(MasterKey key)
    {
        // "bdxl-catalog-integrity-1": a label from before the program was renamed to Discloak (0.8.0), kept on purpose. It
        // is part of what the HMAC covers, not a name anyone sees: every catalog's hash list was signed with it, and
        // changing it would make every existing catalog fail its integrity check.
        var text = new StringBuilder($"bdxl-catalog-integrity-1\n{KeyId}\n{Generation}\n{CreatedUtc:O}\n{Unverified == true}\n");
        foreach (var (name, hash) in Files.OrderBy(e => e.Key, StringComparer.Ordinal)) text.Append(name).Append('=').Append(hash).Append('\n');
        byte[] macKey = key.IntegrityKey();
        try { return Convert.ToHexString(HMACSHA256.HashData(macKey, Encoding.UTF8.GetBytes(text.ToString()))); }
        finally { CryptographicOperations.ZeroMemory(macKey); }
    }
}

/// <summary>What a catalog folder holds.</summary>
public enum CatalogKind
{
    None,        // no catalog
    KeyMissing,  // an encrypted catalog's files without its discloak.key: nothing may be created over it
    Plain,       // a catalog from before encryption: to be migrated
    Encrypted
}

/// <summary>
/// The catalog: files, discs, blanks and settings, each stored encrypted with the current master key (BDXLENC2, purpose
/// "catalog"; read with whichever key of the ring wrote it) as &lt;name&gt;.enc in one folder, with discloak.key next to them (see ENCRYPTION.md).
///  - integrity: catalog.hash.json holds a SHA-256 for each stored file and an HMAC over the list; checked on every load;
///  - versioning: before the first change a command makes, the previous state is copied to history/ (once per command).
/// The plaintext never touches a disk.
/// </summary>
public sealed class Catalog
{
    /// <summary>The catalog's parts by their plaintext names (export/import, old plaintext catalogs).</summary>
    public static readonly string[] CoveredFiles = { "files.jsonl", "discs.jsonl", "blanks.jsonl", "settings.json" };
    public const string Suffix = ".enc";
    public static readonly string[] StoredFiles = CoveredFiles.Select(n => n + Suffix).ToArray();   // files.jsonl.enc: before the file list was split
    public const int CompressionLevel = 3;                // zstd, for every stored catalog file (JSON shrinks ~3x)
    static readonly Regex ShardName = new(@"^files\.(\d{3,})\.jsonl\.enc$", RegexOptions.CultureInvariant);

    /// <summary>
    /// files.jsonl.enc held the whole file list before it was split. It now holds only this line, so that an older discloak,
    /// which would see an empty file list (and could save it so), finds it unreadable and refuses to work instead.
    /// </summary>
    const string UnsplitFiles = "files.jsonl" + Suffix;
    // It says "bdxl" on purpose: it is written for the old versions, which were called bdxl before 0.8.0.
    static ReadOnlySpan<byte> TooOldMarker => "bdxl: the file list is in files.NNN.jsonl.enc - this version of bdxl is too old for this catalog."u8;

    /// <summary>A stored catalog file: one of the fixed ones, or a part of the file list (files.NNN.jsonl.enc).</summary>
    public static bool IsStoredName(string name) => StoredFiles.Contains(name, StringComparer.Ordinal) || ShardName.IsMatch(name);

    /// <summary>The stored catalog files in dir (a catalog, a snapshot, a backup), in name order.</summary>
    public static List<string> StoredFilesIn(string dir) =>
        !Directory.Exists(dir) ? new List<string>()
            : Directory.EnumerateFiles(dir).Select(p => Path.GetFileName(p)).Where(IsStoredName).OrderBy(n => n, StringComparer.Ordinal).ToList();
    public const string IntegrityFile = "catalog.hash.json";
    public const string HistoryFolder = "history";

    public string Dir { get; private set; } = "";
    public string CommandName { get; private set; } = "";
    public KeyRing? Keys { get; private set; }   // null only for a catalog that is never saved (tests); saved with Keys.Current
    public List<FileRecord> Files { get; private set; } = new();
    public List<DiscRecord> Discs { get; private set; } = new();
    public List<BlankDisc> Blanks { get; private set; } = new();
    public Settings Settings { get; private set; } = new();
    public IntegrityReport Integrity { get; private set; } = new();

    /// <summary>Records per part of the file list; a part never mixes locations. Tests make it small.</summary>
    public int FilesPerShard { get; set; } = 200_000;

    /// <summary>false: loaded without the file list (Load(files: false)); Files is empty and Save keeps its stored files.</summary>
    public bool FilesLoaded { get; private set; } = true;

    /// <summary>Set when the catalog may not be saved in this run (its mirror is not in step): Save refuses with this.</summary>
    public string? SaveBlockedBy { get; set; }

    bool snapshotDone;
    long generation;
    readonly Dictionary<string, string> plainHashes = new(StringComparer.Ordinal);   // stored name -> SHA-256 of its plaintext, as loaded / last saved

    public static Catalog CreateEmpty(string dir, string commandName, KeyRing? keys = null) => new() { Dir = dir, CommandName = commandName, Keys = keys };

    public static CatalogKind Detect(string dir)
    {
        if (KeyFile.ExistsIn(dir)) return CatalogKind.Encrypted;
        if (CoveredFiles.Any(n => File.Exists(Path.Combine(dir, n)))) return CatalogKind.Plain;
        return StoredFilesIn(dir).Count > 0 || ListHistory(dir).Count > 0 ? CatalogKind.KeyMissing : CatalogKind.None;
    }

    /// <summary>The id of the key the catalog in dir was last saved with, without any key (catalog.hash.json, else the files themselves).</summary>
    public static string? KeyIdIn(string dir)
    {
        foreach (string d in ListHistory(dir).Select(id => Path.Combine(dir, HistoryFolder, id)).Prepend(dir))
        {
            if (TryReadManifest(d)?.KeyId is { } id) return id;
            if (StoredFilesIn(d).Select(n => FileCrypto.KeyIdOf(Path.Combine(d, n))).FirstOrDefault(k => k != null) is { } inFile) return inFile;
        }
        return null;
    }

    static IntegrityManifest? TryReadManifest(string dir)
    {
        try { return JsonStore.ReadObject<IntegrityManifest>(Path.Combine(dir, IntegrityFile)); }
        catch (JsonException) { return null; }
    }

    /// <summary>How often the catalog in dir was saved (0: never, or catalog.hash.json cannot be read).</summary>
    public static long SavesOf(string dir) => TryReadManifest(dir)?.Generation ?? 0;

    /// <summary>The save this catalog was loaded from, or its own last one (see SavesOf).</summary>
    public long Generation => generation;

    /// <summary>
    /// What tells one save of the catalog in dir from every other: the hash of its catalog.hash.json (which lists the hashes
    /// of all its files, and the time); "" if there is none. Not the save counter: a rollback takes that back, and the next
    /// save then has the number of one that is gone.
    /// </summary>
    public static string StampOf(string dir)
    {
        string path = Path.Combine(dir, IntegrityFile);
        return File.Exists(path) ? Hashing.HashFile(path) : "";
    }

    /// <summary>The stamp of the save this catalog was loaded from, or of its own last one (see StampOf).</summary>
    public string Stamp { get; private set; } = "";

    /// <summary>
    /// Loads, verifies and decrypts the catalog. A broken catalog is returned EMPTY with State = Broken (unless
    /// ignoreIntegrity). files = false: the file list (by far the largest part) is not read, for commands that never use
    /// it; Files stays empty and Save leaves its stored files as they are.
    /// </summary>
    public static Catalog Load(string dir, string commandName, KeyRing key, bool ignoreIntegrity = false, bool files = true)
    {
        var cat = new Catalog { Dir = dir, CommandName = commandName, Keys = key, FilesLoaded = files };
        cat.Integrity = CheckIntegrity(dir, key, out var manifest, out string stamp);
        cat.Stamp = stamp;
        cat.generation = manifest?.Generation ?? 0;
        if (cat.Integrity.State == IntegrityState.Broken && !ignoreIntegrity) return cat;

        try
        {
            cat.Files = files ? cat.ReadFileList(dir, key) : new List<FileRecord>();
            cat.Discs = cat.ReadLines<DiscRecord>(dir, "discs.jsonl" + Suffix, key);
            cat.Blanks = cat.ReadLines<BlankDisc>(dir, "blanks.jsonl" + Suffix, key);
            using var settings = cat.ReadPlain(dir, "settings.json" + Suffix, key);
            cat.Settings = settings == null ? new Settings() : JsonStore.ParseObject<Settings>(settings.ToArray(), "settings.json") ?? new Settings();
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException)
        {
            cat.Integrity.State = IntegrityState.Broken;
            cat.Integrity.Problems.Add("Cannot be read: " + ex.Message);
            cat.Files = new List<FileRecord>();
            cat.Discs = new List<DiscRecord>();
            cat.Blanks = new List<BlankDisc>();
            cat.Settings = new Settings();
        }
        return cat;
    }

    /// <summary>
    /// The file list: its parts decrypted and parsed in parallel (each is independent), kept in name order. Lines are
    /// parsed as they are decrypted, so no part is ever held whole in memory.
    /// </summary>
    List<FileRecord> ReadFileList(string dir, KeyRing key)
    {
        var names = StoredFilesIn(dir).Where(n => ShardName.IsMatch(n) || n == UnsplitFiles).ToArray();
        var parts = new List<FileRecord>[names.Length];
        try
        {
            Parallel.For(0, names.Length, i =>
            {
                // files.jsonl.enc: the whole file list of an older catalog, or (since the split) only the marker
                var sink = new JsonLinesSink<FileRecord>(names[i][..^Suffix.Length], names[i] == UnsplitFiles ? TooOldMarker : default);
                string hash;
                using (var input = new FileStream(Path.Combine(dir, names[i]), FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, FileOptions.SequentialScan))
                {
                    try { hash = FileCrypto.Decrypt(input, sink, key, KeyPurpose.Catalog); }
                    catch (InvalidDataException ex) { throw new InvalidDataException($"{names[i]}: {ex.Message}"); }
                }
                lock (plainHashes) plainHashes[names[i]] = hash;
                parts[i] = sink.Complete();
            });
        }
        catch (AggregateException ex) when (ex.InnerExceptions.FirstOrDefault(e => e is JsonException or InvalidDataException) is { } first)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(first).Throw();
        }
        var all = new List<FileRecord>(parts.Sum(p => p.Count));
        foreach (var p in parts) all.AddRange(p);
        ShareStrings(all);
        return all;
    }

    List<T> ReadLines<T>(string dir, string name, KeyRing key)
    {
        using var plain = ReadPlain(dir, name, key);
        return plain == null ? new List<T>() : JsonStore.ParseLines<T>(plain, name[..^Suffix.Length]);
    }

    /// <summary>Decrypts a stored file into memory (null if it does not exist) and remembers the plaintext's hash.</summary>
    MemoryStream? ReadPlain(string dir, string name, KeyRing key)
    {
        string path = Path.Combine(dir, name);
        if (!File.Exists(path)) return null;
        using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, FileOptions.SequentialScan);
        var plain = new MemoryStream();
        try { FileCrypto.Decrypt(input, plain, key, KeyPurpose.Catalog); }
        catch (InvalidDataException ex) { plain.Dispose(); throw new InvalidDataException($"{name}: {ex.Message}"); }
        string hash = Convert.ToHexString(SHA256.HashData(plain.GetBuffer().AsSpan(0, (int)plain.Length)));
        lock (plainHashes) plainHashes[name] = hash;
        plain.Position = 0;
        return plain;
    }

    /// <summary>
    /// Every record of a location repeats its path and alias, every copy its disc label, and a copy of the current version
    /// the file's own hash: one string each in memory.
    /// </summary>
    static void ShareStrings(List<FileRecord> files)
    {
        var pool = new Dictionary<string, string>(StringComparer.Ordinal);
        string One(string s) { if (pool.TryGetValue(s, out var known)) return known; pool[s] = s; return s; }
        foreach (var f in files)
        {
            f.Root = One(f.Root);
            f.RootName = One(f.RootName);
            foreach (var b in f.Backups)
            {
                b.Disc = One(b.Disc);
                if (string.Equals(b.Sha256, f.Sha256, StringComparison.Ordinal)) b.Sha256 = f.Sha256;
            }
        }
    }

    /// <summary>Used by 'catalog accept': the user vouches for the current contents.</summary>
    public void TrustCurrentContents()
    {
        Integrity = new IntegrityReport { State = IntegrityState.Ok };
    }

    /// <summary>Used by 'catalog import': everything is replaced (the previous state goes to history on Save).</summary>
    public void ReplaceContents(List<FileRecord> files, List<DiscRecord> discs, List<BlankDisc> blanks, Settings settings)
    {
        Files = files;
        Discs = discs;
        Blanks = blanks;
        Settings = settings;
    }

    // ---- integrity ------------------------------------------------------------------------

    /// <summary>
    /// Checks the stored files of a catalog (or a snapshot / backup folder) against catalog.hash.json. Damage shows
    /// without a key; with the key, the HMAC also proves the list itself was written by this catalog in one save.
    /// </summary>
    public static IntegrityReport CheckIntegrity(string dir, KeyRing? key) => CheckIntegrity(dir, key, out _, out _);

    static IntegrityReport CheckIntegrity(string dir, KeyRing? key, out IntegrityManifest? manifest, out string stamp)
    {
        manifest = null;
        stamp = "";
        var report = new IntegrityReport();
        var existing = StoredFilesIn(dir);
        string manifestPath = Path.Combine(dir, IntegrityFile);

        if (!File.Exists(manifestPath))
        {
            if (existing.Count == 0) return report;   // Fresh
            report.State = IntegrityState.Broken;
            report.Problems.Add($"{IntegrityFile} is missing.");
            return report;
        }

        byte[] list = File.ReadAllBytes(manifestPath);
        stamp = Hashing.HashBytes(list);
        try { manifest = JsonStore.ParseObject<IntegrityManifest>(list, IntegrityFile); }
        catch (JsonException ex)
        {
            report.State = IntegrityState.Broken;
            report.Problems.Add($"{IntegrityFile} cannot be read: {ex.Message}");
            return report;
        }
        if (manifest == null)
        {
            report.State = IntegrityState.Broken;
            report.Problems.Add($"{IntegrityFile} is empty.");
            return report;
        }

        report.RecordedUtc = manifest.CreatedUtc;
        foreach (var entry in manifest.Files.OrderBy(e => e.Key, StringComparer.Ordinal))
        {
            string path = Path.Combine(dir, entry.Key);
            if (!File.Exists(path)) { report.Problems.Add($"{entry.Key}: missing"); continue; }
            if (!Hashing.SameHash(Hashing.HashFile(path), entry.Value))
                report.Problems.Add($"{entry.Key}: contents do not match the recorded hash (damaged, or changed outside discloak)");
        }
        var listed = manifest.Files;
        foreach (string name in existing.Where(n => !listed.ContainsKey(n)))
            report.Problems.Add($"{name}: exists but is not covered by {IntegrityFile}");
        if (manifest.Unverified == true)
            report.Problems.Add("this version was already damaged when the catalog was encrypted");

        if (key != null)
        {
            var signer = key.Find(manifest.KeyId);   // a version saved before a key rotation names an older key
            if (signer == null)
                report.Problems.Add($"written with another key (key id {manifest.KeyId}, this catalog's are {string.Join(", ", key.All.Select(k => k.KeyId))})");
            else if (manifest.Mac == null || !CryptographicOperations.FixedTimeEquals(
                         Convert.FromHexString(manifest.Mac), Convert.FromHexString(manifest.ComputeMac(signer))))
                report.Problems.Add($"{IntegrityFile} fails its HMAC check (altered, or files mixed from different saves)");
        }

        report.State = report.Problems.Count == 0 ? IntegrityState.Ok : IntegrityState.Broken;
        return report;
    }

    /// <summary>Writes catalog.hash.json (with its HMAC) for the stored files that are currently in the folder.</summary>
    public static void WriteIntegrity(string dir, MasterKey key, long generation, bool unverified = false)
    {
        var manifest = new IntegrityManifest
        {
            CreatedUtc = DateTime.UtcNow, KeyId = key.KeyId, Generation = generation, Unverified = unverified ? true : null
        };
        foreach (string name in StoredFilesIn(dir)) manifest.Files[name] = Hashing.HashFile(Path.Combine(dir, name));
        manifest.Mac = manifest.ComputeMac(key);
        JsonStore.WriteObject(Path.Combine(dir, IntegrityFile), manifest);
    }

    // ---- saving + versioning --------------------------------------------------------------

    public void Save()
    {
        if (Integrity.State == IntegrityState.Broken)
            throw new InvalidOperationException("The catalog is broken; refusing to overwrite it. Run 'catalog check'.");
        if (Keys == null) throw new InvalidOperationException("This catalog has no key and cannot be saved.");
        if (SaveBlockedBy != null) throw new UserException(SaveBlockedBy);
        // CatalogLock keeps other commands out; this catches what it cannot see (a copy put there by hand, an older
        // version of the program): never save over changes this command has not read
        if (StampOf(Dir) != Stamp)
            throw new UserException($"The catalog in {Dir} was changed while this command ran (it read save {generation}, " +
                                    $"{(SavesOf(Dir) is var onDisk && onDisk == generation ? $"another save {onDisk}" : $"save {onDisk}")} is there now). " +
                                    "Nothing was saved over it; run this command again.");

        if (!snapshotDone)
        {
            CreateSnapshot(Dir, CommandName, Math.Max(1, Settings.HistoryKeep));
            snapshotDone = true;   // one copy per command, however many times it saves
        }

        using var _ = Interrupt.Critical();   // Ctrl+C waits until all files and their hashes are written
        Directory.CreateDirectory(Dir);
        KeyFile.MigrateName(Dir);   // a catalog from before 0.8.0: its bdxl.key becomes discloak.key (see KeyFile.LegacyFileName)

        DropUnfinishedSave(Dir);

        // 1. everything that takes time, into temp files: the catalog stays as it is until all of them are on the disk
        string? placing = null;   // step 2: the file being put in place
        var fresh = new System.Collections.Concurrent.ConcurrentDictionary<string, string>(StringComparer.Ordinal);   // stored name -> its plaintext's hash
        try
        {
            // the file list in parts of at most FilesPerShard records, one location never sharing a part with another, so a
            // change to one location leaves the parts of the others as they are (and unchanged parts are not rewritten).
            // Each part is serialized, compressed and encrypted on its own, in parallel.
            var names = new HashSet<string>(StringComparer.Ordinal);
            if (FilesLoaded)
            {
                var shards = Files.GroupBy(f => f.Root, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal)
                    .SelectMany(g => g.OrderBy(f => f.RelPath, StringComparer.Ordinal).Chunk(Math.Max(1, FilesPerShard))).ToList();
                var written = new string[shards.Count];
                Parallel.For(0, shards.Count, i => written[i] = WriteEncrypted($"files.{i:D3}.jsonl", ms => JsonStore.WriteLinesTo(ms, shards[i]), fresh));
                names.UnionWith(written);
                names.Add(WriteEncrypted("files.jsonl", ms => ms.Write(TooOldMarker), fresh));
            }
            else
            {
                var kept = StoredFilesIn(Dir).Where(n => ShardName.IsMatch(n) || n == UnsplitFiles).ToList();   // not read: kept as they are,
                Parallel.ForEach(kept, n => ReEncryptLegacy(n, fresh));                                            // in today's format
                names.UnionWith(kept);
            }
            names.Add(WriteEncrypted("discs.jsonl", ms => JsonStore.WriteLinesTo(ms, Discs.OrderBy(d => d.Label, StringComparer.Ordinal)), fresh));
            names.Add(WriteEncrypted("blanks.jsonl", ms => JsonStore.WriteLinesTo(ms, Blanks.OrderBy(b => b.Id, StringComparer.Ordinal)), fresh));
            names.Add(WriteEncrypted("settings.json", ms => ms.Write(JsonStore.ObjectToBytes(Settings)), fresh));

            var manifest = new IntegrityManifest { CreatedUtc = DateTime.UtcNow, KeyId = Keys.Current.KeyId, Generation = generation + 1 };
            foreach (string name in names.Order(StringComparer.Ordinal))
                manifest.Files[name] = Hashing.HashFile(Path.Combine(Dir, fresh.ContainsKey(name) ? name + TempSuffix : name));
            manifest.Mac = manifest.ComputeMac(Keys.Current);
            string hashFile = Path.Combine(Dir, IntegrityFile);
            JsonStore.WriteObject(hashFile + NextSuffix, manifest);
            string stamp = Hashing.HashFile(hashFile + NextSuffix);

            // 2. the new files take their names, the list of their hashes last: moments, not the whole save. From here on
            // everything is on the disk: if this stops half-way, the next command completes it (FinishSave)
            foreach (var (name, plainHash) in fresh)
            {
                placing = name;
                Durable.Replace(Path.Combine(Dir, name + TempSuffix), Path.Combine(Dir, name));
                lock (plainHashes) plainHashes[name] = plainHash;
            }
            foreach (string stale in StoredFilesIn(Dir).Where(n => !names.Contains(n)))   // parts no longer needed
            {
                placing = stale;
                File.Delete(Path.Combine(Dir, stale));
                lock (plainHashes) plainHashes.Remove(stale);
            }
            placing = IntegrityFile;
            Durable.Replace(hashFile + NextSuffix, hashFile);
            generation = manifest.Generation;
            Stamp = stamp;
        }
        catch (Exception ex) when (placing != null && ex is (IOException or UnauthorizedAccessException))
        {
            throw new IOException(CannotPlace(placing!, ex) + " Nothing is lost: the new catalog is written, and the next command completes this save.", ex);
        }
        catch
        {
            foreach (string name in fresh.Keys.Select(n => n + TempSuffix).Append(IntegrityFile + NextSuffix))
                try { File.Delete(Path.Combine(Dir, name)); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            throw;
        }
        Integrity = new IntegrityReport { State = IntegrityState.Ok };
        Mirror.Sync(Dir);   // the mirror (if any) gets the same files
    }

    const string TempSuffix = ".tmp", NextSuffix = ".next";

    static string CannotPlace(string name, Exception ex) =>
        $"The catalog file {name} could not be replaced ({ex.Message.TrimEnd('.')}): another program has it open (a sync or backup program?). Close that program.";

    /// <summary>A save was cut off while its files took their names (a crash, or a file another program held open).</summary>
    public static bool HasUnfinishedSave(string dir) => File.Exists(Path.Combine(dir, IntegrityFile + NextSuffix));

    /// <summary>Removes what a save that was cut off left: for whoever replaces the catalog by another state.</summary>
    public static void DropUnfinishedSave(string dir)
    {
        if (!Directory.Exists(dir)) return;
        File.Delete(Path.Combine(dir, IntegrityFile + NextSuffix));   // first: without it the rest means nothing
        foreach (string left in Directory.EnumerateFiles(dir, "*" + Suffix + TempSuffix)) File.Delete(left);
    }

    /// <summary>
    /// Completes a save that was cut off while its files took their names. The hash list of such a save is written
    /// (catalog.hash.json.next) once all its files are, so if it is there, has its HMAC and every file it lists is there -
    /// in place already, or still under its temporary name - the rest is only renaming. Otherwise nothing is touched. The
    /// caller holds the lock. Returns whether it did; a file that still cannot be replaced is a UserException.
    /// </summary>
    public static bool FinishSave(string dir, KeyRing keys)
    {
        string hashFile = Path.Combine(dir, IntegrityFile);
        IntegrityManifest? next;
        try { next = JsonStore.ReadObject<IntegrityManifest>(hashFile + NextSuffix); }
        catch (JsonException) { return false; }
        if (next?.Mac == null || keys.Find(next.KeyId) is not { } signer || next.Generation != SavesOf(dir) + 1 || next.Mac != next.ComputeMac(signer)) return false;

        var place = new List<string>();   // still to take their names
        foreach (var (name, hash) in next.Files)
        {
            if (!IsStoredName(name)) return false;
            string path = Path.Combine(dir, name);
            if (File.Exists(path) && Hashing.SameHash(Hashing.HashFile(path), hash)) continue;
            if (!File.Exists(path + TempSuffix) || !Hashing.SameHash(Hashing.HashFile(path + TempSuffix), hash)) return false;
            place.Add(name);
        }
        string now = IntegrityFile;
        try
        {
            foreach (string name in place) Durable.Replace(Path.Combine(dir, now = name) + TempSuffix, Path.Combine(dir, name));
            foreach (string stale in StoredFilesIn(dir).Where(n => !next.Files.ContainsKey(n))) File.Delete(Path.Combine(dir, now = stale));
            now = IntegrityFile;
            Durable.Replace(hashFile + NextSuffix, hashFile);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new UserException("A save of the catalog was cut off and cannot be completed yet. " + CannotPlace(now, ex) + " Then run this again.");
        }
        DropUnfinishedSave(dir);
        return true;
    }

    /// <summary>
    /// A stored file this save keeps as it is (its part of the file list was not read) but which is still in the
    /// format from before 0.8.0 (BDXLENC2): decrypted and encrypted again in today's (DCLKENC2), content unchanged.
    /// </summary>
    void ReEncryptLegacy(string stored, IDictionary<string, string> fresh)
    {
        string path = Path.Combine(Dir, stored), tmp = path + TempSuffix;
        if (!FileCrypto.IsLegacy(path)) return;
        byte[] plain = FileCrypto.Open(File.ReadAllBytes(path), Keys!, KeyPurpose.Catalog);
        try
        {
            using var output = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20);
            fresh[stored] = FileCrypto.Encrypt(new MemoryStream(plain, writable: false), output, Keys!.Current, KeyPurpose.Catalog, level: CompressionLevel);
            output.Flush(flushToDisk: true);
        }
        finally { CryptographicOperations.ZeroMemory(plain); }
    }

    /// <summary>
    /// Serializes and encrypts (compressed) into a temp file next to &lt;name&gt;.enc, adding it to fresh - unless the file
    /// already holds exactly this, encrypted with the current key. Returns the stored name.
    /// </summary>
    string WriteEncrypted(string name, Action<Stream> write, IDictionary<string, string> fresh)
    {
        // 1. only hash what would be written: an unchanged file is neither kept in memory nor rewritten
        string stored = name + Suffix, path = Path.Combine(Dir, stored), tmp = path + TempSuffix;
        string hash;
        using (var hashing = new HashingSink()) { write(hashing); hash = hashing.Hex(); }
        string? known;
        lock (plainHashes) plainHashes.TryGetValue(stored, out known);
        // unchanged: not written again - unless it is still in the format from before 0.8.0 (BDXLENC2), so that one
        // save brings the whole catalog to today's (DCLKENC2)
        if (known == hash && File.Exists(path) && FileCrypto.KeyIdOf(path) == Keys!.Current.KeyId && !FileCrypto.IsLegacy(path))
            return stored;

        // 2. serialize again, straight into the encryption through a pipe (never the whole file in memory)
        var pipe = new System.IO.Pipelines.Pipe();
        var producer = Task.Factory.StartNew(() =>   // its own thread: the saving threads wait on it
        {
            try
            {
                using (var s = pipe.Writer.AsStream(leaveOpen: true)) write(s);
                pipe.Writer.Complete();
            }
            catch (Exception ex) { pipe.Writer.Complete(ex); throw; }
        }, TaskCreationOptions.LongRunning);
        string written;
        try
        {
            using var input = pipe.Reader.AsStream(leaveOpen: true);
            using var output = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20);
            written = FileCrypto.Encrypt(input, output, Keys!.Current, KeyPurpose.Catalog, level: CompressionLevel);
            output.Flush(flushToDisk: true);
        }
        catch
        {
            pipe.Reader.Complete();   // lets a producer waiting for room fail instead of waiting forever
            try { producer.Wait(); } catch (AggregateException) { }
            if (File.Exists(tmp)) File.Delete(tmp);
            throw;
        }
        pipe.Reader.Complete();
        producer.GetAwaiter().GetResult();
        if (written != hash)
        {
            File.Delete(tmp);
            throw new InvalidOperationException($"{stored}: the catalog changed while it was being written; nothing was replaced.");
        }
        fresh[stored] = hash;
        return stored;
    }

    /// <summary>Copies the stored catalog files (and their hash file) to history/&lt;time&gt;-&lt;command&gt;/ and prunes old versions.</summary>
    public static string? CreateSnapshot(string dir, string commandName, int keep)
    {
        var present = StoredFilesIn(dir);
        if (present.Count == 0) return null;

        string historyDir = Path.Combine(dir, HistoryFolder);
        string safeName = new string(commandName.Select(ch => char.IsLetterOrDigit(ch) || ch == '-' ? ch : '-').ToArray());
        string baseId = $"{DateTime.Now:yyyyMMdd-HHmmss}-{safeName}";
        string id = baseId;
        for (int n = 2; Directory.Exists(Path.Combine(historyDir, id)); n++) id = baseId + "-" + n;

        string target = Path.Combine(historyDir, id);
        Directory.CreateDirectory(target);
        foreach (string name in present) Durable.CopyTo(Path.Combine(dir, name), Path.Combine(target, name));
        string manifestPath = Path.Combine(dir, IntegrityFile);
        if (File.Exists(manifestPath)) Durable.CopyTo(manifestPath, Path.Combine(target, IntegrityFile));   // the hashes stay next to the old files

        foreach (string old in ListHistory(dir).Skip(keep))
            Directory.Delete(Path.Combine(historyDir, old), recursive: true);
        return id;
    }

    /// <summary>Snapshot ids, newest first.</summary>
    public static List<string> ListHistory(string dir)
    {
        string historyDir = Path.Combine(dir, HistoryFolder);
        if (!Directory.Exists(historyDir)) return new List<string>();
        return Directory.GetDirectories(historyDir).Select(d => Path.GetFileName(d)!)
            .OrderByDescending(n => n, StringComparer.Ordinal).ToList();
    }

    /// <summary>Checks a snapshot against its own hash file (and HMAC); returns problems (empty = fine).</summary>
    public static List<string> VerifySnapshot(string dir, string id, KeyRing key)
    {
        string snap = Path.Combine(dir, HistoryFolder, id);
        if (!Directory.Exists(snap)) return new List<string> { $"No such version: {id}" };
        if (!File.Exists(Path.Combine(snap, IntegrityFile))) return new List<string> { "this version has no hash file" };
        return CheckIntegrity(snap, key).Problems;
    }

    /// <summary>
    /// Puts an older version back. The current state is snapshotted first, so a rollback can be undone. A version
    /// that failed its check (restored with --force) gets a new hash file: the user vouched for it.
    /// </summary>
    public static void RestoreSnapshot(string dir, string id, string commandName, int keep, KeyRing key)
    {
        string snap = Path.Combine(dir, HistoryFolder, id);
        bool trusted = VerifySnapshot(dir, id, key).Count == 0;
        CreateSnapshot(dir, commandName, keep + 1);
        DropUnfinishedSave(dir);

        var inSnapshot = StoredFilesIn(snap);
        foreach (string name in inSnapshot) Durable.Copy(Path.Combine(snap, name), Path.Combine(dir, name));
        foreach (string name in StoredFilesIn(dir).Except(inSnapshot, StringComparer.Ordinal))
            File.Delete(Path.Combine(dir, name));   // that version did not have this file
        if (trusted) Durable.Copy(Path.Combine(snap, IntegrityFile), Path.Combine(dir, IntegrityFile));
        else WriteIntegrity(dir, key.Current, 0);
    }
}
