namespace Discloak.Tests;

/// <summary>
/// The fixes of 0.15.1, each a way to end up with a backup that is worse than it looks: split files changed between their
/// parts, packs known to be spoiled, backups of two saves at once, repair data that misleads, salvage that loses what it
/// had, and saves of the catalog that were cut off or overtaken.
/// </summary>
[Collection(nameof(InterruptTests))]
public class DataSafetyTests : IDisposable
{
    readonly TempDir tmp = new();
    public void Dispose() => tmp.Dispose();

    string Cat => tmp.File("cat");
    string Disc(int n) => tmp.File($"stg/DISC-000{n}");

    static (int Code, string Text) RunIn(string catalog, params string[] args)
    {
        var output = new StringWriter();
        var (stdout, stderr) = (Console.Out, Console.Error);
        Console.SetOut(output);
        Console.SetError(output);
        try { return (Program.Main([.. args, .. args[0] == "verify" ? new[] { "--as-disc" } : [], "--catalog", catalog, "--yes"]), output.ToString()); }
        finally { Console.SetOut(stdout); Console.SetError(stderr); }
    }

    (int Code, string Text) Run(params string[] args) => RunIn(TestKeys.Init(Cat), args);
    void Ok(params string[] args) { var (code, text) = Run(args); Assert.True(code == 0, text); }

    /// <summary>Makes the 8 KiB chunk `chunk` of a pack unreadable.</summary>
    static void Damage(string disc, int pack, int chunk)
    {
        string path = Path.Combine(disc, DiscFormat.PackPath(pack));
        var bytes = File.ReadAllBytes(path);
        bytes[DiscFormat.HeaderSize + chunk * (DiscFormat.ChunkSize + DiscFormat.TagSize) + 100] ^= 1;
        File.WriteAllBytes(path, bytes);
    }

