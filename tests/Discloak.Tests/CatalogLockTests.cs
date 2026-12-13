using System.Diagnostics;

namespace Discloak.Tests;

/// <summary>
/// Two commands on one catalog at once (catalog.lock and the save counter), a catalog whose discloak.key is gone, and
/// saves that fail half-way.
/// </summary>
[Collection(nameof(InterruptTests))]
public class CatalogLockTests : IDisposable
{
    readonly TempDir tmp = new();
    public void Dispose() => tmp.Dispose();

    string Cat => tmp.File("cat");
    int Discloak(params string[] args) => In(TestKeys.Init(Cat), args);
    static int In(string catalog, params string[] args) =>
        Program.Main([.. args, .. args[0] == "verify" ? new[] { "--as-disc" } : [], "--catalog", catalog, "--yes", "--kdf-memory", "8MiB", "--kdf-passes", "1"]);

    (int Code, string Text) Run(Func<int> command)
    {
        var output = new StringWriter();
        var (stdout, stderr) = (Console.Out, Console.Error);
        Console.SetOut(output);
        Console.SetError(output);
        try { return (command(), output.ToString()); }
        finally { Console.SetOut(stdout); Console.SetError(stderr); }
    }

    /// <summary>A command running beside the test (its output is the console's meanwhile).</summary>
    sealed class Beside
    {
        readonly Thread thread;
        (int Code, string Text) result;
        public Beside(Func<(int, string)> run) { thread = new Thread(() => result = run()); thread.Start(); }
        public bool EndsWithin(int ms) => thread.Join(ms);
        public (int Code, string Text) Result { get { thread.Join(); return result; } }
    }

    Catalog Load() => TestKeys.Load(Cat);

    // ---- one command at a time ------------------------------------------------------------------------------------

    [Fact]
    public void While_one_command_changes_the_catalog_another_one_is_refused_and_reading_goes_on()
    {
        Assert.Equal(0, Discloak("ignore", "add", "*.tmp"));
        using (CatalogLock.Take(Cat, "scan"))
        {
            var (code, text) = Run(() => Discloak("ignore", "add", "*.bak"));
            Assert.Equal(1, code);
            Assert.Contains("'scan' (process " + Environment.ProcessId, text);
            foreach (string[] changing in new string[][] { ["scan"], ["stage", tmp.File("stg")], ["settings", "set", "currency", "EUR"], ["purge"], ["init"],
                                                           ["password", "change"], ["recovery-key", "create"], ["catalog", "rollback", "x"], ["catalog", "mirror", "sync"],
                                                           ["catalog", "backup", "restore", tmp.File("b")] })
                Assert.Contains("is being changed by another command", Run(() => Discloak(changing)).Text);
            foreach (string[] reading in new string[][] { ["status"], ["discs"], ["ignore", "list"], ["settings"], ["password", "check"], ["catalog", "check"],
                                                          ["catalog", "history"], ["catalog", "export", tmp.File("export")] })
                Assert.Equal(0, Discloak(reading));
        }
        Assert.Equal(["*.tmp"], Load().Settings.IgnoreRules);
        Assert.False(File.Exists(Path.Combine(Cat, CatalogLock.FileName)));   // nothing is left behind
        Assert.Equal(0, Discloak("ignore", "add", "*.bak"));
    }

    [Fact]
    public void Commands_started_at_the_same_time_never_lose_each_other_s_changes()
    {
        TestKeys.Init(Cat);
        int refused = 0;
        Parallel.For(0, 6, new ParallelOptions { MaxDegreeOfParallelism = 6 }, i =>
        {
            for (int n = 0; n < 200; n++)
            {
                using var held = CatalogLock.TryTake(Cat, "test " + i);
                if (held == null) { Interlocked.Increment(ref refused); Thread.Sleep(10); continue; }
                var cat = Load();
                cat.Settings.IgnoreRules.Add("rule" + i);
                cat.Save();
                return;
            }
            Assert.Fail("never got the lock");
        });
        Assert.Equal(Enumerable.Range(0, 6).Select(i => "rule" + i), Load().Settings.IgnoreRules.Order());
        Assert.True(refused > 0);
    }

