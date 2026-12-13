namespace Discloak.Tests;

/// <summary>password change --rotate-key: a new master key for everything new; older keys stay in the ring for older discs.</summary>
[Collection(nameof(InterruptTests))]   // non-parallel: a test reads what a command prints
public class KeyRotationTests : IDisposable
{
    const string NewPw = "Rotated-Pass-2026!";
    readonly TempDir tmp = new();
    public void Dispose() => tmp.Dispose();

    static KeyRotationTests() => Environment.SetEnvironmentVariable("DISCLOAK_TEST_ROTATED_PW", NewPw);

    int Discloak(params string[] args) => Program.Main([.. args, "--catalog", TestKeys.Init(tmp.File("cat")), "--yes", "--kdf-memory", "8MiB", "--kdf-passes", "1"]);
    int AfterRotation(params string[] args) => Discloak([.. args, "--password-env", "DISCLOAK_TEST_ROTATED_PW"]);
    int In(string catalog, string passwordVar, params string[] args) =>
        Program.Main([.. args, "--catalog", tmp.File(catalog), "--password-env", passwordVar, "--yes"]);
    KeyRing Keys => KeyFile.ReadFrom(tmp.File("cat"))!.TryUnlock(NewPw)!;
    string Disc(int n) => tmp.File($"stg/DISC-000{n}");

    [Fact]
    public void Old_discs_stay_readable_new_ones_use_the_new_key_and_an_old_password_opens_only_the_old()
    {
        var a = tmp.RandomFile("src/a.bin", 50_000, seed: 1);
        Assert.Equal(0, Discloak("blanks", "add", "2", "--size", "1MB", "--reserve", "100KB"));
        Assert.Equal(0, Discloak("scan", tmp.File("src"), "--name", "S"));
        Assert.Equal(0, Discloak("stage", tmp.File("stg"), "--with-catalog"));
        Assert.Equal(0, Discloak("burned", "DISC-0001"));
        Assert.Equal(0, Discloak("recovery-key", "create"));
        string oldKey = TestKeys.Key(tmp.File("cat")).KeyId;
        var disc1KeyFile = File.ReadAllText(KeyFile.PathIn(Disc(1)));

        // rotate: new password, new master key, the catalog re-encrypted with it, a new recovery key
        Environment.SetEnvironmentVariable("DISCLOAK_NEW_PASSWORD", NewPw);
        try { Assert.Equal(0, Discloak("password", "change", "--rotate-key")); }
        finally { Environment.SetEnvironmentVariable("DISCLOAK_NEW_PASSWORD", null); }
        Assert.Equal(1, Discloak("status"));                                                  // the old password is gone
        using var keys = Keys;
        Assert.Equal(2, keys.All.Count);
        Assert.Equal(oldKey, keys.All[0].KeyId);
        Assert.NotEqual(oldKey, keys.KeyId);
        Assert.Equal(keys.KeyId, JsonStore.ReadObject<IntegrityManifest>(Path.Combine(tmp.File("cat"), Catalog.IntegrityFile))!.KeyId);
        Assert.Equal(keys.KeyId, FileCrypto.KeyIdOf(Path.Combine(tmp.File("cat"), "files.000.jsonl.enc")));
        Assert.Equal(0, AfterRotation("catalog", "history"));                            // versions from before (old key) still check out
        Assert.All(Catalog.ListHistory(tmp.File("cat")), id => Assert.Empty(Catalog.VerifySnapshot(tmp.File("cat"), id, keys)));

        // a new disc uses the new key; the old one is still verified and restored through the ring
        var b = tmp.RandomFile("src/b.bin", 50_000, seed: 2);
        Assert.Equal(0, AfterRotation("scan", tmp.File("src"), "--name", "S"));
        Assert.Equal(0, AfterRotation("stage", tmp.File("stg")));
        Assert.Equal(keys.KeyId, DiscFormat.KeyIdOf(Path.Combine(Disc(2), DiscFormat.PackPath(1))));
        Assert.Equal(oldKey, DiscFormat.KeyIdOf(Path.Combine(Disc(1), DiscFormat.PackPath(1))));
        Assert.Equal(0, AfterRotation("verify", "DISC-0001", Disc(1), "--deep"));
        Assert.Equal(0, AfterRotation("burned", "DISC-0002"));
        Assert.Equal(0, AfterRotation("restore", tmp.File("out"), "*", "--mount", Disc(1) + ";" + Disc(2)));
        Assert.Equal(a, File.ReadAllBytes(tmp.File("out/S/a.bin")));
        Assert.Equal(b, File.ReadAllBytes(tmp.File("out/S/b.bin")));

        // what each disc's discloak.key opens: the old disc only the old key (old password), the new one both (new password)
        Assert.Equal([oldKey], KeyFile.ReadFrom(Disc(1))!.TryUnlock(TestKeys.Password)!.All.Select(k => k.KeyId));
        Assert.Null(KeyFile.ReadFrom(Disc(2))!.TryUnlock(TestKeys.Password));
        Assert.Equal(2, KeyFile.ReadFrom(Disc(2))!.TryUnlock(NewPw)!.All.Count);
        Assert.Equal(disc1KeyFile, File.ReadAllText(KeyFile.PathIn(Disc(1))));               // burned discs never change

        // a leaked old password + the old disc: a catalog that reads the old disc, not the new one
        Assert.Equal(0, In("leak", "DISCLOAK_PASSWORD", "init", "--key-from", Disc(1)));
        Assert.Equal(0, In("leak", "DISCLOAK_PASSWORD", "scandisc", Disc(1)));
        Assert.Equal(1, In("leak", "DISCLOAK_PASSWORD", "scandisc", Disc(2)));
        // the newest password + the newest disc: everything
        Assert.Equal(0, In("found", "DISCLOAK_TEST_ROTATED_PW", "init", "--key-from", Disc(2)));
        Assert.Equal(0, In("found", "DISCLOAK_TEST_ROTATED_PW", "scandisc", Disc(1)));
        Assert.Equal(0, In("found", "DISCLOAK_TEST_ROTATED_PW", "scandisc", Disc(2)));
    }

