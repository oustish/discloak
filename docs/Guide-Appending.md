# Appending to a Disc (multisession)

[Home](Home.md) › Appending to a Disc

A burned disc that was **not finalized** and is not full can take more data later, as a new *session*. discloak stages
only the files that fit, in packs that continue the disc's numbering, with a manifest of **their own**
(`manifest.s2.enc`, `.s3` …: only the new files), `packs.sha256`, `disc.json` and (optionally) `_catalog`. Burned as
the next session, `packs.sha256`, `disc.json` and `_catalog` replace the old ones (`packs.sha256` lists every pack of
the disc); the earlier packs and manifests stay, and discloak reads all the manifests in session order.

Requirements:
- the disc was burned without finalizing (closing) it;
- your burning program can add a session that **continues the existing file system** ("multisession",
  "import previous session"). Otherwise the earlier files disappear from view;
- the disc is encrypted with a key of this catalog (the session itself uses the newest one,
  so after a key rotation the old password does not open it).

## Steps

1. See how much would go in:
   ```
   discloak plan --append DISC-0003
   ```
   Free space = disc size − earlier sessions − the disc's reserve (every session needs it again).
   `discloak discs` also shows each disc's free space.
2. Put the disc in the drive (recommended, e.g. `G:`) and stage the session:
   ```
   discloak stage E:\Staging --append DISC-0003 --mount G:\ --with-catalog
   ```
   - `--mount` checks that the disc in the drive is `DISC-0003` (and has this catalog's key) and uses the free space
     the drive reports if that is smaller. Many burning programs leave an open disc read-only for Windows, which then
     reports 0 free; discloak then uses the catalog's figure. That is too high if a damaged pack was [burned
     again](Guide-Backing-Up.md#if-verify-finds-a-damaged-pack) on this disc: use `--free`.
   - `--free 12.5GB` gives the free space yourself, as your burning program shows it for this disc. Bytes are best; GB
     counts in 1,000,000,000 and GiB in 1,073,741,824, and if your program rounds, round down. The disc's reserve is kept free of it,
     as always. discloak remembers the figure for the next session. `plan --append` takes it too.
   - The session folder is `E:\Staging\DISC-0003.s2` (`.s3`, `.s4` … later).
3. Burn the folder onto `DISC-0003` as its next session, continuing the file system.
4. Verify the whole disc and record the session:
   ```
   discloak verify DISC-0003 G:\
   discloak burned DISC-0003
   ```
   `burned` dates only the copies of this session.

## Notes

- A newer version of a file that is already on the disc is stored again in the new packs; both versions stay restorable.
- Each session costs up to one pack (its last pack is filled up) and one 64 MiB manifest, besides the reserve.
- Only one unburned session at a time. To take a staged session back: `discloak discard DISC-0003` (the burned part of
  the disc stays recorded).
- While a session is staged but not burned, `lost`, `destroyed` and `restage` of that disc are refused.
- `restage` of a disc with several sessions rebuilds it as one folder (to burn onto a new blank disc).
- Disc size unknown (a disc brought in with `scandisc` without `--capacity`)? Use `--free`, or `--mount`, so
  the drive's free space is used.
