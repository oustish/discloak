# Working on discloak

The app is in [`discloak/`](discloak/), its tests in [`tests/Discloak.Tests/`](tests/Discloak.Tests/), the user documentation in
[`docs/`](docs/Home.md). [`discloak/HANDOFF.md`](discloak/HANDOFF.md) is the map of the code: where things are and the rules
they follow. [`discloak/ENCRYPTION.md`](discloak/ENCRYPTION.md) is the design of the encryption and the disc format.

## Build, test, publish

From the repository root:

```
dotnet build Discloak.slnx -c Release
dotnet test Discloak.slnx -c Release                    # all tests, about half a minute
cd discloak && dotnet publish -p:PublishProfile=win-x64         # one file: publish/discloak.exe
```

`git` must be on the PATH when building: the build records the commit, the branch, whether there were uncommitted
changes, and the build time (see [Versions](#versions)), and puts the source code into the exe (the
`DiscloakSourceZip` target: the working tree as it is - committed, changed and new files, not what `.gitignore`
excludes - which `stage` writes into every disc's `_program\`). Without git it still builds, as "commit unknown" and
without the source. The published exe is self-contained (the .NET runtime is inside): when the runtime version
changes, copy the runtime package's `THIRD-PARTY-NOTICES.TXT` over `THIRD-PARTY-NOTICES-dotnet.txt` (from
`%USERPROFILE%\.nuget\packages\microsoft.netcore.app.runtime.win-x64\<version>\`) and update the version in
`THIRD-PARTY-NOTICES.md`.

When testing by hand, never use the real catalog or the real agent: give a scratch folder with `--catalog`, and set
`DISCLOAK_AGENT=off`.

## Every change

- **Tests**: a change comes with tests that fail without it. The tests use small packs (8 chunks of 8 KiB, set in
  `TestUtil.cs`) and the cheapest password hashing. Tests that read what a command prints, or set `DISCLOAK_AGENT`, are in
  the non-parallel collection (`[Collection(nameof(InterruptTests))]`): `Console.Out` and `Interrupt` are the whole
  process's.
- **Docs**: the command's help text (`Details`), the pages under `docs/` it touches, `discloak/HANDOFF.md` (the code map
  and the test table), and [`CHANGELOG.md`](CHANGELOG.md). A help text longer than a few lines is laid out like
  `verify --help`: a short description, then sections separated by blank lines (`Options:` and others), options in an
  aligned column; lines up to about 118 characters.
- **Formats**: a disc format that has been burned stays readable by every later version (today `discloak-pack-1` and
  `discloak-key-2` key files, and under their names before 0.8.0 `bdxl-pack-1`, `bdxl-key-1`/`bdxl-key-2`, `bdxl.key`).
  The labels inside the cryptography (`"bdxl-enc2 "`, `"bdxl catalog integrity"`, ...) never change: see
  [Files and Formats › Names before 0.8.0](docs/Files-and-Formats.md#names-before-080). Old data is kept in
  `tests/Discloak.Tests/Fixtures/` (written by the old version itself) and read by the tests. New fields are optional: an older discloak ignores them, and a newer one treats a
  missing field as the old behaviour (example: a compressed copy without `codec` is zstd).

## Versions

`major.minor.patch` ([semver](https://semver.org)), in one place: `<Version>` in [`discloak/Discloak.csproj`](discloak/Discloak.csproj).
It is raised by hand, in the commit that makes the change, and the commit message says so:

| Part | Raised for | Example |
|---|---|---|
| major | a disc, catalog or key file format that older versions cannot read; a command or option removed or renamed | a second compression codec (older versions would not read those copies) |
| minor | a new command, option or feature; a new field that older versions ignore | `verify --no-cache`, the disc checks of `verify` |
| patch | fixes, messages and output, speed, docs | a wrong progress percentage |

The lower parts go back to 0 (0.6.3 → 0.7.0). Until 1.0.0, a breaking change raises the minor part instead of the
major one (semver: 0.y.z may change anything), as the rename to Discloak did: 0.7.1 → 0.8.0. Several changes before a publish need only the highest raise among them.
1.0.0 comes when the formats and commands are settled for good.

The build adds the rest (the `DiscloakBuildInfo` target in `Discloak.csproj`): the full version is
`0.6.0+8082b22.20261103T2215Z` - the commit, `-dirty` after it when there were uncommitted changes, and the build time
(UTC). `discloak version` shows it, and every staged session records it (`disc.json` "createdBy", the catalog's
`WrittenBy`), so a disc says which build made it.

**Releasing** a version, from `master`:

1. The version and its `CHANGELOG.md` section are in (raised by the changes since the last release).
2. Tag the merge commit: `git tag -a v0.9.0 -m "discloak 0.9.0"`, then `git push origin master --tags`.
3. Build the release files from the tag: `.\tools\release.ps1 v0.9.0`. It builds in a fresh worktree of the tag
   (so nothing uncommitted can get in) and writes `release\v0.9.0\`: `discloak-0.9.0-win-x64.zip` (the exe, its
   license files and the changelog), `discloak-0.9.0-source.zip` (`git archive` of the tag) and `notes.md` (the
   version's changelog section).
4. On GitHub: a release for the tag, with `notes.md` as its text and the two zips attached (Releases › Draft a new
   release, or `gh release create v0.9.0 release\v0.9.0\*.zip --notes-file release\v0.9.0\notes.md`). No checksum
   file: the release page shows each file's SHA-256.

5. Publish the documentation to the wiki: `.\tools\publish-wiki.ps1`. `docs\` is the source; the
   [wiki](https://github.com/oustish/discloak/wiki) is a copy of it with a sidebar, and every publish overwrites it -
   so a page is changed in `docs\`, never in the wiki. `-DryRun` writes the pages into a folder to look at.

An exe built from uncommitted changes shows `*` in `discloak version` (and `-dirty` on its discs): never release one.

## License

discloak is under the [PolyForm Shield License 1.0.0](LICENSE.md); [LICENSING.md](LICENSING.md) says in plain words what
it allows, and holds the rules for the name "discloak" and the format names. [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)
has the licenses of the components inside `discloak.exe`; a new dependency adds its notice there, word for word from its
package or project. `dotnet publish` puts all three files next to `discloak.exe`; they go with every copy given away.

By contributing a change you agree that it is distributed under the project's license, and that the author may also
license it under other terms (so that separate licenses can be granted for the whole program).

## Branches

- Every change is made on a branch from `master`: `feature/<name>`, or `fix/<name>` for a fix. Its commits carry
  the version raise and the changelog entry.
- When it is done and the tests pass, it is merged into `master` with `git merge --no-ff` (the change stays one unit
  in the history), and the branch is deleted.
- Releases are published and tagged from `master` only, so `master` is always releasable.
- On GitHub: pushing a branch is optional (a backup, or a pull request). Changes from others come as pull requests
  to `master`.

## Pull requests

Welcome, for fixes and for features that fit the project (for a larger change, open an issue first to talk it over).

- One topic per pull request, from a `feature/<name>` or `fix/<name>` branch, against `master`.
- What every change needs (above): tests that fail without it - `dotnet test Discloak.slnx -c Release` passes -,
  the docs it touches, and a line in `CHANGELOG.md` under `## Unreleased` (create it at the top if it is not there).
  Leave `<Version>` alone: it is raised when the change is merged.
- Never break reading what older versions wrote (discs, catalogs, key files): see *Formats* above and the fixtures.
- A security issue is not a pull request or an issue: see [SECURITY.md](SECURITY.md).
- By opening a pull request you agree to the contribution terms under *License* above.

## Commits

- One change per commit, the message saying what changed for the user (the first line) and why (below).
- Commits written with Claude end with `Co-Authored-By: Claude …`.
- Work goes to `master`, pushed to the origin.
