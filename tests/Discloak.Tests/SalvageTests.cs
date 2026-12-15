namespace Discloak.Tests;

/// <summary>Damaged discs: the repair data of the manifest, discloak.key and disc.json (_repair), and 'restore --salvage'.</summary>
[Collection(nameof(InterruptTests))]
public class SalvageTests : IDisposable
{
    readonly TempDir tmp = new();
    public void Dispose() => tmp.Dispose();

    string Cat => tmp.File("cat");
    string Disc(int n) => tmp.File($"stg/DISC-000{n}");

    (int Code, string Text) RunIn(string catalog, params string[] args)
    {
        var output = new StringWriter();
        var stdout = Console.Out;
        Console.SetOut(output);
        try { return (Program.Main([.. args, .. args[0] == "verify" ? new[] { "--as-disc" } : [], "--catalog", catalog, "--yes"]), output.ToString()); }
        finally { Console.SetOut(stdout); }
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

    static void Flip(string path, int at, int count = 1)
    {
        var bytes = File.ReadAllBytes(path);
        for (int i = at; i < at + count; i++) bytes[i] ^= 0xFF;
        File.WriteAllBytes(path, bytes);
    }

    // ---- _repair --------------------------------------------------------------------------------------------------

    [Fact]
    public void A_disc_with_a_damaged_manifest_key_file_and_disc_json_still_gives_its_catalog_back()
    {
        var a = tmp.RandomFile("src/a.bin", 100_000, seed: 1);
        Ok("blanks", "add", "1", "--size", "1MB", "--reserve", "100KB");
        Ok("scan", tmp.File("src"), "--name", "S");
        Ok("stage", tmp.File("stg"));
        Assert.True(DiscRepair.SpaceOf(Disc(1)) <= DiscRepair.SpaceOnDisc());            // the plan kept enough room
        Assert.Contains("OK       _repair (disc.json, discloak.key, manifest.enc: intact)", Run("verify", Disc(1)).Text);

        Flip(Path.Combine(Disc(1), "manifest.enc"), at: 30_000, count: 9_000);               // 3-4 of its 17 blocks
        Flip(Path.Combine(Disc(1), "discloak.key"), at: 200);
        File.WriteAllText(Path.Combine(Disc(1), "disc.json"), "{ not json");
        var (code, text) = Run("verify", "DISC-0001", Disc(1));
        Assert.Equal(3, code);
        Assert.Contains("manifest.enc: damaged, rebuilt from here whenever it is read", text.Replace("disc.json, ", "").Replace("discloak.key, ", ""));

        Assert.Equal(0, RunIn(tmp.File("new"), "init", "--key-from", Disc(1)).Code);
        (code, text) = RunIn(tmp.File("new"), "scandisc", Disc(1));
        Assert.Equal(0, code);
        Assert.Contains("manifest.enc is damaged; it was rebuilt", text);
        Assert.Equal(0, RunIn(tmp.File("new"), "restore", tmp.File("out"), "*", "--mount", Disc(1)).Code);
        Assert.Equal(a, File.ReadAllBytes(tmp.File("out/S/a.bin")));
        // the manifest's hash in the new catalog is the one it was written with
        Assert.Equal(TestKeys.Load(Cat).Discs.Single().Manifests, TestKeys.Load(tmp.File("new")).Discs.Single().Manifests);

        File.Delete(Path.Combine(Disc(1), "discloak.key"));                              // even gone altogether
        Assert.Equal(0, RunIn(tmp.File("new2"), "init", "--key-from", Disc(1)).Code);
    }

    [Fact]
    public void A_key_file_changed_after_staging_counts_not_the_one_its_repair_data_is_for()
    {
        tmp.RandomFile("src/a.bin", 10_000);
        Ok("blanks", "add", "1", "--size", "1MB", "--reserve", "100KB");
        Ok("scan", tmp.File("src"), "--name", "S");
        Ok("stage", tmp.File("stg"));
        // as an older version's 'stage refresh' does, which does not know the repair data
        using (var keys = TestKeys.Key(Cat)) KeyFile.Create(keys, "Another-Pass-77!", TestKeys.Fast).WriteTo(Disc(1));
        Assert.NotNull(KeyFile.ReadFrom(Disc(1))!.TryUnlock("Another-Pass-77!"));
        // this version's brings both up to date
        Ok("stage", "refresh", tmp.File("stg"));
        Assert.NotNull(KeyFile.ReadFrom(Disc(1))!.TryUnlock(TestKeys.Password));
        Assert.Equal(0, Run("verify", "DISC-0001", Disc(1)).Code);
        Flip(Path.Combine(Disc(1), "discloak.key"), at: 200);
        Assert.NotNull(KeyFile.ReadFrom(Disc(1))!.TryUnlock(TestKeys.Password));
    }

    [Fact]
    public void A_file_that_fills_the_disc_goes_before_the_repair_data()
    {
        long without = DiscFormat.Room(900_000 - DiscProgram.SpaceOnDisc()), with = DiscFormat.Room(900_000 - DiscProgram.SpaceOnDisc() - DiscRepair.SpaceOnDisc());
        Assert.True(with < without - 10_000);
        tmp.RandomFile("src/a.bin", (int)(without - 5_000));
        Ok("blanks", "add", "1", "--size", "1MB", "--reserve", "100KB");
        Ok("scan", tmp.File("src"), "--name", "S");
        Ok("plan");
        var (code, text) = Run("stage", tmp.File("stg"));
        Assert.Equal(0, code);
        Assert.Contains("_repair has no repair data for manifest.enc", text);              // the two small files keep theirs
        Assert.Equal(["disc.json.par", "disc.json.repair.json", "discloak.key.par", "discloak.key.repair.json"],
                     Directory.GetFiles(Path.Combine(Disc(1), DiscRepair.FolderName)).Select(f => Path.GetFileName(f)!).Order(StringComparer.Ordinal));
        Assert.True(DiscSpace.Folder(Disc(1)) <= 1_000_000);
        Assert.Equal(0, Run("verify", "DISC-0001", Disc(1), "--deep").Code);
    }

    [Fact]
    public void A_split_begun_before_there_was_repair_data_goes_on_with_its_part_size()
    {
        TestKeys.Init(Cat);
        long oldPart = DiscFormat.Room(900_000 - DiscProgram.SpaceOnDisc());              // a whole disc, as planned up to 0.14.0
        var cat = TestKeys.Load(Cat);
        var f = new FileRecord { Root = @"C:\src", RootName = "S", RelPath = "big.bin", Size = oldPart * 2, Sha256 = new string('A', 64) };
        long size = oldPart - DiscSpace.ManifestShare(new Piece(f, 1, 2, 0, 0));
        f.Size = size * 2 + 1_000;
        f.Backups.Add(new BackupRef { Disc = "D1", At = 0, StoredSize = size, Length = size, Sha256 = f.Sha256, Part = 1, Parts = 3, PartSha256 = "B" });
        cat.Files.Add(f);
        cat.Discs.Add(new DiscRecord { Label = "D1", State = "burned" });
        for (int i = 1; i <= 2; i++) cat.Blanks.Add(new BlankDisc { Id = "B" + i, Capacity = 1_000_000, Reserve = 100_000 });
        var plan = new Archive(cat).MakePlan(programSpace: DiscProgram.SpaceOnDisc(), repairSpace: DiscRepair.SpaceOnDisc());
        Assert.Equal(2, plan.Pending.Count);
        Assert.Empty(plan.Unplaced);
    }

    [Fact]
    public void A_large_manifest_gets_repair_data_of_the_same_size()
    {
        Directory.CreateDirectory(tmp.File("d"));
        foreach (int packs in new[] { 1, 2, 4 })
        {
            File.WriteAllBytes(tmp.File("d/manifest.enc"), new byte[FileCrypto.StoredSize(packs * DiscFormat.PackData)]);
            DiscRepair.WriteFor(tmp.File("d"), "manifest.enc");
            Assert.True(DiscRepair.SpaceOf(tmp.File("d")) <= DiscRepair.SpaceOnDisc());
        }
    }

    /// <summary>Text that compresses, but not to nothing.</summary>
    static IEnumerable<string> Digits(int numbers)
    {
        var random = new Random(1);
        return Enumerable.Range(0, numbers).Select(_ => random.Next(100_000).ToString(CultureInfo.InvariantCulture));
    }

    // ---- restore --salvage ----------------------------------------------------------------------------------------

    [Fact]
    public void Salvage_keeps_a_damaged_file_with_zeros_where_it_could_not_be_read_and_says_where()
    {
        var a = tmp.RandomFile("src/a.bin", 150_000, seed: 1);
        Ok("blanks", "add", "1", "--size", "1MB", "--reserve", "100KB");
        Ok("scan", tmp.File("src"), "--name", "S");
        Ok("stage", tmp.File("stg"));
        Ok("burned", "DISC-0001");
        Damage(Disc(1), pack: 1, chunk: 2);                     // bytes 16384-24575
        Damage(Disc(1), pack: 2, chunk: 7);                     // the last chunk of pack 2 and
        File.Delete(Path.Combine(Disc(1), DiscFormat.PackPath(3)));   // all of pack 3: 122880 to the end

        var (code, text) = Run("restore", tmp.File("out"), "*", "--mount", Disc(1));
        Assert.Equal(3, code);
        Assert.Contains("(--salvage keeps what can be read)", text);
        Assert.Empty(Directory.GetFiles(tmp.File("out"), "*", SearchOption.AllDirectories));

        (code, text) = Run("restore", tmp.File("out"), "*", "--mount", Disc(1), "--salvage");
        Assert.Equal(3, code);
        Assert.Contains("DAMAGED  S/a.bin: kept as a.bin.damaged", text);
        Assert.Contains("1 failed (1 of them kept as *.damaged)", text);
        var expected = a.ToArray();
        expected.AsSpan(16_384, 8_192).Clear();
        expected.AsSpan(122_880).Clear();
        Assert.Equal(expected, File.ReadAllBytes(tmp.File("out/S/a.bin.damaged")));
        Assert.Equal([new Salvage.Hole(16_384, 24_576), new Salvage.Hole(122_880, 150_000)], Salvage.ReadReport(tmp.File("out/S/a.bin.damaged.txt")));
        Assert.Equal(2, Directory.GetFiles(tmp.File("out"), "*", SearchOption.AllDirectories).Length);   // nothing else is left
    }

    [Theory]
    [InlineData("off")]
    [InlineData("on")]
    public void Two_damaged_copies_give_the_whole_file_back(string compression)
    {
        var text1 = Encoding.ASCII.GetBytes(string.Concat(Digits(30_000)));
        Directory.CreateDirectory(tmp.File("src"));
        File.WriteAllBytes(tmp.File("src/a.txt"), text1);
        Ok("compression", "set", "--default", compression);
        Ok("copies", "set", "--default", "2");
        Ok("blanks", "add", "2", "--size", "1MB", "--reserve", "100KB");
        Ok("scan", tmp.File("src"), "--name", "S");
        Ok("stage", tmp.File("stg"), "--max-discs", "2");
        Damage(Disc(1), pack: 1, chunk: 1);
        Damage(Disc(2), pack: 1, chunk: 3);

        Assert.Equal(3, Run("restore", tmp.File("out"), "*", "--mount", Disc(1) + ";" + Disc(2)).Code);
        var (code, text) = Run("restore", tmp.File("out"), "*", "--mount", Disc(1) + ";" + Disc(2), "--salvage");
        Assert.Equal(0, code);
        Assert.Contains("put together from what is intact in 2 damaged copies", text);
        Assert.Equal(text1, File.ReadAllBytes(tmp.File("out/S/a.txt")));
        Assert.Single(Directory.GetFiles(tmp.File("out"), "*", SearchOption.AllDirectories));
    }

    [Fact]
    public void A_compressed_file_is_kept_up_to_the_damage()
    {
        var data = Encoding.ASCII.GetBytes(string.Concat(Digits(800_000)));   // 4 MB: four frames
        Directory.CreateDirectory(tmp.File("src"));
        File.WriteAllBytes(tmp.File("src/a.txt"), data);
        Ok("compression", "set", "--default", "on");
        Ok("blanks", "add", "1", "--size", "6MB", "--reserve", "100KB");
        Ok("scan", tmp.File("src"), "--name", "S");
        Ok("stage", tmp.File("stg"));
        var copy = TestKeys.Load(Cat).Files.Single().Backups.Single();
        Assert.True(copy.Compression > 0);
        Damage(Disc(1), DiscFormat.PackOf(copy.StoredSize * 3 / 4), chunk: 4);            // in the last third or so

        Assert.Equal(3, Run("restore", tmp.File("out"), "*", "--mount", Disc(1), "--salvage").Code);
        var kept = File.ReadAllBytes(tmp.File("out/S/a.txt.damaged"));
        var hole = Salvage.ReadReport(tmp.File("out/S/a.txt.damaged.txt")).Single();
        Assert.Equal(data.Length, kept.Length);
        Assert.Equal(data.Length, hole.To);
        Assert.True(hole.From >= 2 << 20, hole.ToString());                                // two whole frames at least
        Assert.Equal(data.AsSpan(0, (int)hole.From).ToArray(), kept.AsSpan(0, (int)hole.From).ToArray());
        Assert.All(kept.Skip((int)hole.From), b => Assert.Equal(0, b));
    }

    [Fact]
    public void A_split_file_is_joined_from_its_parts_as_they_are_also_over_several_runs()
    {
        var big = tmp.RandomFile("src/big.bin", 1_200_000, seed: 1);
        Ok("blanks", "add", "2", "--size", "1MB", "--reserve", "100KB");
        Ok("scan", tmp.File("src"), "--name", "S");
        Ok("stage", tmp.File("stg"), "--split", "--max-discs", "2");
        var parts = TestKeys.Load(Cat).Files.Single().Backups.OrderBy(b => b.Part).ToList();
        Assert.Equal(2, parts.Count);
        string disc1 = tmp.File("stg/" + parts[0].Disc), disc2 = tmp.File("stg/" + parts[1].Disc);
        Damage(disc2, pack: 1, chunk: 1);

        Assert.Equal(3, Run("restore", tmp.File("out"), "*", "--mount", disc2, "--salvage").Code);   // one drive: part 2 first
        Assert.False(File.Exists(tmp.File("out/S/big.bin.damaged")));
        var (code, text) = Run("restore", tmp.File("out"), "*", "--mount", disc1, "--salvage");
        Assert.Equal(3, code);
        Assert.Contains("kept as big.bin.damaged", text);

        int at = (int)parts[1].Offset + DiscFormat.ChunkSize - (int)(parts[1].At % DiscFormat.ChunkSize);
        var expected = big.ToArray();
        expected.AsSpan(at, DiscFormat.ChunkSize).Clear();
        Assert.Equal(expected, File.ReadAllBytes(tmp.File("out/S/big.bin.damaged")));
        Assert.Equal([new Salvage.Hole(at, at + DiscFormat.ChunkSize)], Salvage.ReadReport(tmp.File("out/S/big.bin.damaged.txt")));
        Assert.Equal(2, Directory.GetFiles(tmp.File("out"), "*", SearchOption.AllDirectories).Length);   // the parts are gone
    }
}
