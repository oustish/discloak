# Maintenance

[Home](Home.md) › Maintenance

## Rescanning

```
discloak scan                      # every known location
discloak scan D:\Photos            # one location
discloak scan --threads 4          # hash with 4 threads (SSDs, several disks); default: settings default-threads
discloak scan D:\Photos --full     # hash everything again, even files that look unchanged
```

- Unchanged files (same size and modified time) are not read again; see
  [below](#files-that-change-without-a-new-time) for the ones that fool this.
- New and changed files are hashed; changed ones become pending again.
- Files that disappeared are marked *missing* (they stay in the catalog with their disc copies).
- A missing file whose identical content shows up under another path is a **move**: its catalog entry moves to the
  new path with its disc copies; nothing is stored again.
- Ctrl+C stops cleanly: what was hashed is saved, nothing is marked missing in the interrupted location, and the
  same command continues later. The catalog is also saved every 2 minutes during long scans. Because nothing is
  marked missing, `purge` finds nothing to remove until a scan of that location runs to the end.
- A file that changes while it is being read (still being written to) is skipped with
  `it changed while it was being read`; its entry stays as it was and the next scan reads it again.
- Sizes come from the file itself, not from the folder listing: Windows can show an old size there for hard-linked
  files and files another program keeps open.

- Links and junctions are not followed, and listed: scan what they point to as a location of its own if it should be
  backed up.
- Files and folders that could not be read are listed at the end, and the scan ends with exit code 2.

### Files that change without a new time

`scan` trusts a file's size and modified time. Two things get past that:

- **Programs that put the old time back.** VeraCrypt does, for its containers: turn off *Settings > Preferences >
  Preserve modification timestamp of file containers*, or the changed container is never backed up again.
- **Damage on the source drive**, which changes no time at all.

`discloak scan --full` reads everything and finds both: run it now and then (once or twice a year, say). `stage` finds
them too, for the files it stages, since it checks each against its hash (a [split file](Guide-Large-Files.md) as a
whole, before its parts): it leaves the file out, and the next `scan`
reads it again. Either way `scan` names the files in a WARNING. If you did not change them, the version on your disc may
be the good one: `discloak find <file>`, restore it and compare.

## Ignore rules

Rules use `.gitignore` syntax and apply to paths relative to each scanned folder:

```
discloak ignore add "Thumbs.db" "*.tmp" "node_modules/" "/cache/**" "!keep.tmp"
discloak ignore list
discloak ignore test Photos/2020/Thumbs.db      # does a path match?
discloak ignore remove "*.tmp"                  # or by its number from 'ignore list'
```

Ignored files stay in the catalog (marked ignored), are not hashed and are never staged. A new rule takes effect
at once (`ignore apply` repeats it). For files that are already backed up, no new copies are made, but `restage` of an
old disc still includes them.

## Renaming a location

```
discloak alias                       # list locations: alias, file count, folder
discloak alias rename Docs Documents
```

This affects the catalog and future discs. Burned discs keep the old folder name in their manifest; the catalog still
finds the files.

A location whose folder moved (another drive letter, another path): an alias belongs to one folder, so scan the new
folder under a new alias (`discloak scan X:\Photos --name Photos2`). Files whose content is already on discs are
recognised by their hash and not stored again. If the old folder is still reachable but empty, rescanning it
(`discloak scan`) turns the old entries into moves to the new location; once no entries are left under the old alias,
`discloak alias rename` can give the new location the old name.

## Forgetting files that are gone

Files that disappeared from the source and were never put on a disc can be removed from the catalog:

```
discloak purge --dry-run      # what would go
discloak purge
```

Files with a copy on any disc are kept.

## Settings

```
discloak settings                              # show all
discloak settings set label-prefix ARCH-       # next disc: ARCH-0008 (the counter continues)
discloak settings set currency EUR
discloak settings set history-keep 20          # catalog versions kept in history\
discloak settings set default-threads 4
discloak settings set unlock-idle 30m          # see Security
discloak settings set unlock-max 8h
discloak settings set lock-on-win-l yes
discloak settings set lock-on-sleep yes
```

## Blank disc stock

```
discloak blanks                                # list, with usable space
discloak blanks add 5 --size 128001769472 --reserve 400MB --cost 60
discloak blanks reserve 500MB                  # change the reserve of all blanks (--size S: only those of that size)
discloak blanks cost 39.99                     # change the price of all blanks (--size S)
discloak blanks remove B0007                   # or: all
```

## Costs

```
discloak cost report                           # per disc, per GB and per TB of data and of capacity; stock value
discloak cost set DISC-0002 42.50              # the price of one disc (also for discs bought earlier)
```

## Catalog versions (undo)

Before each command that changes the catalog, the previous version is kept in `history\`:

```
discloak catalog history                       # versions, newest first, each checked
discloak catalog rollback 20261030-091500-stage
```

A rollback first saves the current state, so it can itself be undone.

## Catalog backups

Besides `stage --with-catalog`, make a backup anywhere:

```
discloak catalog backup create F:\safe                       # F:\safe\catalog-<date>\ with repair data
discloak catalog backup verify F:\safe\catalog-20261030-1200 # check (no password needed)
discloak catalog backup verify F:\safe\catalog-20261030-1200 --repair
```

Other commands may run meanwhile: the backup is always of one save of the catalog. Versions before 0.15.1 could mix two;
`backup verify` finds that (`NOT USABLE`).

Restoring one: [Disaster Recovery](Guide-Disaster-Recovery.md#the-catalog-is-damaged-or-fails-its-check).

## Reading or editing the catalog as plain JSON

The catalog is encrypted, so it cannot be edited by hand. To read or fix it:

```
discloak catalog export D:\catalog-plain        # an empty folder; the files there are NOT encrypted
   ... read / edit files.jsonl, discs.jsonl, blanks.jsonl, settings.json ...
discloak catalog import D:\catalog-plain        # replaces the catalog (the previous version is kept in history),
                                            # then wipes D:\catalog-plain (--keep leaves it)
```

The import wipes the plain folder once the new catalog is saved: every file in it (also an editor's backup copy
there) is overwritten with random bytes and deleted, and the folder removed. What that cannot reach: an SSD may keep
the old blocks until it reclaims them, and shadow copies, synced folders (OneDrive), NAS snapshots and editors' own
backups elsewhere keep copies of their own - Windows 11 Notepad, for one, keeps the tabs it had open. So export onto
an encrypted drive (BitLocker) if you can, and edit with an editor that keeps nothing (or close the file's tab
first).

## Updating discloak

Publish again (`dotnet publish -p:PublishProfile=win-x64`) and copy the new `discloak.exe` over the old one. Catalogs,
discs and key files of older versions are read as they are. A running agent keeps working; if the new version talks
to it differently, the next `unlock` replaces it (unlock again then).

Do not go back to an older version afterwards: a catalog saved by a newer version may be in a newer layout, which
an older one refuses (exit code 4) rather than misreads. See
[Files and Formats](Files-and-Formats.md#the-catalog-folder).
