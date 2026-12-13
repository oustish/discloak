namespace Discloak;

/// <summary>
/// Which stored copy of a disc is meant: where it starts in the disc's data stream, and whether it is empty. An empty
/// file takes no bytes, so the copy stored after it starts at the same position; the position alone names both (up to
/// 0.13.0 one of them was lost that way). Two copies with bytes never share a position, and neither do two empty ones
/// with different content.
/// </summary>
public readonly record struct Place(long At, bool Empty)
{
    public static Place Of(long at, long storedSize) => new(at, storedSize <= 0);
}