    void Rotate()
    {
        Environment.SetEnvironmentVariable("DISCLOAK_NEW_PASSWORD", NewPw);
        try { Assert.Equal(0, Discloak("password", "change", "--rotate-key")); }
        finally { Environment.SetEnvironmentVariable("DISCLOAK_NEW_PASSWORD", null); }
    }

    static List<string?> KeysOfPacks(string disc) => TestKeys.Packs(disc).Select(p => DiscFormat.KeyIdOf(Path.Combine(disc, p))).ToList();

    static void CopyOver(string from, string to)
    {
        foreach (string f in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
        {
            string dst = Path.Combine(to, Path.GetRelativePath(from, f));
            Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
            File.Copy(f, dst, overwrite: true);
        }
    }

    [Fact]
    public void After_a_rotation_a_session_on_an_old_disc_uses_the_new_key_and_the_old_password_does_not_open_it()
    {
        var a = tmp.RandomFile("src/a.bin", 50_000, seed: 1);
        Assert.Equal(0, Discloak("blanks", "add", "1", "--size", "1300KB", "--reserve", "100KB"));
        Assert.Equal(0, Discloak("scan", tmp.File("src"), "--name", "S"));
        Assert.Equal(0, Discloak("stage", tmp.File("stg")));
        Assert.Equal(0, Discloak("burned", "DISC-0001"));
        string oldKey = TestKeys.Key(tmp.File("cat")).KeyId;
        CopyOver(Disc(1), tmp.File("before"));
        Rotate();
        string newKey = Keys.KeyId;

        var later = tmp.RandomFile("src/later.bin", 20_000, seed: 3);
        Assert.Equal(0, AfterRotation("scan", tmp.File("src"), "--name", "S"));
        Assert.Equal(0, AfterRotation("stage", tmp.File("stg"), "--append", "DISC-0001"));
        string session = tmp.File("stg/DISC-0001.s2");
        Assert.Equal([newKey], KeysOfPacks(session));
        Assert.Equal(newKey, FileCrypto.KeyIdOf(Path.Combine(session, DiscFiles.ManifestFor(2))));
        Assert.Equal(newKey, DiscFiles.ReadInfo(session)!.KeyId);

        // the disc without the staged session still names the old key: no problem
        var output = new StringWriter();
        var stdout = Console.Out;
        Console.SetOut(output);
        try { AfterRotation("verify", "DISC-0001", Disc(1)); }
        finally { Console.SetOut(stdout); }
        Assert.Contains("OK       disc.json", output.ToString());

        // taken back, the disc is what it was
        Assert.Equal(0, AfterRotation("discard", "DISC-0001"));
        Assert.Equal(oldKey, Catalog.Load(tmp.File("cat"), "test", Keys).Discs.Single().KeyId);
        Directory.Delete(session, true);
        Assert.Equal(0, AfterRotation("stage", tmp.File("stg"), "--append", "DISC-0001"));

        // burned: packs of both keys on one disc, read as one
        CopyOver(session, Disc(1));
        Assert.Equal([oldKey, newKey], KeysOfPacks(Disc(1)));
        Assert.Equal(0, AfterRotation("burned", "DISC-0001"));
        Assert.Equal(0, AfterRotation("verify", "DISC-0001", Disc(1), "--deep"));
        Assert.Equal(0, AfterRotation("restore", tmp.File("out"), "*", "--mount", Disc(1)));
        Assert.Equal(a, File.ReadAllBytes(tmp.File("out/S/a.bin")));
        Assert.Equal(later, File.ReadAllBytes(tmp.File("out/S/later.bin")));

        // the leaked old password (the key file of the first session is still on the disc) does not open what came later
        Assert.Equal(0, In("leak", "DISCLOAK_PASSWORD", "init", "--key-from", tmp.File("before")));
        using (var leaked = TestKeys.Key(tmp.File("leak")))
        {
            Assert.Throws<InvalidDataException>(() => new PackReader(Disc(1), leaked).Open(DiscFormat.PackData, 10).ReadExactly(new byte[10]));
            Assert.Throws<UserException>(() => DiscFiles.ReadManifest(Disc(1), leaked));
        }
        // the new one opens all of it, from the disc alone
        Assert.Equal(0, In("found", "DISCLOAK_TEST_ROTATED_PW", "init", "--key-from", Disc(1)));
        Assert.Equal(0, In("found", "DISCLOAK_TEST_ROTATED_PW", "scandisc", Disc(1)));
        Assert.Equal(2, Catalog.Load(tmp.File("found"), "test", KeyFile.ReadFrom(tmp.File("found"))!.TryUnlock(NewPw)!).Files.Count);
    }

    [Fact]
    public void Restage_after_a_rotation_rebuilds_with_the_new_key_and_says_which_packs_it_took_over_with_the_old()
    {
        tmp.RandomFile("src/a.bin", 150_000, seed: 1);
        Assert.Equal(0, Discloak("blanks", "add", "1", "--size", "1300KB", "--reserve", "100KB"));
        Assert.Equal(0, Discloak("scan", tmp.File("src"), "--name", "S"));
        Assert.Equal(0, Discloak("stage", tmp.File("stg")));
        Assert.Equal(0, Discloak("burned", "DISC-0001"));
        string oldKey = TestKeys.Key(tmp.File("cat")).KeyId;
        Rotate();
        string newKey = Keys.KeyId;

        // one pack of the old disc is gone: the other two are taken over
        File.Delete(Path.Combine(Disc(1), DiscFormat.PackPath(2)));
        Assert.Equal(0, AfterRotation("restage", "DISC-0001", tmp.File("mixed"), "--from", Disc(1)));
        Assert.Equal([oldKey, newKey, oldKey], KeysOfPacks(tmp.File("mixed/DISC-0001")));
        Assert.Equal(0, AfterRotation("verify", "DISC-0001", tmp.File("mixed/DISC-0001"), "--deep"));

        Assert.Equal(0, AfterRotation("restage", "DISC-0001", tmp.File("re")));
        Assert.Equal([newKey, newKey, newKey], KeysOfPacks(tmp.File("re/DISC-0001")));
        Assert.Equal(newKey, DiscFiles.ReadInfo(tmp.File("re/DISC-0001"))!.KeyId);
        Assert.Equal(0, AfterRotation("verify", "DISC-0001", tmp.File("re/DISC-0001"), "--deep"));
        Assert.Throws<UserException>(() => DiscFiles.ReadManifest(tmp.File("re/DISC-0001"), KeyFile.ReadFrom(Disc(1))!.TryUnlock(TestKeys.Password)!));
    }

    [Fact]
    public void A_broken_catalog_is_not_rotated()
    {
        Assert.Equal(0, Discloak("blanks", "add", "1", "--size", "1MB"));
        var bytes = File.ReadAllBytes(Path.Combine(tmp.File("cat"), "blanks.jsonl.enc"));
        bytes[^3] ^= 1;
        File.WriteAllBytes(Path.Combine(tmp.File("cat"), "blanks.jsonl.enc"), bytes);

        Environment.SetEnvironmentVariable("DISCLOAK_NEW_PASSWORD", NewPw);
        try { Assert.Equal(1, Discloak("password", "change", "--rotate-key")); }
        finally { Environment.SetEnvironmentVariable("DISCLOAK_NEW_PASSWORD", null); }
        Assert.Single(TestKeys.Key(tmp.File("cat")).All);                                // nothing changed: old password, one key
    }
}
