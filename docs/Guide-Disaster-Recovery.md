# Disaster Recovery

[Home](Home.md) › Disaster Recovery

| What happened | Go to |
|---|---|
| A command says the catalog failed its integrity check | [The catalog is damaged](#the-catalog-is-damaged-or-fails-its-check) |
| The catalog folder is gone (disk died, deleted) | [The catalog is lost](#the-catalog-is-lost) |
| A command says the catalog has lost its `discloak.key` | [The key file is lost](#the-key-file-is-lost) |
| You forgot the password | [Forgotten password](#forgotten-password) |
| A disc fails `verify`, cannot be read, or is lost | [A disc is damaged or lost](#a-disc-is-damaged-or-lost) |
| A catalog backup is damaged | [A catalog backup is damaged](#a-catalog-backup-is-damaged) |

---

## The catalog is damaged or fails its check

Every command checks the catalog first and refuses to work on a damaged one (exit code 4).

1. See what is wrong:
   ```
   discloak catalog check
   ```
   It lists each problem: a file damaged, altered, missing, written with another key, or a hash list that fails its
   HMAC (files from different saves mixed together).
2. Pick a way out:
   - **Take it from the mirror**, if you have a [catalog mirror](Guide-Mirror.md) (the message says whether it
     checks out): the most recent state, nothing lost:
     ```
     discloak catalog mirror restore
     ```
   - **Go back to an earlier version** (one is kept before every command that changed the catalog):
     ```
     discloak catalog history
     discloak catalog rollback 20261030-091500-stage
     ```
     Then re-run what happened after that version, e.g. `discloak scan`. Discs staged after it can be brought back with
     `discloak scandisc <disc> --update` (or `scandisc` if the disc is unknown to that version).
   - **Restore a catalog backup** (from a disc's `_catalog` folder or a `catalog backup create` folder):
     ```
     discloak catalog backup verify G:\_catalog --repair      (only if it reports damage)
     discloak catalog backup restore G:\_catalog --force
     ```
     The current catalog is kept in history first, and your current password stays.
   - **Accept the current state**: only if every file still decrypts and you believe the content is right (for
     example after a hash file got out of step):
     ```
     discloak catalog accept
     ```

## The key file is lost

`The catalog in … has lost its discloak.key`: the catalog's files are there, but the file that opens them is not. Do not
start a new catalog in that folder (Discloak refuses to), just put the key back:

- from the [mirror](Guide-Mirror.md): `discloak catalog mirror restore`
- from a disc or a catalog backup:
  ```
  discloak init --key-from G:\ --catalog <the catalog folder>
  ```
  It asks for the password that key file was written with (`--recovery`: the recovery key), checks that it holds the key
  the catalog is encrypted with, and changes nothing else. Use the newest disc: after a key rotation, older discs do not
  have the newer key.

## The catalog is lost

You need the password (or the recovery key) and either a catalog backup or the discs themselves. You do not need a
copy of Discloak: every disc staged since 0.9.0 carries the one that made it, `_program\discloak.exe`, which runs with
nothing installed (run it from the disc, or copy it to a folder first).

(A disc staged since 0.15.0 can have damage in its manifest, `discloak.key` or `disc.json` and still do all of this:
`_repair\` on the disc rebuilds them as they are read.)

### With a catalog backup (best)

The newest backup is usually on your newest disc (`stage --with-catalog`) or in a `catalog backup create` folder.

1. Check the backup; repair it if needed (no password needed):
   ```
   discloak catalog backup verify G:\_catalog
   discloak catalog backup verify G:\_catalog --repair
   ```
2. Restore it into a new, empty catalog folder:
   ```
   discloak catalog backup restore G:\_catalog --catalog D:\discloak-catalog
   ```
   It asks for the password that was valid when the backup was made (or use `--recovery` for the recovery key).
3. Bring it up to date:
   - discs staged after that backup: `discloak scandisc <disc>` for each (their manifests list their files);
   - your sources: `discloak scan`.
4. Optional: `discloak password change` if you want today's password back.

### Without a catalog backup: from the discs

Every encrypted disc carries the catalog's key file (`discloak.key`) of the day it was staged.

1. Start a new catalog with the key of your **newest** disc. It knows every older key too, under the newest
   password:
   ```
   discloak init --key-from G:\ --catalog D:\discloak-catalog
   ```
   It asks for the password that was valid when that disc was staged (or use `--recovery`).
2. Read every disc into it:
   ```
   discloak scandisc G:\ --catalog D:\discloak-catalog
   ```
   Repeat for each disc. Files are recorded under their real paths from the encrypted manifests.
3. Rescan your sources, if any are left (`discloak scan <folder> --name <alias>`, using the same aliases), and
   re-register your blank discs (`discloak blanks add …`).

> Only have an old disc and its old password? `init --key-from` on that disc works too, but that catalog then has
> only the keys up to that disc's day: discs staged after a later key rotation stay closed to it.

## Forgotten password

- **First, find out which password you have:** `discloak password check` tries one password without changing anything
  and says when the catalog's password was set, so you can look for the entry (or entry history) of that date.
  `discloak password check <disc>` does the same for a disc. See [Checking a password](Guide-Security.md#checking-a-password).
- **With the recovery key:**
  ```
  discloak password change --recovery
  ```
  Type (or set `DISCLOAK_RECOVERY_KEY` to) the recovery key, then a new password (pasted twice from your password manager, then confirmed).
- **Without the recovery key, but you remember an older password:** discs staged while that password was valid still
  open with it. `discloak init --key-from <such a disc> --catalog D:\recovered` starts a catalog that reads them.
- **Neither:** the data cannot be decrypted. That is the point of the encryption.

## A disc is damaged or lost

With [several copies](Guide-Copies.md) nothing is lost yet: `restore` takes the files from another disc, and
`lost` / `destroyed` make the next `stage` plan the missing copy again. Without them:

1. Check it:
   ```
   discloak verify DISC-0005 G:\
   ```
   `DAMAGED pack N` lines name the damaged packs, and below them the files that have data in them (exit code 3).
   No password is needed for this; `--deep` also decrypts and checks every file. The copies it finds damaged
   are marked in the catalog and no longer count: files still on their source are pending again
   ([What verify records](Guide-Backing-Up.md#damaged-copies)).
2. Save what can be saved first, if the files no longer exist elsewhere:
   ```
   discloak restore D:\Rescue "*" --mount G:\
   ```
   Only the parts of the packs each file needs are read, so a damaged spot costs only the files with data in it;
   everything else is restored. Files with a copy on another mounted disc are taken from there. For the files it lists
   as FAILED, run it again with `--salvage`: it keeps [what can be read of them](Guide-Restoring.md#damaged-files).
3. Mark the disc:
   ```
   discloak lost DISC-0005 --reason "unreadable"          (it may still turn up: 'found' undoes it)
   discloak destroyed DISC-0005 --reason "broken"         (final)
   ```
   Files that are still on their source become **pending again**: the next `stage` puts them on a new disc.
   Files that exist nowhere else are listed as **DATA LOST** (exit code 2).
4. Either stage the pending files normally (`discloak stage …`), or **rebuild the same disc** to burn it again:
   ```
   discloak restage DISC-0005 E:\Staging --from G:\
   ```
   - The disc keeps its layout. Every pack of the damaged disc (`--from`: the disc itself, or copies of its packs)
     whose hash still matches is copied as it is; only the damaged packs are rebuilt, from the current source
     files (if their hash still matches) - so files that are gone from their source survive as long as their packs do.
     A pack with a file that `verify --deep` found *already damaged when it was staged* is rebuilt too, although its hash matches; if
     its source files are not all there, it is copied and that file stays marked as damaged (exit code 2).
   - Every rebuilt file is checked against the catalog. Without `--allow-partial`, nothing is staged if any file
     cannot be rebuilt; with it, such files are left out (and no longer count as being on the disc).
   - Burn it, then `discloak verify DISC-0005 G:\` and `discloak burned DISC-0005`.
   - Ctrl+C keeps what was rebuilt as `E:\Staging\DISC-0005.partial`; run again with `--from E:\Staging\DISC-0005.partial`.
5. A lost disc that turns up: `discloak found DISC-0005`, then `discloak verify DISC-0005 G:\`.

## A catalog backup is damaged

```
discloak catalog backup verify G:\_catalog            # which files are damaged, and whether they can be repaired
discloak catalog backup verify G:\_catalog --repair   # fix it in place
```

`discloak verify <label> G:\` checks a disc's `_catalog` too, along with the disc's packs. A spot on the disc that
cannot be read counts as damage, which the repair data rebuilds like any other.

A backup on a burned disc cannot be changed: copy the `_catalog` folder to your disk and repair the copy.

Each file carries Reed-Solomon repair data (25% by default; `--parity-percent` when creating). No password is needed
to check or repair. A file damaged beyond its repair data is reported `UNRECOVERABLE` (exit code 3); use another
backup or another disc's `_catalog`.

## A run was interrupted (power cut, crash)

- Ctrl+C never cuts a catalog save short: it waits until the save is complete. A power cut or crash *during* a
  save can leave the catalog failing its check; roll back to the version kept before that command
  (`catalog history`, `catalog rollback <id>`), then repeat the command.
- An interrupted encryption of an old plaintext catalog is undone or finished automatically at the next start.
- An interrupted `stage` leaves a folder that is complete for what it holds (burn it or `discard`).
- An interrupted `restore` or `scan` continues when you run it again.
