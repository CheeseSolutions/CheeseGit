# Development

## Prerequisites

| OS | Needed |
|---|---|
| All | .NET 11 SDK (`global.json`: 11.0.100 or a later feature band); git 2.34 or later; nuget.org reachable for `CheeseSolutions.Sdk` |
| Linux | For Native AOT (`dotnet cheese publish`/`package`): clang and the zlib headers (`zlib1g-dev` / `zlib-devel`). Packaging: `squashfs-tools` (AppImage) and nfpm or podman/docker (.deb, .rpm) |
| macOS | Xcode command line tools (`xcode-select --install`) for Native AOT |
| Windows | Visual Studio or the Build Tools with "Desktop development with C++" (the MSVC linker) for Native AOT |

`dotnet build`, `dotnet test` and `dotnet run` need only the SDK and git. Native AOT does not cross-compile between
operating systems: package each OS on that OS.

## Build, run, test

```sh
dotnet build
dotnet test                                          # both suites; tools/test-matrix.sh adds the hostile git profiles
dotnet run --project src/CheeseGit.App
dotnet format CheeseGit.slnx --severity warn         # fix code style (CI checks it with --verify-no-changes)
dotnet tool restore                                  # once: the cheese tool and vpk
dotnet cheese doctor --strict                        # the repo against the CheeseHub standards
```

Code style comes from `.editorconfig`, which CheeseHub manages: change it there, not here. Style breaks are build
errors. [testing.md](testing.md) covers the suites, profiles, fixtures and snapshots.

## Package and release

```sh
dotnet cheese publish -r linux-x64                   # Native AOT publish + the size budget in cheese.json
dotnet cheese package -r linux-x64 --version 0.1.0   # every format of the RID, on its own OS
```

[release.md](release.md) has the packages per OS, updates, CI and how to make a release.

## Environment variables

- `CHEESEGIT_CONFIG_DIR`: the settings folder (default: CheeseHub's config-paths standard, `CheeseHub/CheeseGit`).
- `CHEESEGIT_WAYLAND=1`: native Wayland (also a setting).
- `CHEESEGIT_UPDATE_SOURCE=<folder or URL>`: read updates from vpk output instead of GitHub ([release.md](release.md)).
- `CHEESEGIT_SNAPSHOT=out.png` and the other `CHEESEGIT_SNAPSHOT_*` options: render the window to a PNG and exit
  (`CLAUDE.md`).
- Tests: `CHEESEGIT_TEST_PROFILE`, `CHEESEGIT_LARGE_TESTS`, `CHEESEGIT_LARGE_REPO`, `CHEESEGIT_GRAPH_REVIEW`,
  `CHEESEGIT_UPDATE_GRAPH_CORPUS` ([testing.md](testing.md)).