    static void CopyOver(string from, string to)
    {
        foreach (string f in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
        {
            string dst = Path.Combine(to, Path.GetRelativePath(from, f));
            Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
            File.Copy(f, dst, overwrite: true);
        }
    }

    void Blanks(int n, string size = "1MB") => Ok("blanks", "add", n.ToString(CultureInfo.InvariantCulture), "--size", size, "--reserve", "100KB");
    void Scan() => Ok("scan", tmp.File("src"), "--name", "S");
    static long Missing(string report) => Salvage.ReadReport(report).Sum(h => h.To - h.From);

    // ---- split files ------------------------------------------------------------------------------------------------

    /// <summary>Writes other content into src/big.bin, as a program does that keeps the file's time.</summary>
    void ChangeBehindItsTime(byte[] content)
    {
        string path = tmp.File("src/big.bin");
        var time = File.GetLastWriteTimeUtc(path);
        File.WriteAllBytes(path, content);
        File.SetLastWriteTimeUtc(path, time);
    }

    static byte[] Other(byte[] content)
    {
        var other = content.ToArray();
        for (int i = 0; i < other.Length; i += 1000) other[i] ^= 0x55;
        return other;
    }

    [Fact]
    public void A_split_file_changed_between_its_parts_is_not_staged_on_and_comes_back_whole_after_a_scan()
    {
        var big = tmp.RandomFile("src/big.bin", 1_200_000, seed: 1);
        Blanks(4);
        Scan();
        Ok("stage", tmp.File("stg"), "--split");                                         // part 1
        var changed = Other(big);
        ChangeBehindItsTime(changed);
        var (code, text) = Run("stage", tmp.File("stg"), "--split");                     // not part 2 of something else
        Assert.Equal(2, code);
        Assert.Contains("its content is not what 'scan' read", text);
        Assert.Single(TestKeys.Load(Cat).Discs);
        Assert.Contains("have other content than before", Run("scan", tmp.File("src"), "--name", "S").Text);   // reads it again without --full

        Ok("stage", tmp.File("stg"), "--split", "--max-discs", "2");
        var (restored, why) = Run("restore", tmp.File("out"), "big.bin", "--mount", string.Join(';', Directory.GetDirectories(tmp.File("stg"))));
        Assert.True(restored == 0, why);
        Assert.Equal(changed, File.ReadAllBytes(tmp.File("out/S/big.bin")));
    }

    [Fact]
    public void A_split_file_changed_before_its_first_part_is_not_staged()
    {
        var big = tmp.RandomFile("src/big.bin", 1_200_000, seed: 1);
        Blanks(2);
        Scan();
        ChangeBehindItsTime(Other(big));
        Assert.Equal(2, Run("stage", tmp.File("stg"), "--split", "--max-discs", "2").Code);
        Assert.Empty(TestKeys.Load(Cat).Discs);
        Assert.True(TestKeys.Load(Cat).Files.Single().Reread);
    }

    /// <summary>
    /// Discs as a version before 0.15.1 could leave them: part 1 of one version of big.bin, part 2 of the version that is
    /// there now, all intact and counted as a backup. Returns the content there now.
    /// </summary>
    byte[] MixedParts()
    {
        var big = tmp.RandomFile("src/big.bin", 1_200_000, seed: 1);
        Blanks(4);
        Scan();
        Ok("stage", tmp.File("stg"), "--split");
        var now = Other(big);
        ChangeBehindItsTime(now);
        Scan();
        Ok("scan", tmp.File("src"), "--name", "S", "--full");
        var cat = TestKeys.Load(Cat);
        foreach (var b in cat.Files.Single().Backups) b.Sha256 = cat.Files.Single().Sha256;   // the old stage took it for the same content
        cat.Save();
        return now;
    }

    [Fact]
    public void Parts_of_another_version_already_on_discs_are_found_by_scan_full_and_replaced()
    {
        var now = MixedParts();
        var (code, text) = Run("scan", tmp.File("src"), "--name", "S", "--full");
        Assert.Equal(0, code);
        Assert.Contains("S/big.bin.001 on DISC-0001", text);
        Assert.True(TestKeys.Load(Cat).Files.Single().Backups.Single().IsDamaged);

        Assert.Equal(0, Run("verify", "DISC-0001", Disc(1), "--deep").Code);              // the part itself is intact ...
        Assert.True(TestKeys.Load(Cat).Files.Single().Backups.Single().IsDamaged);        // ... which does not make it the right one
        Assert.DoesNotContain("S/big.bin.001 on DISC-0001", Run("scan", tmp.File("src"), "--name", "S", "--full").Text);   // told once

        Ok("stage", tmp.File("stg"), "--split", "--max-discs", "3");
        Assert.Contains("Pending: 0", Run("plan").Text);
        (code, text) = Run("restore", tmp.File("out"), "big.bin", "--mount", string.Join(';', Directory.GetDirectories(tmp.File("stg"))));
        Assert.True(code == 0, text);
        Assert.Equal(now, File.ReadAllBytes(tmp.File("out/S/big.bin")));
    }

    [Fact]
    public void Parts_of_another_version_already_on_discs_are_found_when_the_next_part_is_staged()
    {
        var now = MixedParts();
        var (code, text) = Run("stage", tmp.File("stg"), "--split");                      // part 2
        Assert.Equal(2, code);
        Assert.Contains("S/big.bin.001 on DISC-0001", text);
        Ok("stage", tmp.File("stg"));                                                      // part 1 again
        (code, text) = Run("restore", tmp.File("out"), "big.bin", "--mount", string.Join(';', Directory.GetDirectories(tmp.File("stg"))));
        Assert.True(code == 0, text);
        Assert.Equal(now, File.ReadAllBytes(tmp.File("out/S/big.bin")));
    }

    // ---- restage --from a disc with a spoiled pack --------------------------------------------------------------------

    /// <summary>b.bin and c.bin on a burned DISC-0001 whose pack 1 has zeros where b.bin lies and the hash the catalog has; verify --deep has marked it.</summary>
    (byte[] B, byte[] C) Spoiled()
    {
        var b = tmp.RandomFile("src/b.bin", 30_000, seed: 1);
        var c = tmp.RandomFile("src/c.bin", 70_000, seed: 2);
        Ok("settings", "set", "packing", "sequential");
        Blanks(2);
        Scan();
        Ok("stage", tmp.File("stg"));
        Ok("burned", "DISC-0001");
        var cat = TestKeys.Load(Cat);
        byte[] plain = new byte[DiscFormat.PackData];
        using (var reader = new PackReader(Disc(1), cat.Keys!))
        using (var all = reader.Open(0, plain.Length)) all.ReadExactly(plain);
        plain.AsSpan(0, 30_000).Clear();
        File.Delete(Path.Combine(Disc(1), DiscFormat.PackPath(1)));
        using (var writer = new PackWriter(Disc(1), 1, cat.Keys!.Current))
        {
            writer.Write(plain);
            cat.Discs.Single().Packs[0] = writer.Written.Single().Sha256;
        }
        cat.Save();
        Assert.Equal(3, Run("verify", "DISC-0001", Disc(1), "--deep").Code);
        Assert.True(Copy("b.bin").DamagedAsStaged);
        return (b, c);
    }

    BackupRef Copy(string rel) => TestKeys.Load(Cat).Files.Single(f => f.RelPath == rel).Backups.Single();

    [Fact]
    public void Restage_from_the_disc_rebuilds_a_pack_that_was_spoiled_when_it_was_staged()
    {
        var (b, c) = Spoiled();
        var (code, text) = Run("restage", "DISC-0001", tmp.File("re"), "--from", Disc(1));
        Assert.True(code == 0, text);
        Assert.Contains("(1 taken over, 1 rebuilt)", text);
        Assert.False(Copy("b.bin").IsDamaged);
        string disc = tmp.File("re/DISC-0001");
        Assert.Equal(0, Run("verify", "DISC-0001", disc, "--deep").Code);
        Assert.Equal(0, Run("restore", tmp.File("out"), "*", "--mount", disc).Code);
        Assert.Equal(b, File.ReadAllBytes(tmp.File("out/S/b.bin")));
        Assert.Equal(c, File.ReadAllBytes(tmp.File("out/S/c.bin")));
    }

    [Theory]
    [InlineData("b.bin")]
    [InlineData("c.bin")]
    public void A_spoiled_pack_that_cannot_be_rebuilt_is_taken_over_and_its_file_stays_damaged(string gone)
    {
        var (_, c) = Spoiled();
        File.Delete(tmp.File("src/" + gone));
        var (code, text) = Run("restage", "DISC-0001", tmp.File("re"), "--from", Disc(1));
        Assert.Equal(2, code);
        Assert.Contains("stay recorded so", text);
        Assert.True(Copy("b.bin").IsDamaged);
        Assert.False(Copy("c.bin").IsDamaged);
        Ok("burned", "DISC-0001");
        Assert.True(Copy("b.bin").IsDamaged);
        Assert.Equal(0, Run("restore", tmp.File("out"), "c.bin", "--mount", tmp.File("re/DISC-0001")).Code);   // the other file is not lost with it
        Assert.Equal(c, File.ReadAllBytes(tmp.File("out/S/c.bin")));
    }

    // ---- catalog backups ----------------------------------------------------------------------------------------------

    [Fact]
    public void A_backup_made_while_another_command_saves_is_of_one_save()
    {
        TestKeys.Init(Cat);
        var cat = TestKeys.Load(Cat);
        for (int root = 0; root < 3; root++)
            for (int i = 0; i < 8_000; i++)
                cat.Files.Add(new FileRecord { Root = $@"C:\src{root}", RootName = "S" + root, RelPath = $"folder{i / 100}/file{i}.bin", Size = i,
                                               Sha256 = Hashing.HashBytes(BitConverter.GetBytes(root * 100_000 + i)) });
        cat.Save();
        bool stop = false;
        var saver = new Thread(() =>
        {
            for (int n = 0; !Volatile.Read(ref stop); n++)
            {
                foreach (var f in cat.Files.Where((_, i) => i % 2_000 == 0)) f.Size++;
                cat.Settings.IgnoreRules.Add("rule" + n);
                using (CatalogLock.Take(Cat, "scan")) cat.Save();
                Thread.Sleep(100);
            }
        });
        saver.Start();
        try
        {
            using var keys = TestKeys.Key(Cat);
            for (int made = 0; made < 25; made++)
            {
                var (code, text) = Run("catalog", "backup", "create", tmp.File("bk" + made));
                Assert.True(code == 0, text);
                var report = Catalog.CheckIntegrity(Directory.GetDirectories(tmp.File("bk" + made)).Single(), keys);
                Assert.True(report.State == IntegrityState.Ok, $"backup {made}: " + string.Join("; ", report.Problems));
            }
        }
        finally { Volatile.Write(ref stop, true); saver.Join(); }
    }

    [Fact]
    public void Backup_verify_finds_a_backup_of_two_saves()
    {
        Ok("ignore", "add", "*.one");
        Ok("catalog", "backup", "create", tmp.File("b1"));
        Ok("ignore", "add", "*.two");
        Ok("catalog", "backup", "create", tmp.File("b2"));
        string first = Directory.GetDirectories(tmp.File("b1")).Single(), second = Directory.GetDirectories(tmp.File("b2")).Single();
        Assert.Equal(0, Run("catalog", "backup", "verify", first).Code);
        foreach (string f in Directory.GetFiles(second, "settings.json.enc*")) File.Copy(f, Path.Combine(first, Path.GetFileName(f)), overwrite: true);
        var (code, text) = Run("catalog", "backup", "verify", first);
        Assert.Equal(3, code);
        Assert.Contains("settings.json.enc is of another save", text);
    }

    // ---- _repair ------------------------------------------------------------------------------------------------------

    /// <summary>A burned DISC-0001 and, in stg/DISC-0001.s2, a session for it that leaves no room for the manifest's repair data.</summary>
    string TightSession()
    {
        tmp.RandomFile("src/a.bin", 100_000, seed: 1);
        Blanks(1, "1500000");
        Scan();
        Ok("stage", tmp.File("stg"), "--without-program");
        Ok("burned", "DISC-0001");
        long free = AppendTarget.FreeFor(TestKeys.Load(Cat).Discs.Single())!.Value;
        Blanks(1, (free + 100_000).ToString(CultureInfo.InvariantCulture));
        tmp.RandomFile("src/big.bin", (int)DiscFormat.Room(free) - 2_000, seed: 2);      // fits only without it
        Scan();
        Ok("stage", tmp.File("stg"), "--append", "DISC-0001", "--without-program");
        return tmp.File("stg/DISC-0001.s2");
    }

    [Fact]
    public void A_session_without_room_for_repair_data_still_brings_that_of_the_files_it_replaces()
    {
        string session = TightSession();
        Assert.False(File.Exists(Path.Combine(session, "_repair", "manifest.s2.enc.par")));
        Assert.True(DiscSpace.Folder(session) <= 1_500_000 - DiscSpace.Folder(Disc(1)));
        CopyOver(session, Disc(1));
        var (code, text) = Run("verify", "DISC-0001", Disc(1), "--deep", "--mark-burned");
        Assert.True(code == 0, text);
        Assert.Null(TestKeys.Load(Cat).Discs.Single().PendingAppend);
        File.WriteAllText(Path.Combine(Disc(1), "disc.json"), "{ not json");
        Assert.Equal(2, DiscFiles.ReadInfo(Disc(1))!.Sessions);
    }

    [Fact]
    public void A_disc_whose_last_session_came_without_repair_data_is_no_problem_to_verify()
    {
        string session = TightSession();
        if (Directory.Exists(Path.Combine(session, "_repair"))) Directory.Delete(Path.Combine(session, "_repair"), true);   // as 0.15.0 staged it
        CopyOver(session, Disc(1));
        var (code, text) = Run("verify", "DISC-0001", Disc(1), "--deep", "--mark-burned");
        Assert.True(code == 0, text);
        Assert.Contains("is of an earlier session", text);
        // real damage is still a problem
        File.WriteAllText(Path.Combine(Disc(1), "discloak.key"), "{ not json");
        Assert.Equal(3, Run("verify", "DISC-0001", Disc(1)).Code);
    }

    [Fact]
    public void A_recovery_key_made_after_the_repair_data_counts()
    {
        tmp.RandomFile("src/a.bin", 10_000);
        Blanks(1);
        Scan();
        Ok("stage", tmp.File("stg"));
        Ok("recovery-key", "create");
        File.Copy(KeyFile.PathIn(Cat), KeyFile.PathIn(Disc(1)), overwrite: true);          // a later session's, without repair data of its own
        Assert.NotNull(KeyFile.ReadFrom(Disc(1))!.Recovery);
        Ok("recovery-key", "create");                                                      // and another one
        DiscRepair.WriteFor(Disc(1), KeyFile.FileName);
        File.Copy(KeyFile.PathIn(Cat), KeyFile.PathIn(Disc(1)), overwrite: true);
        Assert.Equal(KeyFile.ReadFrom(Cat)!.Recovery!.Salt, KeyFile.ReadFrom(Disc(1))!.Recovery!.Salt);
    }

    [Theory]
    [InlineData("\"dataBlocks\": 1", "\"dataBlocks\": 3")]
    [InlineData("\"parityBlocks\": 2", "\"parityBlocks\": 3")]
    [InlineData("\"blockSize\": 4096", "\"blockSize\": 0")]
    [InlineData("\"blockSize\": 4096", "\"blockSize\": -4096")]
    [InlineData("\"length\": ", "\"length\": 99")]
    [InlineData("\"blockSha256\"", "\"blockSha257\"")]
    public void Repair_data_with_damaged_numbers_does_not_keep_the_file_from_being_read(string from, string to)
    {
        tmp.RandomFile("src/a.bin", 10_000);
        Blanks(1);
        Scan();
        Ok("stage", tmp.File("stg"));
        string meta = Path.Combine(Disc(1), "_repair", "discloak.key.repair.json");
        string json = File.ReadAllText(meta);
        Assert.Contains(from, json);
        File.WriteAllText(meta, json.Replace(from, to));
        Assert.Equal(0, RunIn(tmp.File("new"), "init", "--key-from", Disc(1)).Code);
        var (code, text) = Run("verify", "DISC-0001", Disc(1), "--deep");
        Assert.Equal(3, code);
        Assert.Contains("PROBLEM  _repair: the repair data of discloak.key cannot be read", text);
        Assert.Contains("1 of 1 file(s) checked intact", text);
    }

    [Theory]
    [InlineData("largest")]
    [InlineData("sequential")]
    public void Only_the_disc_a_large_file_needs_whole_goes_without_the_manifest_s_repair_data(string packing)
    {
        long without = DiscFormat.Room(900_000 - DiscProgram.SpaceOnDisc());
        tmp.RandomFile("src/a.bin", (int)(without - 5_000), seed: 1);
        for (int i = 0; i < 8; i++) tmp.RandomFile($"src/small{i}.bin", (int)(without / 8 - 1_000), seed: 10 + i);
        Ok("settings", "set", "packing", packing);
        Blanks(3);
        Scan();
        Assert.Contains("needs the whole disc", Run("plan").Text);
        Ok("stage", tmp.File("stg"), "--max-discs", "3");
        var discs = TestKeys.Load(Cat).Files.ToDictionary(f => f.RelPath, f => f.Backups.Single().Disc);
        bool Protected(string label) => File.Exists(Path.Combine(tmp.File("stg"), label, "_repair", "manifest.enc.par"));
        Assert.False(Protected(discs["a.bin"]));
        Assert.All(discs.Where(d => d.Key != "a.bin"), d => Assert.True(Protected(d.Value), d.Key));
        Assert.All(discs.Values.Distinct(), d => Assert.True(DiscSpace.Folder(Path.Combine(tmp.File("stg"), d)) <= 1_000_000));
    }

    // ---- restore --salvage, again and again -----------------------------------------------------------------------------

    (int Code, string Text) SalvageFrom(params string[] discs) => Run("restore", tmp.File("out"), "*", "--mount", string.Join(';', discs), "--salvage");
    string[] Left() => Directory.GetFiles(tmp.File("out/S")).Select(f => Path.GetFileName(f)!).Order(StringComparer.Ordinal).ToArray();

    [Fact]
    public void A_later_salvage_run_that_reads_less_takes_nothing_away()
    {
        tmp.RandomFile("src/a.bin", 150_000, seed: 1);
        Blanks(1);
        Scan();
        Ok("stage", tmp.File("stg"));
        Damage(Disc(1), pack: 1, chunk: 2);
        Assert.Equal(3, SalvageFrom(Disc(1)).Code);
        var kept = File.ReadAllBytes(tmp.File("out/S/a.bin.damaged"));
        Assert.Equal(8_192, Missing(tmp.File("out/S/a.bin.damaged.txt")));
        Damage(Disc(1), pack: 1, chunk: 5);
        Damage(Disc(1), pack: 2, chunk: 5);
        Assert.Equal(3, SalvageFrom(Disc(1)).Code);
        Assert.Equal(8_192, Missing(tmp.File("out/S/a.bin.damaged.txt")));
        Assert.Equal(kept, File.ReadAllBytes(tmp.File("out/S/a.bin.damaged")));
        Assert.Equal(["a.bin.damaged", "a.bin.damaged.txt"], Left());
    }

    [Fact]
    public void Salvage_runs_with_one_damaged_copy_each_complete_the_file_between_them()
    {
        var a = tmp.RandomFile("src/a.bin", 150_000, seed: 1);
        Ok("copies", "set", "--default", "2");
        Blanks(2);
        Scan();
        Ok("stage", tmp.File("stg"), "--max-discs", "2");
        Damage(Disc(1), pack: 1, chunk: 2);
        Damage(Disc(2), pack: 2, chunk: 2);
        Assert.Equal(3, SalvageFrom(Disc(1)).Code);
        var (code, text) = SalvageFrom(Disc(2));
        Assert.True(code == 0, text);
        Assert.Equal(a, File.ReadAllBytes(tmp.File("out/S/a.bin")));
        Assert.Equal(["a.bin"], Left());
    }

    [Fact]
    public void A_file_restored_later_leaves_no_damaged_one_next_to_it()
    {
        tmp.RandomFile("src/a.bin", 150_000, seed: 1);
        Ok("copies", "set", "--default", "2");
        Blanks(2);
        Scan();
        Ok("stage", tmp.File("stg"), "--max-discs", "2");
        Damage(Disc(1), pack: 1, chunk: 2);
        Assert.Equal(3, SalvageFrom(Disc(1)).Code);
        Assert.Equal(0, Run("restore", tmp.File("out"), "*", "--mount", Disc(2)).Code);
        Assert.Equal(["a.bin"], Left());
    }

    [Fact]
    public void A_split_file_joined_with_a_damaged_part_needs_only_that_part_again()
    {
        var big = tmp.RandomFile("src/big.bin", 1_200_000, seed: 1);
        Blanks(2);
        Scan();
        Ok("stage", tmp.File("stg"), "--split", "--max-discs", "2");
        string disc2 = tmp.File("stg/" + TestKeys.Load(Cat).Files.Single().Backups.Single(b => b.Part == 2).Disc);
        string disc1 = tmp.File("stg/" + TestKeys.Load(Cat).Files.Single().Backups.Single(b => b.Part == 1).Disc);
        CopyOver(disc2, tmp.File("good/d"));
        Damage(disc2, pack: 1, chunk: 1);
        Damage(disc2, pack: 2, chunk: 1);

        Assert.Equal(3, SalvageFrom(disc2).Code);                                          // the part alone, twice: the second time it reads worse
        long before = Missing(Directory.GetFiles(tmp.File("out/S"), "*.damaged.txt").Single());
        Damage(disc2, pack: 3, chunk: 2);
        Assert.Equal(3, SalvageFrom(disc2).Code);
        Assert.Equal(before, Missing(Directory.GetFiles(tmp.File("out/S"), "*.damaged.txt").Single()));

        Assert.Equal(3, SalvageFrom(disc1).Code);                                          // joined
        Assert.Equal(["big.bin.damaged", "big.bin.damaged.txt"], Left());
        Assert.Equal(before, Missing(tmp.File("out/S/big.bin.damaged.txt")));
        Assert.Equal(3, SalvageFrom(disc2).Code);                                          // no better
        Assert.Equal(before, Missing(tmp.File("out/S/big.bin.damaged.txt")));

        var (code, text) = SalvageFrom(tmp.File("good/d"));                                // the part read right, in another drive say
        Assert.True(code == 0, text);
        Assert.Equal(big, File.ReadAllBytes(tmp.File("out/S/big.bin")));
        Assert.Equal(["big.bin"], Left());
    }

    // ---- saves of the catalog -------------------------------------------------------------------------------------------

    [Fact]
    public void A_save_number_used_again_after_a_rollback_is_not_taken_for_the_same_save()
    {
        Ok("ignore", "add", "*.one");
        var stale = TestKeys.Load(Cat);                                                    // a command (verify) that read save N
        Ok("catalog", "rollback", Catalog.ListHistory(Cat)[0]);                            // back to N-1
        Ok("ignore", "add", "*.two");                                                      // N again
        Assert.Equal(stale.Generation, Catalog.SavesOf(Cat));
        stale.Settings.IgnoreRules.Add("*.stale");
        Assert.Contains("was changed while this command ran", Assert.Throws<UserException>(stale.Save).Message);
        Assert.Equal(["*.two"], TestKeys.Load(Cat).Settings.IgnoreRules);
    }

    [Fact]
    public void Verify_records_into_the_catalog_as_a_rollback_and_another_command_left_it()
    {
        tmp.RandomFile("src/a.bin", 100_000, seed: 1);
        Blanks(1);
        Scan();
        Ok("stage", tmp.File("stg"));
        Ok("burned", "DISC-0001");
        Ok("ignore", "add", "*.one");
        Damage(Disc(1), pack: 2, chunk: 1);
        string undo = Catalog.ListHistory(Cat).First(id => id.Contains("-ignore"));
        var held = CatalogLock.Take(Cat, "test");
        int code = 0;
        var verify = new Thread(() => code = Run("verify", "DISC-0001", Disc(1)).Code);
        verify.Start();
        Assert.False(verify.Join(1_500));
        using (var keys = TestKeys.Key(Cat)) Catalog.RestoreSnapshot(Cat, undo, "catalog-rollback", 10, keys);
        var other = TestKeys.Load(Cat);
        other.Settings.IgnoreRules.Add("*.two");
        other.Files.Add(new FileRecord { Root = other.Files[0].Root, RootName = "S", RelPath = "new.bin", Size = 1, Sha256 = new string('A', 64) });
        other.Save();
        held.Dispose();
        verify.Join();
        Assert.Equal(3, code);
        var cat = TestKeys.Load(Cat);
        Assert.Equal(["*.two"], cat.Settings.IgnoreRules);
        Assert.Equal(["a.bin", "new.bin"], cat.Files.Select(f => f.RelPath));              // what the other command added is still there
        Assert.True(cat.Files[0].Backups.Single().IsDamaged);
    }

    [Theory]
    [InlineData("discs.jsonl.enc", false)]
    [InlineData("settings.json.enc", false)]
    [InlineData("files.000.jsonl.enc", true)]
    [InlineData("catalog.hash.json", false)]
    public void A_save_stopped_by_a_file_held_open_is_completed_by_the_next_command(string heldOpen, bool mirror)
    {
        TestKeys.Init(Cat);
        var first = TestKeys.Load(Cat);
        first.Files.Add(new FileRecord { Root = @"C:\src", RootName = "S", RelPath = "a.bin", Size = 1, Sha256 = new string('A', 64) });
        first.Discs.Add(new DiscRecord { Label = "D1", State = "burned" });
        first.Save();
        if (mirror) Ok("settings", "set", "mirror", tmp.File("mirror"));

        var cat = TestKeys.Load(Cat);
        cat.Files[0].Size = 2;
        cat.Discs[0].Note = "changed";
        cat.Settings.IgnoreRules.Add("*.x");
        using (new FileStream(Path.Combine(Cat, heldOpen), FileMode.Open, FileAccess.Read, FileShare.Read))   // no delete sharing
        {
            Assert.Contains(heldOpen, Assert.ThrowsAny<IOException>(cat.Save).Message);
        }
        var (code, text) = Run("discs");                                                   // even one that only reads
        Assert.True(code == 0, text);
        Assert.Contains("it is complete now", text);
        var after = TestKeys.Load(Cat);
        Assert.Equal(IntegrityState.Ok, after.Integrity.State);
        Assert.Equal((2, "changed", "*.x"), ((int)after.Files[0].Size, after.Discs[0].Note, after.Settings.IgnoreRules.Single()));
        Assert.DoesNotContain(Directory.GetFiles(Cat), f => f.EndsWith(".tmp") || f.EndsWith(".next"));
        Ok("ignore", "add", "*.y");                                                        // the mirror is in step, or this would be refused
    }

    [Fact]
    public void What_a_save_cut_off_earlier_left_never_replaces_anything()
    {
        Ok("ignore", "add", "*.one");
        string list = Path.Combine(Cat, "catalog.hash.json"), settings = Path.Combine(Cat, "settings.json.enc");
        byte[] listBefore = File.ReadAllBytes(list), settingsBefore = File.ReadAllBytes(settings);
        Ok("ignore", "add", "*.two");
        byte[] listAfter = File.ReadAllBytes(list), settingsAfter = File.ReadAllBytes(settings);

        // the list was written, but a file it needs is damaged: nothing is touched, the old state stays
        File.WriteAllBytes(list, listBefore);
        File.WriteAllBytes(settings, settingsBefore);
        File.WriteAllBytes(list + ".next", listAfter);
        var damaged = settingsAfter.ToArray();
        damaged[^1] ^= 1;
        File.WriteAllBytes(settings + ".tmp", damaged);
        Ok("status");
        Assert.Equal(["*.one"], TestKeys.Load(Cat).Settings.IgnoreRules);

        // whole, but the catalog went on since: a save of another state
        File.WriteAllBytes(settings + ".tmp", settingsAfter);
        TestKeys.Load(Cat).Save();
        Assert.False(File.Exists(list + ".next"));
        Assert.Equal(["*.one"], TestKeys.Load(Cat).Settings.IgnoreRules);

        // a list without a valid HMAC is not a save of this catalog
        File.WriteAllText(list + ".next", Encoding.UTF8.GetString(File.ReadAllBytes(list)).Replace("\"generation\": 3", "\"generation\": 4"));
        Ok("status");
        Assert.Equal(IntegrityState.Ok, TestKeys.Load(Cat).Integrity.State);
    }
}