    [Fact]
    public void A_save_never_goes_over_changes_the_command_has_not_read()
    {
        Assert.Equal(0, Discloak("ignore", "add", "*.tmp"));
        var first = Load();
        var second = Load();
        second.Settings.IgnoreRules.Add("*.bak");
        second.Save();
        second.Settings.IgnoreRules.Add("*.old");
        second.Save();                                          // its own saves do not count as somebody else's
        first.Settings.Currency = "EUR";
        Assert.Contains("was changed while this command ran", Assert.Throws<UserException>(first.Save).Message);
        Assert.Equal(["*.tmp", "*.bak", "*.old"], Load().Settings.IgnoreRules);
        Assert.Equal(IntegrityState.Ok, Load().Integrity.State);
    }

    [Fact]
    public void A_folder_made_only_for_a_command_that_failed_is_removed_again()
    {
        Environment.SetEnvironmentVariable("DISCLOAK_TEST_WEAK_PW", "weak");
        Assert.Equal(1, In(tmp.File("new"), "init", "--password-env", "DISCLOAK_TEST_WEAK_PW"));
        Assert.False(Directory.Exists(tmp.File("new")));
        Assert.Equal(1, In(tmp.File("new"), "scan", tmp.Path));   // no catalog: nothing is created for it either
        Assert.False(Directory.Exists(tmp.File("new")));
    }

    void Staged()
    {
        tmp.RandomFile("src/a.bin", 100_000, seed: 1);
        Assert.Equal(0, Discloak("blanks", "add", "2", "--size", "1MB", "--reserve", "100KB"));
        Assert.Equal(0, Discloak("scan", tmp.File("src"), "--name", "S"));
        Assert.Equal(0, Discloak("stage", tmp.File("stg")));
    }

    static void Damage(string path)
    {
        var bytes = File.ReadAllBytes(path);
        bytes[5_000] ^= 1;
        File.WriteAllBytes(path, bytes);
    }

    [Fact]
    public void Verify_waits_for_a_command_that_changes_the_catalog_and_records_into_what_it_left()
    {
        Staged();
        Assert.Equal(0, Discloak("burned", "DISC-0001"));
        string disc = tmp.File("stg/DISC-0001");
        Damage(Path.Combine(disc, DiscFormat.PackPath(2)));

        // another command holds the catalog while the disc is read, and saves before it ends
        var held = CatalogLock.Take(Cat, "scan");
        var other = Load();
        var verify = new Beside(() => Run(() => Discloak("verify", "DISC-0001", disc)));
        Assert.False(verify.EndsWithin(1_500));                      // it has read the disc (100 KB) and waits
        other.Settings.IgnoreRules.Add("*.bak");
        other.Save();
        held.Dispose();
        var (code, text) = verify.Result;

        Assert.Equal(3, code);
        Assert.Contains("Waiting to record this in the catalog: it is being changed by 'scan'", text);
        var cat = Load();
        Assert.Equal(["*.bak"], cat.Settings.IgnoreRules);                      // what the other command saved stays
        Assert.True(cat.Files.Single().Backups.Single().IsDamaged);             // and what verify found is there too
    }

    [Fact]
    public void Verify_stopped_while_it_waits_or_of_a_disc_changed_meanwhile_says_that_nothing_was_recorded()
    {
        Staged();
        string disc = tmp.File("stg/DISC-0001");
        using (CatalogLock.Take(Cat, "scan"))
        {
            var verify = new Beside(() => Run(() => Discloak("verify", "DISC-0001", disc, "--mark-burned")));
            Assert.False(verify.EndsWithin(1_500));
            Interrupt.Request();
            Assert.Equal(Interrupt.ExitCode, verify.Result.Code);
            Assert.Contains("NOT RECORDED", verify.Result.Text);
        }
        Assert.Equal("staged", Load().Discs.Single().State);

        var held = CatalogLock.Take(Cat, "discard");
        var second = new Beside(() => Run(() => Discloak("verify", "DISC-0001", disc, "--mark-burned")));
        Assert.False(second.EndsWithin(1_500));
        var cat = Load();
        foreach (var f in cat.Files) f.Backups.Clear();
        cat.Discs.Clear();
        cat.Save();
        held.Dispose();
        Assert.Equal(1, second.Result.Code);
        Assert.Contains("NOT RECORDED in the catalog: DISC-0001 itself was changed", second.Result.Text);
        Assert.Empty(Load().Discs);
    }

