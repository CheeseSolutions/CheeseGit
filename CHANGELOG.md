# Changelog

All notable changes to this project are documented in this file. The format is based on
[Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and this project adheres to
[Semantic Versioning](https://semver.org/spec/v2.0.0.html). It is generated from `changes/unreleased/` at each
release (`dotnet cheese changes release`).

## [0.11.0] - 2026-12-22

### Changed
- Cloning shows git's progress: the phase and its count, the transfer size and speed, and a bar. A large clone no longer looks stuck.

### Fixed
- A refresh that keeps failing shows one alert, which goes away once refreshing works again.
- The Flatpak includes Git LFS. Without it, repositories that use LFS could not show their changes and raised one error after another.

## [0.10.0] - 2026-12-10

### Added
- CheeseGit keeps a log in its data folder (`logs/`), which helps when reporting a problem.

  `CHEESEGIT_LOG_LEVEL=Debug` writes more detail. The newest 10 files are kept, each at most 8 MB.

- Settings has a "Nightly builds" option to follow the daily builds of the newest changes.

  It takes effect after a restart. Turning it off keeps the installed nightly until a newer stable release comes out;
  CheeseGit never installs an older version.

### Changed
- Settings now live in the CheeseSolutions folder (`CheeseHub/CheeseGit` in the usual config folder) and move there by themselves on the first start.

  Windows: `%APPDATA%\CheeseHub\CheeseGit`; Linux: `~/.config/CheeseHub/CheeseGit`; macOS:
  `~/Library/Application Support/CheeseHub/CheeseGit`. A settings file that cannot be read is kept as
  `settings.json.broken` instead of being overwritten.

- Colours follow the shared CheeseSolutions palette: slightly deeper dark backgrounds, **warnings in orange** (no longer the same amber as the accent), a new set of code colours in diffs, and graph lanes that are easier to tell apart in every theme. **System** now also switches to High contrast when your desktop asks for it.
- The update banner and What's new look and read as in the other CheeseSolutions apps: the buttons are "Restart now" and "When I quit" (now the main button), and "Check for Updates" names the version you have.
- New icons and title bar, shared with the other CheeseSolutions apps: the icons come from the Lucide set, so most of them look different; the title bar shows the CheeseGit app icon; and on macOS the system's window buttons stay at the top left.

### Fixed
- A regular install no longer turns into a nightly (or the reverse) when both were used on the same computer: an update downloaded by one copy is now installed only by that copy.

## [0.9.0] - 2026-12-08

### Added
- The diff view can show the unchanged lines between and after changes: step through them 20 lines at a time from a hunk's header, click the header to show the whole gap, or show the rest of the file below the last change.
- Nightly builds: every day that `main` changed, a build of every platform is published as a pre-release on the releases page. A nightly install updates to newer nightlies; regular installs never see them.

### Changed
- CheeseGit's app id is now `io.github.CheeseSolutions.CheeseGit` (it was `io.github.LPeter1997.CheeseGit`). Installed copies keep updating as before. If you added the AppImage to your applications menu, CheeseGit updates that entry by itself.
- CheeseGit is now licensed under the GNU General Public License v3.0 or later (previously MIT).

  Versions up to 0.8.2 stay available under MIT. Every build now includes CheeseGit's licence and a list of the
  bundled third-party components with their licences (`THIRD-PARTY-NOTICES.md`).

- The app icon uses the same colours as the other CheeseSolutions apps.

### Fixed
- CheeseGit no longer crashes when the repository open in a tab is moved or deleted while the history is loading commit details. The affected rows stay blank and fill in once the repository is back.
- Starting an action such as switching branches or fetching no longer sometimes shows a stray error alert. The error came from a background refresh that the action had stopped, and was seen on Windows.
