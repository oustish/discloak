namespace Discloak;

/// <summary>Repair-data header for one catalog file (see Rs).</summary>
public record RepairMeta(string File, long Length, string FileSha256, int BlockSize, int DataBlocks, int ParityBlocks, string[] BlockSha256)
{
    /// <summary>
    /// The numbers fit together, as Rs.Protect writes them. Damage can leave the text readable and change a digit: such repair data
    /// is no use, and must not keep what it is for from being read.
    /// </summary>
    [JsonIgnore]
    public bool MakesSense =>
        FileSha256 != null && BlockSha256 != null && Length is >= 0 and <= int.MaxValue &&
        (Length == 0
            ? DataBlocks == 0 && ParityBlocks == 0
            : BlockSize > 0 && BlockSize % 4096 == 0 && ParityBlocks > 0 && DataBlocks > 0 && DataBlocks + (long)ParityBlocks <= 255 &&
              (Length + BlockSize - 1) / BlockSize == DataBlocks && (long)ParityBlocks * BlockSize <= int.MaxValue) &&
        BlockSha256.Length == DataBlocks + ParityBlocks && BlockSha256.All(h => h != null);
}