    // ---- discloak.key is gone -------------------------------------------------------------------------------------

    [Fact]
    public void A_catalog_without_its_key_is_never_created_over_and_gets_the_key_back_from_a_disc()
    {
        Staged();
        string disc = tmp.File("stg/DISC-0001"), key = KeyFile.PathIn(Cat);
        byte[] keyBytes = File.ReadAllBytes(key);
        string keyId = KeyFile.ReadFrom(Cat)!.KeyId;
        File.Delete(key);
        var before = Snapshot();

        Assert.Equal(CatalogKind.KeyMissing, Catalog.Detect(Cat));
        foreach (string[] args in new string[][] { ["init"], ["status"], ["scan"], ["password", "change"], ["catalog", "check"] })
        {
            var (code, text) = Run(() => In(Cat, args));
            Assert.Equal(1, code);
            Assert.Contains("has lost its discloak.key", text);
            Assert.Contains(keyId, text);
        }
        Assert.Equal(before, Snapshot());

        // the key of another catalog is not it
        TestKeys.Init(tmp.File("other"));
        var (wrong, why) = Run(() => In(Cat, "init", "--key-from", tmp.File("other")));
        Assert.Equal(1, wrong);
        Assert.Contains("does not open the catalog", why);
        Assert.Equal(before, Snapshot());

        Assert.Equal(0, In(Cat, "init", "--key-from", disc));
        Assert.Equal(keyBytes, File.ReadAllBytes(key));
        Assert.Equal("DISC-0001", Load().Discs.Single().Label);
        Assert.Equal(0, Discloak("status"));
    }

    string[] Snapshot() => Directory.GetFiles(Cat, "*", SearchOption.AllDirectories).Order().Select(p => p + " " + Hashing.HashFile(p)).ToArray();

    [Fact]
    public void A_mirrored_catalog_without_its_key_is_pointed_to_the_mirror()
    {
        Assert.Equal(0, Discloak("ignore", "add", "*.tmp"));
        Assert.Equal(0, Discloak("settings", "set", "mirror", tmp.File("mirror")));
        File.Delete(KeyFile.PathIn(Cat));
        Assert.Contains("catalog mirror restore", Run(() => In(Cat, "status")).Text);
        Assert.Equal(0, In(Cat, "catalog", "mirror", "restore"));
        Assert.Equal(["*.tmp"], Load().Settings.IgnoreRules);
    }

    // ---- saves ----------------------------------------------------------------------------------------------------

    [Fact]
    public void A_save_that_cannot_write_everything_leaves_the_catalog_as_it_was()
    {
        Assert.Equal(0, Discloak("ignore", "add", "*.tmp"));
        var cat = Load();
        cat.Files.Add(new FileRecord { Root = @"C:\src", RootName = "S", RelPath = "a", Sha256 = "AB" });
        cat.Settings.IgnoreRules.Add("*.bak");
        string blocked = Path.Combine(Cat, "settings.json.enc.tmp");     // the last file it writes
        Directory.CreateDirectory(blocked);
        Assert.ThrowsAny<Exception>(cat.Save);
        Assert.Empty(Directory.GetFiles(Cat, "*.tmp"));
        Assert.Equal(IntegrityState.Ok, Load().Integrity.State);
        Assert.Empty(Load().Files);
        Assert.Equal(["*.tmp"], Load().Settings.IgnoreRules);

        Directory.Delete(blocked);
        cat.Save();                                                      // and it can be tried again
        Assert.Single(Load().Files);
    }

    [Fact]
    public void A_file_another_program_has_open_for_a_moment_does_not_fail_the_save()
    {
        Assert.Equal(0, Discloak("ignore", "add", "*.tmp"));
        var cat = Load();
        cat.Settings.IgnoreRules.Add("*.bak");
        var open = new FileStream(Path.Combine(Cat, "settings.json.enc"), FileMode.Open, FileAccess.Read, FileShare.Read);
        _ = Task.Delay(700).ContinueWith(_ => open.Dispose());
        var watch = Stopwatch.StartNew();
        cat.Save();
        Assert.InRange(watch.Elapsed.TotalSeconds, 0.5, 9);
        Assert.Equal(["*.tmp", "*.bak"], Load().Settings.IgnoreRules);
    }
}
