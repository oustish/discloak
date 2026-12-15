namespace Discloak;

/// <summary>What one blank disc would receive. Usable = the room for stored data (see DiscFormat.Room).</summary>
public class Bin
{
    public Bin(BlankDisc blank, long usable) { Blank = blank; Usable = usable; }
    public BlankDisc Blank { get; }
    public long Usable { get; private set; }

    /// <summary>It got a piece that needs the room kept for repair data too (Packer: Wide).</summary>
    public bool Widened { get; private set; }
    public List<Piece> Pieces { get; } = new();
    public long Used { get; private set; }
    public long Free => Usable - Used;
    public void Widen(long usable) { Usable = usable; Widened = true; }
    public void Add(Piece p, long storedSize) { Pieces.Add(p); Used += storedSize; }
}
