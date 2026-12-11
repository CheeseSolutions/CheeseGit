<div align="center">
  <img src="src/CheeseGit.App/Assets/icon.png" width="128" alt="CheeseGit icon">

  # CheeseGit

  **A free and open-source git client that looks and works the same on Windows, macOS and Linux.**

  <!-- cheese:badges -->
  [![CI](https://img.shields.io/github/actions/workflow/status/CheeseSolutions/CheeseGit/ci.yml?branch=main&label=CI)](https://github.com/CheeseSolutions/CheeseGit/actions/workflows/ci.yml)
  [![Latest release](https://img.shields.io/github/v/release/CheeseSolutions/CheeseGit?label=release)](https://github.com/CheeseSolutions/CheeseGit/releases/latest)
  [![Nightly](https://img.shields.io/github/v/release/CheeseSolutions/CheeseGit?include_prereleases&label=nightly)](https://github.com/CheeseSolutions/CheeseGit/releases)
  [![License: GPL-3.0-or-later](https://img.shields.io/badge/license-GPL--3.0--or--later-blue)](LICENSE)
  ![Platforms: Linux | Windows | macOS](https://img.shields.io/badge/platforms-Linux%20%7C%20Windows%20%7C%20macOS-lightgrey)
  <!-- /cheese:badges -->
</div>

CheeseGit is a git GUI client for everyday work: staging, history, branches, remotes and conflicts. Windows, macOS
and Linux (X11 and Wayland) all get the same app, with the same look and the same features.

## Features
- **Staging:** stage and unstage whole files or single lines, discard changes, commit, and undo the last commit.
- **Diffs:** unified or split, with syntax highlighting and search. Show the unchanged lines between and after
  changes. Images are shown side by side, and Git LFS files show their contents rather than their pointers.
- **History:** a commit graph that loads large histories quickly. Search the whole history, choose which branches to
  show, and check out any commit.
- **Branches:** find, switch, create and delete branches, and merge with a warning when a conflict is coming.
- **Remotes:** fetch, pull, push and publish with progress and cancel. Credentials, passphrases and host keys are
  asked for in the app.
- **Cherry-pick and revert** one or more commits from the history.
- **Conflicts:** pick the current side, the incoming side or both, or open your own merge tool.
- **Stash**, light, dark and high-contrast themes, and in-app updates.

## Screenshots
| Dark | Light |
|---|---|
| ![The staging view: changed files on the left, a diff with syntax highlighting on the right](docs/screenshots/changes.png) | ![The branch dropdown](docs/screenshots/branches.png) |
| ![The history view: a commit graph with merged branches and the selected commit's changes](docs/screenshots/history.png) | Not yet |

## Install
<!-- cheese:install -->
**[Download the latest release](https://github.com/CheeseSolutions/CheeseGit/releases/latest)**

| OS | Recommended | Also available |
|---|---|---|
| Windows | Setup.exe (per user, no admin) | Portable zip. winget: not yet |
| macOS | .dmg | .pkg, zip. Homebrew: not yet |
| Linux | [Flatpak](https://cheesesolutions.github.io/flatpak/io.github.CheeseSolutions.CheeseGit.flatpakref) (`io.github.CheeseSolutions.CheeseGit`) or AppImage | [apt/dnf repo](https://cheesesolutions.github.io/packages/) (`cheesegit`), .deb, .rpm, tar.gz. AUR: not yet |

Nightly builds: the pre-releases on the [releases page](https://github.com/CheeseSolutions/CheeseGit/releases); a nightly install updates to newer nightlies.
<!-- /cheese:install -->

Every platform has x64 and arm64 builds. CheeseGit uses the git you already have installed, so git 2.34 or newer must
be on your `PATH`. On Windows, that means [Git for Windows](https://gitforwindows.org/).

Versions up to 0.6.2 were an earlier app built with Tauri. Their built-in updater cannot install this version, so
download it from the releases page instead. CheeseGit picks up your open repositories and settings from the old app.

## Updating
Setup.exe, portable, AppImage and macOS installs update themselves from inside the app. For .deb, .rpm and tar.gz
installs, the app tells you when a new version is out; install the new package. From the apt/dnf repo, your package
manager updates it (`apt upgrade`, `dnf upgrade`), and the Flatpak with `flatpak update`. A nightly install updates only to newer nightlies; a regular
install never gets a nightly.

## Development
You need the [.NET 11 SDK](https://dotnet.microsoft.com/download) (`global.json` pins it) and git. Release builds
also need the Native AOT toolchain of the OS (clang on Linux, Xcode command line tools on macOS, MSVC on Windows):
see [docs/development.md](docs/development.md).

```sh
dotnet build
dotnet test
dotnet run --project src/CheeseGit.App
```

Release builds use Native AOT: a native executable and a few native libraries, with no .NET runtime to install.

```sh
dotnet tool restore                                  # once: the cheese tool and vpk
dotnet cheese publish -r linux-x64                   # or win-x64, osx-arm64, ...
dotnet cheese package -r linux-x64 --version 0.1.0   # every package format of the RID, on its own OS
```

[docs/architecture.md](docs/architecture.md) explains how the code is organised, [docs/testing.md](docs/testing.md)
covers the test suites, and [docs/release.md](docs/release.md) covers packaging and releases.

## Contributing
PRs welcome. Sign off commits (`git commit -s`, DCO) and add a changelog fragment (`changes/unreleased/`). See
[CONTRIBUTING.md](CONTRIBUTING.md).

## License
<!-- cheese:footer -->
[GPL-3.0-or-later](LICENSE). Part of the [CheeseHub](https://github.com/CheeseSolutions/CheeseHub) suite.
<!-- /cheese:footer -->

Versions up to 0.8.2 were released under the MIT licence. The bundled components and their licences are listed in
[THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
