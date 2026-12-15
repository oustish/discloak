# Changelog

What changed in each version of Discloak, called **bdxl** before 0.8.0 (the entries for older versions keep the old
name). Versions are `major.minor.patch`; see [CONTRIBUTING.md](CONTRIBUTING.md#versions) for what raises which part.
`discloak version` shows the version of an exe.

## 0.16.0 - 2026-12-15

- **`stage --append <label> --free <size>`** (and `plan --append`): the free space of the disc as your burning program shows it, used
  instead of the catalog's figure. For discs the catalog is wrong about: a damaged pack was burned again in a session of its
  own, or another program added something. `--mount` often does not help there, since Windows reports no free space for many
  open discs. The disc's reserve is still kept free. The catalog remembers the figure, so later sessions are planned right.
- A drive's smaller figure (`--mount`) is now remembered in the same way.
- A size with a decimal comma (`12,5GB`) is refused, in every option that takes one. It was read as 125 GB.

## 0.15.1 - 2026-12-15

Fixes from a review of 0.13.1 to 0.15.0. The first three could leave you with a backup that is worse than it looks, see
**Check**. Nothing changes in the format of discs or catalogs.

- **A split file that changed while its size and time did not** (a VeraCrypt container larger than a disc) could be stored in
  parts of different versions. Each part was intact, so `stage`, `verify --deep` and `status` found nothing wrong, and only
  `restore` failed. Now `stage` reads the whole file once before it stores parts of it, and checks the parts already on discs
  as well; a changed file is left out and read again by the next `scan`. This costs one more read of the file in every
  `stage` run that stores a part of it. **Check**: if you have split files on discs, `scan --full` now checks their parts too
  (it reads the files, not the discs; the file must still be what it was when you staged it). It names a part that does not belong,
  and the next `stage` stores it again.
- **`restage --from` no longer declares a file good that was already damaged when it was staged.** It took over the pack, since
  its hash was right, and removed the mark. Now such a pack is rebuilt from the source files. If they are not all there, it is
  taken over for the other files in it, and the damaged one stays marked (exit code 2). **Check**: if you ran `restage --from`
  on a disc for which `verify --deep` had reported damage *already in what was staged*, run `verify --deep` on the new disc.
- **`catalog backup create` while another command saved** could write a backup with files of two saves, which cannot be
  restored, and report success. It now reads them again until they belong together. **Check**: `catalog backup verify` finds
  such a backup now (`NOT USABLE`, exit code 3); `verify` does for the `_catalog` on a disc.
- **An added session always brings the repair data of `disc.json` and `discloak.key`**, even if there is no room for the
  manifest's. Without it `verify` reported a problem on an intact disc, every time. For discs burned that way it now only notes that
  the repair data is of an earlier session. A recovery key made since then is no longer hidden by the older repair data.
- **Damaged repair data no longer keeps a good `discloak.key` from being read**: `init --key-from` and `verify` could stop with
  an error over a single wrong digit in it. `catalog backup verify` and `restore` go on as well.
- **`restore --salvage` run again never makes things worse**: what it reads only fills the gaps of the `.damaged` file that is
  there, and if that completes the file, it is restored. Of a split file only the parts with gaps are read again. Once a
  file is restored, its `.damaged` and `.damaged.txt` are removed.
- Only the disc that gets a file or part that needs all of it goes without the manifest's repair data, not every disc of the
  plan. `plan` says which.
- `verify` and every save now notice that the catalog was changed meanwhile also when a `catalog rollback` was part of it.
  Before, the save number could be the same again, and changes of another command were lost.
- **A save of the catalog cut off while its files are put in place** (a program that keeps one open for more than 10
  seconds, a crash) left the catalog broken until a rollback. Now the next command completes it.
- Docs: `--mount` often cannot tell `stage --append` about space taken by a pack that was burned again; what to do instead.

## 0.15.0 - 2026-12-13

- **After a key rotation, everything staged uses the new key** - now also a session appended to an older disc
  (`stage --append`) and the packs `restage` rebuilds. Before, both kept the disc's old key, so a leaked old password
  still opened files stored long after the rotation, against what the guide said. Each pack and manifest names its key,
  so a disc with both reads as one, also in older versions (0.8.0 and later). Packs that `restage --from` takes over
  keep the key they have; it says how many do.
  **Check**: if you rotated the key because it leaked and appended to older discs since, those sessions are still open to the old
  password. `restage` without `--from` and burning the disc again is the way to the new key.
- **Repair data for the files a disc cannot be read without** when the catalog is lost: its manifest, `discloak.key` and
  `disc.json` each had a single copy on the disc. The new folder `_repair\` (about 17 MB; `plan` keeps room for it) lets
  them be rebuilt when up to a fifth of them is damaged. `init --key-from`, `scandisc` and `stage --append --mount` use it on
  their own; `verify` checks it. A disc filled by one large file, or by the next part of a split begun earlier, goes
  without it. Older versions ignore the folder. The packs themselves have no repair data: for those there are `copies`.
- **`restore --salvage`** keeps what can be read of a file that is damaged on every mounted disc, instead of nothing. Two
  damaged copies with different bad spots give the whole file back. Otherwise it is written as `<name>.damaged`, with
  zeros where nothing could be read, and `<name>.damaged.txt` lists those places. A compressed file can only be unpacked up
  to the first of them; a split file is joined from its parts as they are.

## 0.14.0 - 2026-12-13

`scan` and `stage` say what they did not take. Scripts: both can now end with **exit code 2** where they ended with 0.

- **A file whose content changed while its size and time did not** (a VeraCrypt container, by default, or a file damaged on
  the source drive) sent you in circles: `stage` left it out and said to scan again, and `scan` found it unchanged. Now
  `stage` remembers it (new optional field `reread`) and the next `scan` reads it again, without `--full`. `scan` names
  such files in a WARNING: if you did not change them, the version on the disc may be the good one. A plain scan still
  cannot see such a change by itself: run `scan --full` now and then.
- `stage` ends with exit code 2 when it left files out, and says how many.
- `scan` lists the files and folders it could not read at the end, and then ends with exit code 2.
- `scan` lists links and junctions, which it does not follow: before, it skipped them without a word. What is not really
  a link but carries the same mark in Windows (cloud files, deduplicated drives) is now read like any other file.
- `find`, `restore` and `verify --files` look for a hash only from 6 characters on. `restore D:\out ad` also took
  every file whose hash happens to start with `ad`, about one in 256.
- **Passphrases**: a new password can also be 20 characters or more, 8 of them different, without capitals, digits or
  special characters (`correct horse battery staple`).
- `restage` tells a source file that changed from one that this version only compresses to another size than the version that wrote the
  disc, and names that version. (No version so far does; a test now watches the compressed bytes.)

## 0.13.1 - 2026-12-13

Fixes for ways to lose data. Two of them need something from you, see **Check** below.

- **An empty file no longer hides the file stored right after it on a disc.** An empty file takes no bytes, so both
  start at the same position, and everything that told a disc's copies apart by position kept only one of them:
  `verify --deep` skipped the other file and reported a problem with the manifests of an intact disc, `scandisc`
  dropped one of the two, and **`restage` without `--from` left zeros in place of the file** - and `verify --deep`
  passed the result. Discs as `stage` wrote them are fine, and the format does not change.
  **Check** any disc that an older version rebuilt with `restage`: `verify <label> <drive> --deep` finds the files
  that are missing on it, and they count as pending again.
- `stage` no longer stops with `Could not find a part of the path … manifest.enc` when only empty files are pending.
  They wait for the next disc that has data (exit code 2 until then).
- **One command at a time changes a catalog.** Two at once (a `stage` during a long `scan`, say) both reported success,
  and the one that finished last silently undid what the other had saved. Now the second one is refused and names the
  one that is running; commands that only read still run meanwhile. `verify` does not block anything while it reads a
  disc: it records what it found at the end, in the catalog as it is then, and waits if another command is changing it.
  A save also refuses to go over changes the command has not read. **Check**: if you ran two commands at once before, scan
  again, and compare `discloak discs` with the discs you have (`scandisc` brings one back).
- **A catalog that has lost its `discloak.key` is no longer taken for "no catalog".** The advice was to run `init`, which
  made a new, empty catalog over the old one. Now nothing runs on it, `init` included, and the message says which key is
  missing and where to get it; `init --key-from <disc>` puts the key back, if it is the right one, and changes nothing
  else. `init` writes the key before the catalog, so one that is cut off cannot leave such a folder.
- **A crash or power cut during or right after a save no longer leaves files full of zeros.** `discloak.key`, the catalog
  files, their older versions and the mirror are on the disk before they take their names. A save first writes all its
  new files and then switches them in one go, so it can hardly be caught half-way, and one that fails (a full drive) leaves the catalog
  as it was. A file another program has open for a moment is waited for.

## 0.13.0 - 2026-11-16

- **Sequential packing**: `settings set packing sequential` (or `plan` / `stage --packing sequential` for one run)
  lays the pending files onto discs in the order of the source folders, as Explorer sorts them (folder by folder,
  subfolders first, `Track 2` before `Track 10`), disc after disc - so a folder's files (a music album) stay together,
  except where a disc ends. A file that does not fit starts the next disc; nothing goes back to fill the space left.
  The second copies follow the first ones on discs of their own: copies never share a disc, whichever packing a run
  used. `plan` shows where each disc's stretch starts and ends; `stage --max-discs` takes the next discs of the
  sequence. The default stays `largest` (largest file first, the fullest discs). New setting `packing` in the
  catalog's settings (older versions ignore it).
- `verify G:\` - the label can be left out: the disc names itself in its `disc.json`. Given, it is still checked
  against it; it is needed only when `disc.json` cannot be read.
- The `--help` of the longer commands (verify, stage, scan, plan, restage, catalog, password, init, settings and
  others) is laid out in sections - a short description, then what it does, options and progress, each on its own -
  instead of one block of text.

## 0.12.0 - 2026-11-15

- A damage mark records the packs that read back wrong (new optional field `damagedPacks`), and goes once **those
  packs** read back with the catalog's hash: `verify --packs 312` is enough, also for a file that spans many packs.
  Before, every pack of the copy had to be read again in the same run.
- Damage already in what was staged is told apart (new optional field `damagedAsStaged`): `--deep` finds a file
  damaged although its packs read back exactly as they were written. Reading the packs again cannot clear such a mark
  (before, a plain verify did); only `--deep` reading the whole file intact does. verify says what helps: stage again
  (`discard` a disc not burned yet), or `restage` without `--from` - not burning the packs again, nor `restage --from`,
  which would copy the same bytes back. `find` shows it as `already in what was staged`.
- **verify tells a disc from a folder.** What it finds is recorded in the catalog (damage marks, `unverified`,
  `--mark-burned`) only for a disc in an optical drive. A folder anywhere else - the staging folder, a copy of a disc -
  is checked and its damage reported, but nothing is recorded: before, checking the staging folder could clear a damage
  mark of the disc, and `--mark-burned` on it marked a disc as burned that was not. The output says which it is.
  `--as-disc` takes a folder as the disc (a drive that does not report itself as optical).
- `verify --files <text>` reads only the packs of the matching files on that disc (matched as `find` and `restore`
  match); with `--deep` each is checked whole against its hash.
- `find` shows the packs that hold each copy (`packs 300-380`).

## 0.11.0 - 2026-11-14

- `stage refresh <folder>` brings staged disc folders (not burned yet) up to date, for running just before burning:
  the catalog backup (`_catalog\`) is written again from the catalog as it is now, `_program\` is replaced by the
  program running now (if it is another one), `README.txt` and `discloak.key` are written again if they differ. A disc
  staged a while ago, or together with others (`--max-discs`), then carries the latest catalog and program. Give one
  disc folder or the staging folder. A folder gets what it already has; `--add-catalog` and `--add-program` add the
  missing ones. Packs, manifest, `packs.sha256` and `disc.json` stay as they are. Folders of burned, discarded or
  restaged discs are skipped; a folder whose new files would not fit stays as it was. `--dry-run` shows what would change.

## 0.10.0 - 2026-11-14

- **verify records the copies it finds damaged** in the catalog (new optional fields `damagedUtc` and `damage` on a
  copy; older versions ignore them). Without `--deep`: every file with data in a damaged pack; with it: only the files
  that do not come back intact. A damaged copy no longer counts as a backup: a file still on its source is pending
  again, so the next `stage` makes a new copy; `status` warns, `find` shows the mark, `restore` tries such a copy last.
  A later verify that reads a marked copy back intact removes the mark with a warning (failing, then passing, points
  to unreliable reads or a wearing disc); `restage` of the disc removes the marks too.
- **verify reads again before it calls a pack damaged.** A read that fails, or a pack or chunk that comes back wrong,
  is tried again twice, from the disc itself (past the Windows file cache): a drive or its cable can fail a read once
  and get it right the next time. Such a read is shown as `RE-READ` - the data is intact, but it is a warning sign about
  the disc, the drive or its connection - and counted in the summary. `--retries N` sets how often (0: never).
  `restore` retries the same way.
- `verify --packs 312,680-690` checks only those packs (with `--deep`: decrypts them, checks every file wholly in them
  against its hash, and the part of a file that reaches beyond them) - for a pack that failed once, or one burned again.
- `verify --mark-burned` marks the disc (or its staged session) as burned when everything checked out: every pack,
  every file with `--deep`, and the disc's other files. Otherwise it says why not and leaves it staged.
- After a damaged pack, verify says what to do: on a disc not marked as burned yet, burn only those packs again from
  the staging folder as a new session (if the disc is not finalized; the pack paths and the check to run are printed);
  on a burned disc, how to restore or rebuild it.
- `verify --deep` prints a checked file as `OK       name (size)` or `DAMAGED  name (size): why`, lined up with the
  disc's other files, without the progress in front of it (the status line still shows the progress).
- Docs: the backing-up workflow leaves a new disc open until it has passed `verify`, and keeps the staging folder until
  then; what a damaged pack means for the copies and the ways out; room in the reserve for burning a pack again.
  Getting Started says the same. The file system to burn with: any the disc supports (only BD-R XL needs UDF 2.50 or
  later), no longer UDF 2.50 everywhere.
- Code: `System.Threading.Lock` for the locks that were plain objects.

## 0.9.1 - 2026-11-04

The repository, ready to be public; the program itself is unchanged.

- `README.md` (what Discloak is, getting it, the first commands), `SECURITY.md` (how to report a vulnerability
  privately), `.gitattributes` (LF line endings everywhere but Windows scripts).
- CONTRIBUTING: a section on pull requests, and how a version is released.
- `tools\release.ps1 <tag>` builds a tagged version's release files from a fresh worktree of the tag: the exe with
  its licenses, the source and the release notes (the version's changelog section; no checksum file: GitHub shows
  each file's SHA-256).
- `tools\publish-wiki.ps1` publishes `docs\` to the [wiki](https://github.com/oustish/discloak/wiki): links between
  pages become wiki links, links into the repository full addresses, and a footer names the version and commit.

## 0.9.0 - 2026-11-04

- **Every disc carries the program that staged it**, in `_program\`: `discloak.exe` (self-contained: it needs nothing
  installed, the .NET runtime is inside), its source code (`discloak-0.9.0-source.zip`, the exact code it was built
  from) and the licenses. The plan keeps room for it on every disc (about 40 MB); `--without-program` (stage, plan,
  restage) leaves it out. `verify` checks it (the exe's version is shown, the source zip must open), `restage` adds it
  where the disc's fixed layout still has room.
- The published `discloak.exe` is self-contained (about 37 MB): no .NET runtime to install. Its start takes about
  half a second (it unpacks itself). `THIRD-PARTY-NOTICES-dotnet.txt` holds the notices of the runtime inside it.
- One save brings a catalog from before 0.8.0 entirely to the new names: every part of it still in the old format
  is written again, also the parts of the file list the command did not read.
- `discard` gives a disc's number back: the next disc takes the number after the highest one still in the catalog
  (stage 4 discs, burn the 1st, discard the others: the next is the 2nd again; burn the 4th instead, and the next is
  the 5th - free numbers below a disc that stays are not reused). Lost and destroyed discs keep their numbers.
- Fixed: a catalog from before the label counter existed continues after its highest label number again; 0.8.0
  looked only at labels starting with `DISC-`, not the old default `BDXL-`. Now every label counts, whatever its prefix.
- The README on every disc, the catalog backup's README and `discloak version` name the project's home:
  https://github.com/oustish/discloak.

## 0.8.0 - 2026-11-04

**bdxl is now Discloak.** The command and the exe are `discloak` (`discloak.exe`); everything else follows:

- Environment variables: `DISCLOAK_PASSWORD`, `DISCLOAK_NEW_PASSWORD`, `DISCLOAK_RECOVERY_KEY`, `DISCLOAK_AGENT`,
  `DISCLOAK_AGENT_PIPE`. The old `BDXL_*` names are not read any more.
- The agent lives in `%LOCALAPPDATA%\discloak`; an agent started by bdxl is not found by Discloak (`bdxl lock`, then
  `discloak unlock`). `%LOCALAPPDATA%\bdxl` can be deleted.
- New discs are labelled `DISC-0001`, ... by default (a catalog that set its own prefix keeps it).
- New files get new format names: `discloak.key` (key file, format `discloak-key-2`), `discloak-pack-1` (`disc.json`),
  `DCLKPAK1` (packs) and `DCLKENC2` (catalog files, manifests). **Everything bdxl wrote is read as it is**, under its
  old names (`bdxl.key`, `bdxl-key-2`, `bdxl-pack-1`, `BDXLPAK1`, `BDXLENC2`) - burned discs forever. A catalog's
  `bdxl.key` becomes `discloak.key` on its next save; a disc with a session appended now holds both key files.
- Once Discloak has saved a catalog, or staged a disc, bdxl (0.7.1 and before) cannot read it any more.
- Before 1.0.0 a breaking change like this one raises the minor version (CONTRIBUTING.md).

## 0.7.1 - 2026-11-03

- License: [PolyForm Shield 1.0.0](LICENSE.md) - free to use for any purpose, not to build a competing product on;
  [LICENSING.md](LICENSING.md) explains it and sets the rules for the name and the format names.
  [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) holds the licenses of the components in `bdxl.exe`. `dotnet publish`
  puts all three next to the exe.
- `bdxl version` shows the copyright and the license.

## 0.7.0 - 2026-11-03

- `catalog import` wipes the plain export once the import is saved: every file in the folder overwritten with random
  bytes and deleted, and the folder removed. `--keep` leaves it. A folder with subfolders or links, or one that looks
  like a catalog, is refused before anything is imported.
- Fixed: `cost report` lines up its columns for labels longer than 12 characters (and amounts of any size); `discs`
  lines up labels of different lengths.

## 0.6.0 - 2026-11-03

The first numbered version. What bdxl does at this point:

- **Catalog**: every file with its SHA-256, the discs and the blank discs, encrypted with a master key that the password
  (Argon2id) and an optional recovery key unlock; integrity check with HMAC, version history and rollback, mirror,
  backups with Reed-Solomon repair data, key rotation, the `unlock` agent.
- **Planning and staging**: discs filled exactly (sectors, file system entries, the manifest), the fullest disc first,
  files split across discs (`--split`), several copies per location (`copies`), duplicates stored once, compression per
  location (zstd), sessions appended to a burned disc (`--append`).
- **Discs** (format `bdxl-pack-1`): every file laid end to end in one stream, cut into 64 MiB packs, each encrypted on
  its own (AES-256-GCM); the manifest encrypted and padded. Nothing on a disc shows file names, sizes or count.
- **Checking and recovery**: `verify` (pack hashes, `--deep` decrypts every file, `--no-cache` reads past the Windows
  file cache, and the disc's other files: disc.json, packs.sha256, manifests, bdxl.key, `_catalog`), `restore` (from
  any mounted copy, a damaged spot costs only its files), `restage` (rebuilds a disc, reusing its intact packs),
  `scandisc` (a catalog rebuilt from the discs).
- **Progress**: `scan`, `verify`, `stage`, `restore` and `restage` show progress, speed and time left.

New in this version:

- `bdxl version` (and `bdxl --version`): the version, Debug or Release, the commit and branch it was built from (`*`:
  with uncommitted changes) and the build time.
- Every staged session records the build that made it: `"createdBy"` in `disc.json`, and in the catalog per session
  (`discs` shows it).
- Compressed copies record their codec (`"codec": "zstd"`) in the catalog and in the manifest. A copy without one (staged
  before 0.6.0) is zstd; a codec this version does not know is refused with the reason, not reported as damage.
