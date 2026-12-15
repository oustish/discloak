# Restoring Files

[Home](Home.md) › Restoring Files

`restore` finds files in the catalog, tells you which discs it needs, reads them from the discs you put in (only the
parts of the packs each file needs), decrypts them and checks each one against its hash. A damaged spot on a disc
costs only the files with data in it: they are taken from another mounted disc with a copy if there is one, and
everything else is restored.

## Find what you need

```
discloak find holiday            # any part of a path
discloak find 3FA9C1             # or the start of a SHA-256 (6 characters or more)
discloak find "*"                # everything
```

The output shows each match, every disc holding it, when it was burned, and whether it is the current version.

## Restore files (one disc in one drive)

1. Unlock (or have the password ready): `discloak unlock`
2. Put the disc in, e.g. drive `G:`, and run:
   ```
   discloak restore D:\Recovered "holiday" --mount G:\
   ```
3. Files go to `D:\Recovered\<alias>\<path>`, e.g. `D:\Recovered\Photos\2019\holiday\IMG_0001.jpg`.
4. If the files are spread over several discs, the end of the output says which ones are still needed:
   ```
   Insert / mount these discs and run the same command again with --mount:
     DISC-0004  (12 file(s))
   ```
   Swap the disc and run the same command again. Files already restored show as `EXISTS` and are skipped.

## Several drives at once

```
discloak restore D:\Recovered "*" --mount "F:\;G:\"
```

Discs are recognised by their `disc.json`, whatever drive they are in.

## Useful options

| Option | Effect |
|---|---|
| `--source Photos` | only files of this location (alias) |
| `--flat` | all files straight into the destination folder, without the alias/path folders |
| `--overwrite` | replace files that already exist in the destination |
| `--salvage` | keep what can be read of files that are damaged on every mounted disc ([below](#damaged-files)) |
| `--disc DISC-0004` | the disc in `--mount` has no readable `disc.json`: tell discloak which disc it is |

## Restore everything

```
discloak restore D:\Recovered "*" --mount G:\
```

Then repeat with each disc it asks for. The query `*` matches all files. Use `--source <alias>` for one location.

## Which version is restored?

The current version (the content the source had at the last scan) if any disc has it. Otherwise the newest older
version found on a live disc. Files that are on no surviving disc are listed at the end ("no surviving copy").

## Damaged files

A file with data in a damaged spot is taken from another mounted disc with a copy. If there is none, it is listed as
FAILED and not written. To get what is left of it:

```
discloak restore D:\Recovered "holiday" --mount G:\ --salvage
```

- With two damaged copies on two mounted discs, what one lacks is taken from the other: usually that gives the whole
  file back, checked against its hash.
- Otherwise the file is written as `<name>.damaged`, with zeros where nothing could be read (the smallest piece is
  1 MiB), and `<name>.damaged.txt` lists those places. Many formats survive that: a video skips, a disk image or an archive
  loses the files in that spot.
- A [compressed](Guide-Compression.md) file can only be unpacked up to the first damaged place.
- A split file is joined from its parts as they are, also when the discs come one after another.
- Run it again with another copy, or the same disc in another drive: what is read then fills the gaps of the `.damaged` file, and
  never takes anything away. Of a split file only the discs with gaps are needed. When nothing is missing any more, the file
  is checked and takes its name, and the `.damaged` files are removed.

The exit code stays 3, and the next `restore` without `--salvage` still tries to get the intact file.

## Split files

A file stored in parts on several discs is collected disc by disc. Each verified part waits next to the target as
`<file>.discloak-part.001` …; when the last one is there, the parts are joined, the whole file is checked, and the parts
are removed. Put the discs in in any order and run the same command each time.

## Interrupting

Ctrl+C stops after the current file (a half-written file is removed) and says how many files were not looked at.
Run the same command again to continue.

## Reading a disc without the catalog

If the catalog is gone, start a new one from the disc's own key and read the disc into it. See
[Disaster Recovery › The catalog is lost](Guide-Disaster-Recovery.md#the-catalog-is-lost).

## Checking a disc without restoring

```
discloak verify DISC-0004 G:\          # packs intact? (no password needed for this part)
discloak verify DISC-0004 G:\ --deep   # and every file decrypts to the right content?
```
