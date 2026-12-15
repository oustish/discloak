# Troubleshooting and FAQ

[Home](Home.md) › Troubleshooting

## Exit codes

| Code | Meaning |
|---|---|
| 0 | done |
| 1 | error (wrong arguments, wrong password, refused, nothing to do where something was expected) |
| 2 | partial: not everything fits (`plan`, `stage`), files left out (`stage`) or not readable (`scan`), more discs needed (`restore`), data lost (`lost`), fewer copies than wanted (`copies list`) |
| 3 | problems found: damaged or missing packs, files that do not come back intact, a damaged or missing manifest, `packs.sha256`, `disc.json`, `discloak.key` or `_catalog` file (`verify`, `restore`), files `restage` cannot rebuild, an unrecoverable backup file |
| 4 | the catalog failed its integrity check (only `catalog …` commands run), or its [mirror](Guide-Mirror.md) is not connected or not in step (only read-only commands run) |
| 130 | stopped with Ctrl+C (after cleaning up; see the command's message) |

## Common messages

| Message | What to do |
|---|---|
| `No catalog in … Create one with: discloak init` | Wrong folder? Pass `--catalog <dir>`. Otherwise `discloak init`. |
| `The catalog in … has lost its discloak.key` | The catalog files are there, but not the key that opens them. Do not start a new catalog there. Put the key back: from the mirror (`discloak catalog mirror restore`), or `discloak init --key-from <disc or catalog backup>`, which checks that it is the right one and changes nothing else. See [The key file is lost](Guide-Disaster-Recovery.md#the-key-file-is-lost). |
| `The catalog in … is being changed by another command: 'scan' (process …)` | One command at a time changes a catalog. Wait for the one named, then run yours again. Commands that only read (`status`, `find`, `discs`, `plan`, `restore`) and `verify` run meanwhile. |
| `The catalog in … was changed while this command ran` | Its files were replaced from outside (copied by hand, rolled back, or by an older Discloak, which takes no lock). Nothing was saved over them: run the command again. |
| `Waiting to record this in the catalog` / `NOT RECORDED in the catalog` (`verify`) | verify has read the disc, and another command is changing the catalog: it waits for it (Ctrl+C: gives up recording). Not recorded: the reason is named; run verify again. |
| `The catalog is encrypted: set the environment variable DISCLOAK_PASSWORD, or run this in an interactive terminal.` | The command runs with redirected input (a script, a pipe). Set `DISCLOAK_PASSWORD`, `discloak unlock` first, or run it in a terminal. |
| `The password in DISCLOAK_PASSWORD does not open the catalog …` | The variable holds an old or wrong password. |
| `Wrong password (3 attempts).` | `discloak password check` tells when the password was set, to find the right entry; see [Forgotten password](Guide-Disaster-Recovery.md#forgotten-password). |
| `The two passwords differ; nothing was changed.` | During `password change` / `init`: the copy in your password manager is not what you typed first. Fix the entry, run again. |
| `Confirmation needed but input is redirected; add --yes.` | Add `--yes` in scripts. |
| `The catalog in … failed its integrity check, so no work is done` (exit 4) | [The catalog is damaged](Guide-Disaster-Recovery.md#the-catalog-is-damaged-or-fails-its-check). |
| `Cannot be read: files.jsonl line 1: 'b' is an invalid start of a value` (exit 4) | An **older discloak** on a catalog a newer one has saved. Use the current version; nothing is damaged. |
| `Nothing that changes the catalog runs while the catalog mirror … is not reachable` | Connect the mirror drive; or `discloak settings set mirror none`. See [Catalog Mirror](Guide-Mirror.md). |
| `… the catalog mirror … is not in step` / `fails its integrity check` | `discloak catalog mirror sync` (or, if the catalog is the one that is wrong or behind, `catalog mirror restore`). |
| `The catalog was saved, but its mirror … is not reachable` | The drive went away during the command. Connect it, `discloak catalog mirror sync`. |
| `No blank discs are registered.` | `discloak blanks add …` |
| `Nothing staged: no blank disc would be full enough (see --min-fill).` | Lower or drop `--min-fill`, or wait for more data. |
| `Nothing staged: the pending files do not fit on any registered blank disc` | A file is larger than every disc: `--split`, or larger blanks. |
| `Nothing staged: only N empty file(s) to store here.` | Empty files alone are not worth a disc: they go onto the next one that has data. |
| `changed since last scan - not staged. Re-run 'scan'.` | The source changed after the scan. `discloak scan`, then stage again. |
| `its content is not what 'scan' read, although its size and time are the same` (`stage`), `WARNING: … other content than before, although their size and time did not change` (`scan`) | A program changed the file and kept its time (VeraCrypt), or it was damaged on the source drive. `scan`, then stage again. If you did not change it, compare it with the version on the disc first. See [Files that change without a new time](Guide-Maintenance.md#files-that-change-without-a-new-time). |
| `… link(s) or junction(s) not followed` (`scan`) | What they point to is not backed up from here. Scan it as a location of its own, or ignore the link (`ignore add`). |
| `the source file is right, but this version of discloak compresses it to another size` (`restage`) | Rebuild the disc with the version that wrote it (named there; it is in the disc's `_program` and on the releases page), or give a copy of the disc with `--from`. |
| `WARNING: … folder is … more than the disc holds` | Raise the reserve (`discloak blanks reserve …`), `discard` the disc, stage again. |
| `Folder already exists: …` | A staging folder of that label is still there. Delete or move it. |
| `… is not burned yet. To put more on it: 'discard …' and stage again.` | `--append` works only on burned discs. |
| `Session N of … is staged but not burned yet.` | Burn it and run `burned`, or `discard` it. |
| `… encrypted with another key` / `This disc belongs to another catalog.` | The disc was made by another catalog (or another key). Use that catalog, or `init --key-from <disc>` into a new folder. |
| `Ignoring G:\: no disc.json there` | The disc has no `disc.json`: add `--disc <label>` (one mount at a time). |
| `… is not a discloak disc (no disc.json)` (`scandisc`) | Only discs made by discloak can be read into a catalog. |
| `DAMAGED  pack N …` (`verify`) | That pack does not match its hash (or does not decrypt), also when read again. The files listed below it are the ones affected. A disc not marked as burned yet, and not finalized: burn the pack again as a new session; an older disc: restore the files from another copy, and/or rebuild the disc with `restage … --from <the disc>` (the intact packs are reused). The damaged copies are marked in the catalog and no longer count: the files still on their source are pending again. See [Backing Up › If verify finds a damaged pack](Guide-Backing-Up.md#if-verify-finds-a-damaged-pack). |
| `WARNING  … file copy(ies) … recorded as damaged read back intact now` (`verify`) | Copies an earlier verify found damaged passed this time; their marks are removed and they count again. If their packs were not burned again in between, the earlier failure was the reading, not the disc: a flaky drive, cable or connection - or a disc on the edge. Verify it again later, or in another drive. |
| `Some damage was already in what was staged …` / `… stay recorded as damaged although their packs read back as staged` (`verify`) | `--deep` found files damaged in packs that read back exactly as they were written: the damage happened while staging. Burning those packs again brings it back. Not burned yet: `discard` and stage again. Burned: the files still on their source are pending again; `restage <label> <dir> --from <the disc>` rebuilds those packs from the sources. See [What verify records](Guide-Backing-Up.md#damaged-copies). |
| `a folder on a fixed drive …, not a disc in an optical drive: nothing is recorded in the catalog` (`verify`) | verify was given a folder (the staging folder, a copy of a disc): it checks it, but records nothing - no damage marks, no `--mark-burned`. To check the disc, give its drive (`G:\`). If the path is the disc and its drive just does not report itself as optical, add `--as-disc`. |
| `RE-READ  pack N, chunk C read correctly on attempt 2 …` (`verify`, `restore`) | A read failed, or brought wrong bytes, and came right when tried again from the disc itself. The data is intact. A few now and then: a marginal spot. Many: suspect the drive, its cable or its connection (other devices on the same cables, a loose plug) - try another drive or port, then verify again. |
| `PROBLEM  manifest.enc: …` (`verify`) | The disc's manifest is damaged or differs from the catalog. The files are still restorable with this catalog; only `scandisc` (rebuilding a catalog from the disc) needs it, and it rebuilds the manifest from the disc's `_repair` if the `_repair` line says it can. Rebuild the disc with `restage … --from <the disc>` to get a good one. |
| `PROBLEM  _catalog: …` (`verify`) | The catalog backup on the disc is damaged. "Repairable": `catalog backup restore` repairs it as it reads, or copy the folder and run `catalog backup verify <copy> --repair`. "Beyond repair": use the backup on another disc. |
| `PROBLEM  packs.sha256 / disc.json / discloak.key / README.txt: …` (`verify`) | One of the disc's small files is damaged or missing. The catalog has what they hold; `restage … --from <the disc>` writes them again. Only `discloak.key` matters without the catalog: keep a disc whose `discloak.key` is intact (or the catalog backup). |
| `DAMAGED  … on DISC-…: pack N, chunk C is damaged` (`restore`) | That file has data in a damaged spot. Mount another disc with a copy (`find` lists them); everything else is restored. No other copy: `--salvage` keeps [what can be read](Guide-Restoring.md#damaged-files). |
| `… part(s) of split files … are of another version of the file` (`scan`, `stage`) | The file was changed between the stagings of its parts and kept its time, so its parts did not belong together. The ones named no longer count; the next `stage` stores them again. See [Large Files](Guide-Large-Files.md#how-it-behaves). |
| `NOT USABLE: the files are not of one save of the catalog` (`catalog backup verify`) | The backup was made by a version before 0.15.1 while another command was saving. Make a new one. |
| `The catalog file … could not be replaced …: another program has it open` | A sync or backup program keeps a catalog file open. Close it (or exclude the catalog folder there) and run any command: it completes the save. |
| `Note: no _repair folder …` / `Note: _repair has no repair data for manifest…` (`stage`, `restage`) | The disc is full to the last bytes (one large file, a part of a split file, or a rebuilt older disc). Nothing is wrong; its manifest just has no repair data. |
| `N of the packs taken over are encrypted with an older key` (`restage`) | Only matters if you rotated the key because the old one leaked: run `restage` without `--from`, so every pack is rebuilt with the new key. |
| `A different folder is already catalogued as 'X'. Use --name <alias>.` | Each alias belongs to one folder; choose another name. |
| `This folder is already catalogued as 'X'.` | Rescan without `--name`, or rename with `discloak alias rename`. |
| `The agent did not start (see …agent.log)` | Look at the log. Commands keep working with the password; `DISCLOAK_AGENT=off` skips the agent. |
| `Windows did not let the agent leave this terminal's process group` | Closing that terminal ends the agent (and locks). Harmless. |

## FAQ

**Can a disc be read without discloak?**
It does not need to be: every disc staged since 0.9.0 carries the program itself, in `_program\discloak.exe` (it needs
nothing installed), with its source code. Without it, too: its `README.txt` describes `discloak.key`, the packs and the manifest with standard algorithms (Argon2id,
HKDF-SHA256, AES-256-GCM, zstd), enough to write a decryptor. You need the password valid when the disc was staged
(or the recovery key of that time). Checking it needs nothing at all: `packs.sha256` works with any `sha256sum`.

**What does someone who finds a disc learn?**
Its label and dates, how many sessions it has, and how much data it holds (to 64 MiB: the number of packs). Not the
names, sizes or number of the files: they are in equal, encrypted packs, and even the manifest is padded to whole
64 MiB. A `_catalog` backup on the disc (`--with-catalog`) is encrypted too, but its size grows with the number of
files in the whole catalog.

**What if I lose `discloak.key`?**
It is in every catalog backup, in the mirror and on every encrypted disc. Put it back with `init --key-from <disc or
backup>`: see [The key file is lost](Guide-Disaster-Recovery.md#the-key-file-is-lost).

**Is the password stored anywhere?**
No. Only `discloak.key`, which holds the master key encrypted with a key derived from the password. With `unlock`, the
master key (not the password) is held in the agent's memory until it locks.

**Why does each command take a second or two before it starts?**
Deriving the key from the password is deliberately expensive (Argon2id, ~2 s), so guessing passwords is slow too.
`discloak unlock` makes it a one-off.

**How fast is it with a large catalog?**
Every command reads the catalog (and checks it) before it starts. Measured with 1 million files (every one on a disc):
about 3 s and 1.5 GB of memory to load; `status` and `plan` about 4-5 s. It grows in proportion: 5 million files would
take roughly 15 s and 7 GB (estimated). Commands that never look at the file list (`blanks`, `settings`, `cost`, `discs`, `found`,
`recovery-key`) skip it and start at once. A [catalog mirror](Guide-Mirror.md) adds the time to read it back once.

**Why did a `scan` read files that had not changed?**
Their location's compression setting changed (or `--full` was given); their compressed size is counted again.

**How big should the reserve be?**
Enough for the file system's fixed overhead (a few tens of MB on a 100 GB disc; the packs, the manifest and the
padding of both are counted by the plan itself), the disc's folders and small files (a few hundred KB) and, with
`--with-catalog`, the catalog backup (~1.25× the catalog's `.enc` files; those take roughly 100-150 bytes per
catalogued file). `stage` warns when it does not fit. The program folder (`_program\`, about 40 MB) does not need
the reserve: the plan keeps room for it on every disc.

<a id="file-system"></a>**Which file system should I burn with?**
One the disc supports: your burning program's default for the medium is usually right. Only BD-R XL discs (100 GB
and more) need a specific one, UDF 2.50 or later. discloak's files have short, plain ASCII names and the packs are
64 MiB each, so any common file system holds them. To add a session later ([appending](Guide-Appending.md), or
burning a damaged pack again), the program must be able to continue the disc's file system in the new session.

**`verify --deep` said a pack was damaged, but its SHA-256 (computed with another tool) matches `packs.sha256`. How?**
Then the bytes on the disc are right, and the read during `verify` was not: the drive failed it, or wrong bytes
arrived in memory (a faulty cable or port, interference, failing memory). Since 0.10.0 `verify` reads such a pack or
chunk again from the disc itself before calling it damaged, and shows a read that came right as `RE-READ`. If a pack
keeps failing under discloak but not elsewhere, check it alone: `verify <label> <drive> --packs N --deep --no-cache`,
in another drive or on another port.

**Why did `verify` run far faster than the drive can read?**
Windows keeps what it read from a disc in spare memory until the disc is ejected, so a second `verify` gets part of
the disc from memory. That is still the disc's data (read from it earlier), but not proof that it reads back now.
Eject and insert the disc again, or run `verify … --no-cache`, which reads every byte from the disc itself.

**Can I use DVDs, other discs, or folders on hard disks?**
Yes. Register blanks with their size; `verify`, `restore` and `scandisc` work on any folder laid out like a disc.
Discs written without discloak cannot be brought into a catalog.

**Can I run two commands at once?**
One that changes the catalog and any number that only read it, yes. A second one that changes it (`scan`, `stage`,
`burned`, `settings set` …) is refused while the first runs. `verify` reads a disc for hours without getting in the
way of anything: you can stage the next disc meanwhile.

**Can two computers share one catalog?**
Not at the same time. Keep the catalog on one machine (or move it between machines, never using two copies in
parallel), because two diverging copies cannot be merged.

**Where are the logs?**
Commands print to the console only. The agent logs to `%LOCALAPPDATA%\discloak\agent\agent.log`.

**Which version do I have?**
`discloak version`: the version, the commit it was built from and when. Include its output when reporting a problem. A
disc's `disc.json` names the build that wrote it (`createdBy`), and `discloak discs` shows it for every disc.

**`The folder would be wiped after the import, but …`** (`catalog import`)
`catalog import` wipes the plain folder afterwards, and refuses a folder that holds more than an export (subfolders,
links, `discloak.key` or `.enc` files) before importing anything. Import from the folder `catalog export` made, or add
`--keep`.

**`… is compressed with 'xyz', which this discloak does not know`**
That copy was made by a newer discloak with another compression codec. Restore it with that version (or a newer one).

**How do I start completely over?**
Delete the catalog folder (and staging folders). Burned discs stay readable with their password; `scandisc` brings
them into a new catalog made with `init --key-from <disc>`.
