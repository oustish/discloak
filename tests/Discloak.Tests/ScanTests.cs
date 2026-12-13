using System.Diagnostics;

namespace Discloak.Tests;

/// <summary>What scan and stage say about files they did not take: changed behind the time stamp, unreadable, links.</summary>
[Collection(nameof(InterruptTests))]
public class ScanTests : IDisposable
{
    readonly TempDir tmp = new();
    public void Dispose() => tmp.Dispose();

    string Cat => tmp.File("cat");

    (int Code, string Text) Run(params string[] args)
    {
        TestKeys.Init(Cat);
        var output = new StringWriter();
        var stdout = Console.Out;
        Console.SetOut(output);
        try { return (Program.Main([.. args, "--catalog", Cat, "--yes"]), output.ToString()); }
        finally { Console.SetOut(stdout); }
    }

    void Ok(params string[] args) => Assert.Equal(0, Run(args).Code);

    /// <summary>Other bytes in a file, its size and time as they were.</summary>
    byte[] ChangeSilently(string rel, int seed)
    {
        string path = tmp.File(rel);
        var time = File.GetLastWriteTimeUtc(path);
        var data = tmp.RandomFile(rel, (int)new FileInfo(path).Length, seed);
        File.SetLastWriteTimeUtc(path, time);
        return data;
    }

    [Fact]
    public void A_file_changed_behind_its_time_stamp_is_read_again_by_the_next_scan_and_named()
    {
        tmp.RandomFile("src/a.bin", 10_000, seed: 1);
        tmp.RandomFile("src/b.bin", 10_000, seed: 2);
        Ok("blanks", "add", "3", "--size", "1MB", "--reserve", "100KB");
        Ok("scan", tmp.File("src"), "--name", "S");
        var changed = ChangeSilently("src/a.bin", seed: 3);

        var (code, text) = Run("stage", tmp.File("stg"));
        Assert.Equal(2, code);                                                     // b is staged, a is not
        Assert.Contains("S/a.bin: its content is not what 'scan' read", text);
        Assert.Contains("1 planned file(s) were left out", text);
        Assert.Equal(["b.bin"], TestKeys.Load(Cat).Files.Where(f => f.Backups.Count > 0).Select(f => f.RelPath));

        (code, text) = Run("scan");                                                // no --full needed
        Assert.Equal(0, code);
        Assert.Contains("1 file(s) have other content than before, although their size and time did not change", text);
        Assert.Contains("S/a.bin", text);
        Assert.DoesNotContain("S/b.bin", text);
        Assert.DoesNotContain("WARNING", Run("scan").Text);                        // once

        Ok("stage", tmp.File("stg"));
        Ok("restore", tmp.File("out"), "a.bin", "--mount", tmp.File("stg/DISC-0002"));
        Assert.Equal(changed, File.ReadAllBytes(tmp.File("out/S/a.bin")));
    }

    [Fact]
    public void What_the_next_scan_has_to_read_again_is_remembered_also_when_nothing_was_staged()
    {
        tmp.RandomFile("src/a.bin", 10_000, seed: 1);
        Ok("blanks", "add", "1", "--size", "1MB", "--reserve", "100KB");
        Ok("scan", tmp.File("src"), "--name", "S");
        ChangeSilently("src/a.bin", seed: 3);
        Assert.Equal(2, Run("stage", tmp.File("stg")).Code);
        var cat = TestKeys.Load(Cat);
        Assert.True(cat.Files.Single().Reread);
        Assert.Empty(cat.Discs);
        Assert.Single(cat.Blanks);
        Ok("scan");
        Assert.False(TestKeys.Load(Cat).Files.Single().Reread);
        Ok("stage", tmp.File("stg"));
        Assert.Equal("DISC-0001", TestKeys.Load(Cat).Discs.Single().Label);        // the number was not used up
    }

    [Fact]
    public void A_full_scan_names_files_changed_behind_their_time_stamp_but_not_ordinary_changes()
    {
        tmp.RandomFile("src/silent.bin", 1_000, seed: 1);
        tmp.RandomFile("src/edited.bin", 1_000, seed: 2);
        Ok("scan", tmp.File("src"), "--name", "S");
        ChangeSilently("src/silent.bin", seed: 3);
        tmp.RandomFile("src/edited.bin", 1_000, seed: 4);
        File.SetLastWriteTimeUtc(tmp.File("src/edited.bin"), DateTime.UtcNow.AddMinutes(1));
        var (code, text) = Run("scan", "--full");
        Assert.Equal(0, code);
        Assert.Contains("WARNING: 1 file(s) have other content", text);
        Assert.Contains("\n  S/silent.bin", text);
        Assert.DoesNotContain("\n  S/edited.bin", text);
    }

    [Fact]
    public void A_file_that_cannot_be_read_is_listed_at_the_end_and_in_the_exit_code()
    {
        tmp.RandomFile("src/a.bin", 1_000);
        tmp.RandomFile("src/locked.bin", 1_000, seed: 2);
        using (new FileStream(tmp.File("src/locked.bin"), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var (code, text) = Run("scan", tmp.File("src"), "--name", "S");
            Assert.Equal(2, code);
            Assert.Contains("Not read, so not backed up as they are now (1):", text);
            Assert.Contains("\n  S/locked.bin: ", text);
        }
        Ok("scan");
    }

    [Fact]
    public void Links_are_not_followed_but_listed_unless_a_rule_ignores_them()
    {
        if (!OperatingSystem.IsWindows()) return;
        tmp.RandomFile("src/a.bin", 1_000);
        tmp.RandomFile("elsewhere/x.bin", 1_000, seed: 2);
        foreach (string link in new[] { "linked", "ignored" })
            using (var p = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{tmp.File("src")}\\{link}\" \"{tmp.File("elsewhere")}\"") { CreateNoWindow = true })!)
                p.WaitForExit();
        Ok("ignore", "add", "ignored/");
        var (code, text) = Run("scan", tmp.File("src"), "--name", "S");
        Assert.Equal(0, code);                                                     // nothing is wrong, it is only said
        Assert.Contains("1 link(s) or junction(s) not followed", text);
        Assert.Contains("S/linked -> ", text);
        Assert.DoesNotContain("S/ignored", text);
        Assert.Equal(["a.bin"], TestKeys.Load(Cat).Files.Select(f => f.RelPath));
        foreach (string link in new[] { "linked", "ignored" }) Directory.Delete(tmp.File("src/" + link));
    }
}
