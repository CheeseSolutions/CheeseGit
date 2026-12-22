# Packaging, updates and releases

## Decisions

- **Releases live on GitHub** (`github.com/CheeseSolutions/CheeseGit`): the in-app updater reads them, and GitHub Actions
  has runners for every RID. GitHub is the only remote (the Codeberg repo is archived); `main` is the default branch.
- **Versions** come from the changelog fragments (`changes/unreleased/`, CheeseHub `docs/guides/release-process.md`): a
  new release is above the latest one, nothing else. The old Tauri app's releases (up to 0.6.2) are far below.
- **The Velopack channel is the RID** (`win-x64`, `osx-arm64`, `linux-x64`, …), and `<rid>-nightly` for nightlies: every
  architecture shares one release without file name clashes, and an installed copy keeps updating from its own channel.
- **Linux app id `io.github.CheeseSolutions.CheeseGit`** for the Flatpak, metainfo, desktop files, icons and the windows'
  WM_CLASS / Wayland app id, and the macOS bundle id. Up to 0.8.2 it was `io.github.LPeter1997.CheeseGit`; the AppImage
  rewrites an entry that an older version wrote for the same file, so the launcher keeps matching its windows. The
  AppImage's own desktop entry keeps the old app's `cheesegit.desktop` name, so it replaces that entry.
- **winget id `CheeseSolutions.CheeseGit`** (`LPeter1997.CheeseGit` was never published). The Velopack `packId` stays
  `CheeseGit`: it is the update identity of every installed copy.
- **git and git-lfs are not bundled**, except in the Flatpak, whose runtime has neither. git-lfs is not optional there:
  the user's `~/.gitconfig` makes the LFS filter required, so without it `git status` fails in LFS repositories. Their
  versions are pinned in the template by hand; check git-lfs for security releases before a release.
- **The AOT compiler comes from the SDK** (`global.json`): an SDK picks the ILCompiler it was built with, and that pack
  also supplies the runtime compiled into the binary. A vulnerability advisory on it fails restore (NuGet audit, NU1903;
  warnings are errors). The fix is a newer SDK; if one is not available yet, pin the patched pack with
  `<KnownILCompilerPack Update="Microsoft.DotNet.ILCompiler" ILCompilerPackVersion="…" />` in a `Directory.Build.targets`.

## Packages

`dotnet cheese package -r <rid> --version x.y.z` (CheeseHub `docs/guides/cheese-tool.md`) builds every format of a RID on
that RID's OS, into `artifacts/package/<rid>/releases/`; settings are in `cheese.json`:

| OS | Output |
|---|---|
| Windows | `CheeseGit-<rid>-Setup.exe` (per user, no admin), `-Portable.zip`, `.nupkg` (+ delta) |
| macOS | Velopack `.pkg`, portable zip, `.nupkg`, and a `.dmg` with an Applications link |
| Linux | AppImage + `.nupkg` (in-app updates); distro tarball, `.deb`, `.rpm` (nfpm, or its container through podman/docker) |

