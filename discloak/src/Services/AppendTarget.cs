namespace Discloak;

/// <summary>
/// A burned disc that gets one more session ('stage --append', 'plan --append'). The room for the session is the
/// disc's size minus what earlier sessions took (OccupiedBytes); the disc's reserve is kept free again, because
/// every session needs its own manifest, disc.json, catalog backup and the medium's session overhead.
/// --free: what the burning program says is free, instead of the catalog's figure (which does not know of sessions burned
/// without discloak). --mount: the disc is in the drive - its disc.json must name it, and the drive's free space, if it
/// reports any, caps the room.
/// </summary>
public sealed class AppendTarget
{
    public required DiscRecord Disc { get; init; }
    public required long Room { get; init; }       // bytes the session's folder may take
    public string? Mount { get; init; }

    /// <summary>What the disc's sessions really take, if --free or the drive told otherwise than the catalog (null: the catalog's figure).</summary>
    public long? Measured { get; init; }
    public long Reserve => Disc.Reserve ?? 0;
    public long Free => Math.Max(0, Room - Reserve);   // bytes for the session's packs and manifest
    public int Session => Disc.Sessions + 1;

    /// <summary>A bin of exactly the free space, for the packer.</summary>
    public BlankDisc AsBlank() => new() { Id = Disc.Label, Capacity = Free };

    /// <summary>Space the disc still has for files, from the catalog alone (null = size unknown).</summary>
    public static long? FreeFor(DiscRecord d) =>
        d.Capacity is long capacity ? Math.Max(0, capacity - Occupied(d) - (d.Reserve ?? 0)) : null;

    /// <summary>Space the disc's sessions take; without OccupiedBytes the sessions are assumed to have used their packs and whole reserves.</summary>
    public static long Occupied(DiscRecord d) => d.OccupiedBytes > 0 ? d.OccupiedBytes : d.Packs.Count * DiscFormat.PackOnDisc + d.Sessions * (d.Reserve ?? 0);

    public static AppendTarget Open(Ctx c, string label)
    {
        var disc = c.Arc.FindDisc(label);
        if (disc.State == "staged")
            throw new UserException($"{disc.Label} is not burned yet. To put more on it: 'discard {disc.Label}' and stage again.");
        if (disc.State != "burned") throw new UserException($"{disc.Label} is {disc.State}.");
        if (disc.KeyId != null && !c.Keys.Contains(disc.KeyId))
            throw new UserException($"{disc.Label} is encrypted with a key this catalog does not have (key id {disc.KeyId}).");
        if (disc.PendingAppend is { } pending)
            throw new UserException($"Session {pending.Number} of {disc.Label} is staged but not burned yet. Burn it and run " +
                                    $"'burned {disc.Label}', or take it back with 'discard {disc.Label}', first.");

        long? known = disc.Capacity is long capacity ? capacity - Occupied(disc) : null, room = known;
        bool told = c.Opt.Has("free");
        if (told)
        {
            long free = SizeText.Parse(c.Opt.Get("free")!), packs = disc.Packs.Count * DiscFormat.PackFileSize;
            if (disc.Capacity is long size && free > size - packs)
                throw new UserException($"--free {c.Opt.Get("free")} is {SizeText.Bytes(free)} bytes, but {disc.Label} holds {SizeText.Bytes(size)} and has packs of " +
                                        $"{SizeText.Bytes(packs)} bytes on it. Is it another disc, or another unit (GB = 1,000,000,000 bytes, GiB = 1,073,741,824)?");
            room = free;
        }
        string? mount = c.Opt.Get("mount") is { } mountText ? Path.GetFullPath(mountText) : null;
        if (mount != null)
        {
            var info = DiscFiles.ReadInfo(mount);
            if (info == null || !info.Label.Equals(disc.Label, StringComparison.OrdinalIgnoreCase))
                throw new UserException($"The disc in {mount} is " + (info == null ? "not a discloak disc (no readable disc.json)" : info.Label) +
                                        $", not {disc.Label}.");
            if (info.Unreadable() is { } why) throw new UserException($"The disc in {mount} cannot take a session: {why}.");
            if (info.KeyId != null && !c.Keys.Contains(info.KeyId))
                throw new UserException($"The disc in {mount} is encrypted with a key this catalog does not have (key id {info.KeyId}). " +
                                        DiscFiles.OtherCatalogHint(mount));

            long? driveFree = null;
            try { driveFree = DiscFiles.FindDrive(mount)?.AvailableFreeSpace; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            if (driveFree is long driveHas && driveHas >= (1L << 20))
                room = room is long r ? Math.Min(r, driveHas) : driveHas;
            else if (!told)
                Console.WriteLine("Note: the drive reports no free space. Many burning programs leave an open disc read-only for " +
                                  "Windows, so the catalog's figure is used (if your burning program shows less, give that with --free <size>); " +
                                  "if the disc was finalized, nothing more can be burned onto it.");
        }
        if (room == null)
            throw new UserException($"The size of {disc.Label} is not known. Add --free <size> with the free space your burning program shows for it, " +
                                    "or put it in the drive and add --mount <path> to use what the drive reports.");
        return new AppendTarget
        {
            Disc = disc, Room = Math.Max(0, room.Value), Mount = mount, Measured = room != known && disc.Capacity is long whole ? whole - room.Value : null
        };
    }
}
