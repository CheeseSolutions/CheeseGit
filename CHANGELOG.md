# Changelog

All notable changes to this project are documented in this file. The format is based on
[Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and this project adheres to
[Semantic Versioning](https://semver.org/spec/v2.0.0.html). It is generated from `changes/unreleased/` at each
release (`dotnet cheese changes release`).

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