- Native AOT does not cross-compile between operating systems; Windows needs the MSVC linker ("Desktop development
  with C++"). There is no single `.exe`: Skia, HarfBuzz, ANGLE and oniguruma stay native DLLs next to the binary.
- `--previous <dir>` (the channel's last release, from `vpk download github`) makes vpk build a delta.
- The distro tarball, `.deb`, `.rpm`, AUR and Flatpak are built with `-p:CheeseUpdater=false` (`distroProperties`): the suite
  updater (CheeseSolutions.Updater) then only shows a "new version available" notice. The packages install to `/usr/lib/cheesegit` with `/usr/bin/cheesegit` as a symlink,
  carry the licence and declare git ≥ 2.34. `desktop-file-validate` and `appstreamcli validate --pedantic` pass.
- `dotnet cheese manifests` fills the Flatpak manifest, AUR `PKGBUILD` and winget manifests (`packaging/**/*.in`) with the
  version and checksums.
- Velopack's authors (the Windows uninstall entry's publisher) are the SDK's `CheeseSolutions contributors`.
- **Flatpak:** published by the CheeseSolutions Flatpak repository (CheeseHub ADR 0021), which fills
  `packaging/flatpak/*.yml.in` for each stable release. It is the distro tarball on `org.freedesktop.Platform` 26.08 with git 2.56 and git-lfs 3.8 built in (the runtime has ssh,
  ssh-agent and gpg). Home and removable media are readable, plus the ssh-agent socket and gnupg. External merge
  tools and hooks that need host programs do not run inside it.
- **Icons:** the master is `packaging/icon/icon.svg` (the suite's colour roles, see CheeseHub
  `docs/standards/icons-branding.md`). The CheeseSolutions SDK renders it at build time (`CheeseAppIcon` in
  `CheeseGit.App.csproj`) to `obj/CheeseGit.ico` (16–64 px DIBs, 256 px PNG), `obj/CheeseGit.icns` and
  `obj/CheeseGit.png` (512 px). `Assets/icon.png` (the UI and the Linux packages) is still committed: when the SVG
  changes, replace it with `obj/CheeseGit.png` from a build.

## Updates

| Copy | Mode | Behaviour |
|---|---|---|
| Setup.exe, portable zip, AppImage, macOS package (Velopack) | In-app | Banner: **Update now** (download, apply, restart), **On exit** (download now, apply after the app exits), **Skip** (remembered), × (ask again next start) |
| deb, rpm, AUR, Flatpak | Notice | The banner says a version exists and links to its release page |
| Dev builds, publish folders | None | No checks |

- The updater reads GitHub releases with no token; pre-releases and drafts are not offered.
- The startup check is silent on failure (offline, rate limits) and can be turned off in Settings; "Check for
  Updates" in the options menu reports errors and "up to date".
- Release notes travel with the update (`vpk pack --releaseNotes`; the GitHub release body for the notice), and the
  new version shows them once as **What's new**. Notes for a version that never got installed are dropped.
- `CHEESEGIT_UPDATE_SOURCE=<folder or URL of vpk output>` replaces the GitHub feed, to try an update before publishing.
  A local round trip (Linux AppImage, "On exit") is verified:

  ```sh
  dotnet cheese package -r linux-x64 --version 0.7.0 -o /tmp/u/v1   # the copy to update (AppImage, or install Setup.exe)
  mkdir /tmp/u/prev && cp /tmp/u/v1/releases/{releases.*.json,RELEASES-*,assets.*.json,*-full.nupkg} /tmp/u/prev/
  dotnet cheese package -r linux-x64 --version 0.7.1 -o /tmp/u/v2 --previous /tmp/u/prev --notes notes.md
  CHEESEGIT_UPDATE_SOURCE=/tmp/u/v2/releases <installed 0.7.0>   # click Update now or On exit
  ```

## Migration from the old app

- Without a `settings.json`, the old app's `state.json` (Tauri's config folder for `com.cheesegit.desktop`) gives the
  open tabs (missing folders dropped), active tab, last parent folder, theme and merge tool, once.
- The AppImage asks once to add itself to the applications menu (the old app's desktop entry feature).
- The old Tauri app's updater reads `latest.json` from the latest release, which new releases no longer carry: old
  installs stop finding updates (accepted; they are not moved to the new app, see `work/roadmap.md`).

## CI

- `.github/workflows/ci.yml` calls CheeseHub's `app-ci.yml`: code style, `cheese doctor --strict`, the changelog
  fragment check on PRs (`no-changelog` label to skip), both test suites on Ubuntu 22.04, Windows and macOS, and an AOT
  publish per OS against the size budget. Runs on every push to `main` and every pull request (its checks are required
  on `main`).
- `.github/workflows/release.yml` calls CheeseHub's `app-release.yml` (below). Optional org secrets enable macOS signing
  and notarization, Windows signing and winget updates. Without them, packages are unsigned.

## Nightlies

- `.github/workflows/nightly.yml` calls CheeseHub's `app-release.yml` with `nightly: true` at 02:17 UTC (or by hand):
  when `main` changed since the last nightly, every RID is built and published as the prerelease
  `vX.Y.Z-nightly.YYYYMMDD`, where X.Y.Z is the next stable version from `changes/unreleased/`. The newest 14 are kept.
- Nightlies are packed on the Velopack channel `<rid>-nightly`. An installed nightly checks GitHub prereleases too
  (`ReleaseSource.IsNightlyChannel`), so it updates to newer nightlies; a stable install stays on `<rid>` and never
  sees them. Users opt in by installing a nightly from the releases page.
- Velopack keeps downloads in one folder per packId (Linux: `/var/tmp/velopack/CheeseGit/packages`), shared by every
  copy. CheeseGit turns off Velopack's apply-on-startup (`Program.cs`), so a pending package is only installed by the
  copy that downloaded it: a stable copy never picks up a nightly's download, or the reverse.

## Making a release

1. Actions → release → Run workflow (optionally a version override). It opens the PR "Release vX.Y.Z" with the
   `CHANGELOG.md` section made from `changes/unreleased/`. Read the notes there (they become the release notes and the
   in-app What's new), fix wording in the PR if needed, and merge it when CI is green.
2. The merge starts the release: every RID is built, the merge commit is tagged and the GitHub release is created.
   The filled manifests are kept as an artifact.
3. "Dry run" builds every RID and uploads the files without releasing anything: use it after packaging changes.
4. Updates only show up from the second release on. Install a release from GitHub and update it on each OS before
   relying on it.
5. winget: submit the first manifest by hand from the release's manifests artifact; with `WINGET_TOKEN`, later
   releases update it.
