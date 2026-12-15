namespace Discloak;

public static class Program
{
    public static int Main(string[] argv)
    {
        // default Windows console code page mangles non-ASCII file names (ą, ł, ...)
        Console.OutputEncoding = new UTF8Encoding(false);
        try
        {
            return Run(argv);
        }
        catch (Exception ex) when (ex is UserException or IOException or UnauthorizedAccessException or InvalidOperationException
                                       or JsonException or CryptographicException or InvalidDataException
                                       or FormatException or ArgumentException or OverflowException)
        {
            Console.Error.WriteLine("Error: " + ex.Message);
            return 1;
        }
        catch (OperationCanceledException)   // an interruptible command that did not handle its own stop
        {
            Console.Error.WriteLine("\nINTERRUPTED: stopped by Ctrl+C before it finished. The catalog is as it was after its last save.");
            return Interrupt.ExitCode;
        }
    }

    static int Run(string[] argv)
    {
        var opt = Options.Parse(argv);

        if (opt.Command == null)
        {
            if (opt.Has("version")) return VersionCommand.Print();
            HelpCommand.PrintOverview();
            return opt.Has("help") ? 0 : 1;
        }

        var spec = CommandTable.Find(opt.Command);
        if (spec == null)
        {
            Console.Error.WriteLine($"Unknown command '{opt.Command}'. Run 'discloak help' for the list of commands.");
            return 1;
        }
        if (opt.Has("help") && spec.Name != "help")
        {
            HelpCommand.PrintCommand(spec);
            return 0;
        }

        string dir = Path.GetFullPath(opt.GetOr("catalog", "catalog"));
        // one command at a time changes the catalog - also one that only reads, if a migration has to be done first
        bool needsCatalog = spec.NeedsCatalogFor(opt);
        using var changing = (needsCatalog ? Directory.Exists(dir) && (spec.LocksCatalogFor(opt) || CatalogSetup.NeedsMigration(dir)) : spec.LocksCatalogFor(opt))
            ? CatalogLock.Take(dir, spec.Name) : null;
        // the mirror: before anything changes, it has to be there and hold exactly what the catalog holds
        var (cat, mirror) = needsCatalog ? OpenCatalog(dir, spec.Name, opt, spec.NeedsFilesFor(opt), locked: changing != null)
                                         : (Catalog.CreateEmpty(dir, spec.Name), new Mirror.Report(Mirror.State.None, null, ""));
        if (cat.Integrity.State == IntegrityState.Broken && !spec.AllowBrokenCatalog)
        {
            Console.Error.WriteLine($"The catalog in {dir} failed its integrity check, so no work is done:");
            foreach (string problem in cat.Integrity.Problems) Console.Error.WriteLine("  " + problem);
            Console.Error.WriteLine("\nSee 'discloak catalog check' for the ways out (rollback to an older version, restore a backup, or accept).");
            if (mirror.State is Mirror.State.Differs or Mirror.State.InSync)
                Console.Error.WriteLine($"The catalog mirror {mirror.Path} passes its check: 'discloak catalog mirror restore' takes the catalog from it.");
            return 4;
        }
        if (!mirror.Ok && cat.Integrity.State != IntegrityState.Broken && !spec.FixesMirror(opt))
        {
            if (!spec.ReadOnlyFor(opt))
            {
                Console.Error.WriteLine(Mirror.Advice(mirror));
                return 4;
            }
            Console.Error.WriteLine($"Warning: {mirror.Message}. Read-only commands still run; nothing can be changed until it is fixed ('catalog mirror status').");
            cat.SaveBlockedBy = Mirror.Advice(mirror);
        }

        Interrupt.Begin(spec);
        try
        {
            return spec.Run(new Ctx(cat, opt));
        }
        finally
        {
            Interrupt.End();
            cat.Keys?.Dispose();
        }
    }

    /// <summary>Completes a save that was cut off while its files took their names, in the mirror too if that was in step.</summary>
    static void FinishSave(string dir, KeyRing key)
    {
        bool inStep = Mirror.Check(dir, key).State == Mirror.State.InSync;   // with the save before
        if (!Catalog.FinishSave(dir, key)) return;
        Console.Error.WriteLine("Note: the last save of the catalog had been cut off (by a crash, or a file another program had open); it is complete now.");
        if (!inStep) return;
        try { Mirror.CopyCatalog(dir, Mirror.PathFor(dir)!); }
        catch (Exception ex) when (ex is UserException or IOException or UnauthorizedAccessException) { }   // the mirror check that follows says what to do
    }

    /// <summary>Unlocks and loads the catalog in dir; a plaintext catalog is encrypted first (after confirmation).</summary>
    static (Catalog, Mirror.Report) OpenCatalog(string dir, string command, Options opt, bool files, bool locked)
    {
        CatalogSetup.RecoverInterruptedMigration(dir);
        KeyRing key;
        switch (Catalog.Detect(dir))
        {
            case CatalogKind.None:
                throw new UserException($"No catalog in {dir}. Create one with:  discloak init" + (opt.Has("catalog") ? $" --catalog \"{dir}\"" : ""));
            case CatalogKind.KeyMissing:
                throw CatalogSetup.KeyMissing(dir);
            case CatalogKind.Plain:
                Console.Error.WriteLine($"The catalog in {dir} is not encrypted. discloak keeps every catalog encrypted now; this is done once.");
                if (!Ui.Confirm(opt, "Encrypt it now?")) throw new UserException("The catalog was left as it is; nothing was done.");
                key = CatalogSetup.Migrate(dir, opt);
                break;
            default:
                key = CatalogSetup.Unlock(dir, opt);
                if (CatalogSetup.HasPlaintextLeftovers(dir)) CatalogSetup.FinishMigration(dir, key);
                break;
        }
        if (Catalog.HasUnfinishedSave(dir))   // also for a command that only reads - unless one is saving right now
        {
            using var held = locked ? null : CatalogLock.TryTake(dir, command);
            if (locked || held != null) FinishSave(dir, key);
        }
        for (int attempt = 0; ; attempt++)
        {
            bool busy = !locked && CatalogLock.IsHeld(dir);
            try
            {
                var cat = Catalog.Load(dir, command, key, files: files);
                var mirror = Mirror.Check(dir, key);
                // without the lock, another command may have been saving just now: half of the old files and half of the
                // new ones look like damage. Read it again before saying so.
                bool good = cat.Integrity.State != IntegrityState.Broken && mirror.State is not (Mirror.State.Differs or Mirror.State.Broken);
                if (good || locked || attempt >= (busy || CatalogLock.IsHeld(dir) ? 40 : 1)) return (cat, mirror);
            }
            catch (IOException) when (!locked && attempt < 40) { }   // a file was being replaced
            Thread.Sleep(250);
        }
    }
}
