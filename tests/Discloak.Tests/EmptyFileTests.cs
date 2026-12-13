namespace Discloak.Tests;

/// <summary>
/// Empty files take no bytes, so the copy stored after one starts at the same position of the disc's data stream: both
/// must stay known, everywhere a disc's copies are listed (Place).
/// </summary>
[Collection(nameof(InterruptTests))]
public class EmptyFileTests : IDisposable
{
    readonly TempDir tmp = new();
    public void Dispose() => tmp.Dispose();

    string Cat => tmp.File("cat");
    int Discloak(params string[] args) => In(TestKeys.Init(Cat), args);
    static int In(string catalog, params string[] args) =>
        Program.Main([.. args, .. args[0] == "verify" ? new[] { "--as-disc" } : [], "--catalog", catalog, "--yes"]);

    (int Code, string Text) Run(params string[] args)
    {
        var output = new StringWriter();
        var stdout = Console.Out;
        Console.SetOut(output);
        try { return (Discloak(args), output.ToString()); }
        finally { Console.SetOut(stdout); }
    }

    void Empty(string rel)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(tmp.File(rel))!);
        File.WriteAllBytes(tmp.File(rel), []);
    }

    /// <summary>a (empty), b, c on DISC-0001, in this order: a and b start at position 0.</summary>
    (byte[] B, byte[] C) Stage()
    {
        Empty("src/a.txt");
        var b = tmp.RandomFile("src/b.bin", 30_000, seed: 1);
        var c = tmp.RandomFile("src/c.bin", 70_000, seed: 2);
        Assert.Equal(0, Discloak("settings", "set", "packing", "sequential"));
        Assert.Equal(0, Discloak("blanks", "add", "2", "--size", "1MB", "--reserve", "100KB"));
        Assert.Equal(0, Discloak("scan", tmp.File("src"), "--name", "S"));
        Assert.Equal(0, Discloak("stage", tmp.File("stg")));
        var copies = TestKeys.Load(Cat).Files.OrderBy(f => f.RelPath).Select(f => f.Backups.Single()).ToList();
        Assert.Equal(copies[0].At, copies[1].At);   // what this is all about
        return (b, c);
    }

    void AssertRestores(string catalog, string disc, string to, byte[] b, byte[] c)
    {
        Assert.Equal(0, In(catalog, "restore", tmp.File(to), "*", "--mount", disc));
        Assert.Empty(File.ReadAllBytes(tmp.File(to + "/S/a.txt")));
        Assert.Equal(b, File.ReadAllBytes(tmp.File(to + "/S/b.bin")));
        Assert.Equal(c, File.ReadAllBytes(tmp.File(to + "/S/c.bin")));
    }

    [Fact]
    public void A_disc_with_an_empty_file_verifies_every_file_and_comes_back_from_its_own_manifest()
    {
        var (b, c) = Stage();
        string disc = tmp.File("stg/DISC-0001");
        var (code, text) = Run("verify", "DISC-0001", disc, "--deep", "--mark-burned");
        Assert.Equal(0, code);
        Assert.Contains("list the 3 file(s)", text);
        Assert.Contains("OK       S/a.txt", text);
        Assert.Contains("OK       S/b.bin", text);
        Assert.Contains("3 of 3 file(s) checked intact", text);

        Assert.Equal(0, In(tmp.File("cat2"), "init", "--key-from", disc));
        Assert.Equal(0, In(tmp.File("cat2"), "scandisc", disc));
        Assert.Equal(3, TestKeys.Load(tmp.File("cat2")).Files.Count);
        AssertRestores(tmp.File("cat2"), disc, "out", b, c);
    }

    [Fact]
    public void Restage_without_the_old_disc_rebuilds_the_file_after_an_empty_one()
    {
        var (b, c) = Stage();
        Assert.Equal(0, Discloak("burned", "DISC-0001"));
        Assert.Equal(0, Discloak("lost", "DISC-0001"));
        Assert.Equal(0, Discloak("restage", "DISC-0001", tmp.File("re")));
        string disc = tmp.File("re/DISC-0001");
        Assert.Equal(3, TestKeys.Load(Cat).Discs.Single().FileCount);
        Assert.Equal(0, Discloak("verify", "DISC-0001", disc, "--deep"));
        AssertRestores(Cat, disc, "out", b, c);
    }

    [Fact]
    public void A_file_that_cannot_be_rebuilt_leaves_the_empty_one_at_its_place_alone()
    {
        Stage();
        Assert.Equal(0, Discloak("burned", "DISC-0001"));
        File.Delete(tmp.File("src/b.bin"));
        Assert.Equal(0, Discloak("restage", "DISC-0001", tmp.File("re"), "--allow-partial"));
        var files = TestKeys.Load(Cat).Files.ToDictionary(f => f.RelPath);
        Assert.Single(files["a.txt"].Backups);
        Assert.Empty(files["b.bin"].Backups);
        Assert.Single(files["c.bin"].Backups);
    }

    [Fact]
    public void Verify_deep_finds_a_disc_that_an_older_restage_rebuilt_without_the_file()
    {
        // up to 0.13.0, restage left zeros where b lies and wrote the pack's hash into the catalog
        Stage();
        string disc = tmp.File("stg/DISC-0001");
        var cat = TestKeys.Load(Cat);
        string pack = Path.Combine(disc, DiscFormat.PackPath(1));
        byte[] plain = new byte[DiscFormat.PackData];
        using (var reader = new PackReader(disc, cat.Keys!))
        using (var all = reader.Open(0, plain.Length)) all.ReadExactly(plain);
        plain.AsSpan(0, 30_000).Clear();
        File.Delete(pack);
        using (var writer = new PackWriter(disc, 1, cat.Keys!.Current))
        {
            writer.Write(plain);
            cat.Discs.Single().Packs[0] = writer.Written.Single().Sha256;
        }
        cat.Save();

        var (code, text) = Run("verify", "DISC-0001", disc, "--deep");
        Assert.Equal(3, code);
        Assert.Contains("DAMAGED  S/b.bin", text);
        var files = TestKeys.Load(Cat).Files.ToDictionary(f => f.RelPath);
        Assert.True(files["b.bin"].Backups.Single().DamagedAsStaged);
        Assert.False(files["a.txt"].Backups.Single().IsDamaged);   // the empty file at the same position is fine
    }

    [Fact]
    public void A_disc_is_not_staged_for_empty_files_alone()
    {
        Empty("src/a.txt");
        Assert.Equal(0, Discloak("blanks", "add", "1", "--size", "1MB", "--reserve", "100KB"));
        Assert.Equal(0, Discloak("scan", tmp.File("src"), "--name", "S"));
        var (code, text) = Run("stage", tmp.File("stg"));
        Assert.Equal(2, code);
        Assert.Contains("only 1 empty file(s)", text);
        Assert.Single(TestKeys.Load(Cat).Blanks);

        // they come along with the next file that has data - and not if that one cannot be stored after all
        var b = tmp.RandomFile("src/b.bin", 1_000);
        Assert.Equal(0, Discloak("scan", tmp.File("src"), "--name", "S"));
        File.Delete(tmp.File("src/b.bin"));
        Assert.Equal(0, Discloak("stage", tmp.File("stg")) & ~2);   // nothing could be staged: no crash
        Assert.Empty(TestKeys.Load(Cat).Discs);
        Assert.All(TestKeys.Load(Cat).Files, f => Assert.Empty(f.Backups));
        File.WriteAllBytes(tmp.File("src/b.bin"), b);
        Assert.Equal(0, Discloak("scan", tmp.File("src"), "--name", "S"));
        Assert.Equal(0, Discloak("stage", tmp.File("stg")));
        Assert.Equal(2, TestKeys.Load(Cat).Discs.Single().FileCount);

        // an appended session the same
        Assert.Equal(0, Discloak("burned", "DISC-0001"));
        Empty("src/second-empty.txt");                               // a duplicate of a.txt: only linked
        Assert.Equal(0, Discloak("scan", tmp.File("src"), "--name", "S"));
        Assert.Equal(0, Discloak("stage", tmp.File("stg"), "--append", "DISC-0001"));
        Assert.Equal(1, TestKeys.Load(Cat).Discs.Single().Sessions);
    }

    [Fact]
    public void An_empty_file_right_at_the_end_of_a_pack_names_no_pack_that_is_not_there()
    {
        tmp.RandomFile("src/a.bin", (int)DiscFormat.PackData, seed: 1);   // fills pack 1 exactly
        Empty("src/b.txt");
        Assert.Equal(0, Discloak("settings", "set", "packing", "sequential"));
        Assert.Equal(0, Discloak("blanks", "add", "1", "--size", "1MB", "--reserve", "100KB"));
        Assert.Equal(0, Discloak("scan", tmp.File("src"), "--name", "S"));
        Assert.Equal(0, Discloak("stage", tmp.File("stg")));
        string disc = tmp.File("stg/DISC-0001");
        Assert.Single(TestKeys.Packs(disc));
        Assert.Equal(0, Discloak("verify", "DISC-0001", disc, "--deep"));
        Assert.Equal(0, In(tmp.File("cat2"), "init", "--key-from", disc));
        Assert.Equal(0, In(tmp.File("cat2"), "scandisc", disc));
        Assert.Single(TestKeys.Load(tmp.File("cat2")).Discs.Single().Packs);
    }
}
