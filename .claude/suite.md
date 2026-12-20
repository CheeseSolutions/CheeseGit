# Working in a CheeseSolutions app

Managed by CheeseHub (`templates/.claude/suite.md`, ADR 0025): do not edit it in an app. Change it in the hub and
roll it out with `cheese sync`. The app's own `CLAUDE.md` imports this file and adds only what is specific to the app.

This app is part of the CheeseSolutions suite. The suite's standards, decisions and playbooks are in CheeseHub
(https://github.com/CheeseSolutions/CheeseHub): `docs/standards/requirements.md` lists the rules;
`work/migrations/<app>.md` tracks this app's open suite work.

## Finding the hub
- A local clone of CheeseHub is required. Its path is in the environment variable `CHEESEHUB_REPO` (set once by the
  user, in the shell profile or in `env` of `~/.claude/settings.json`). Read it with `echo "$CHEESEHUB_REPO"`.
- If it is unset or does not point at a CheeseHub clone, ask the user where the hub is (and suggest setting the
  variable). Never guess a path such as `../CheeseHub`.

## Git and GitHub
- MUST work on a feature branch from an up-to-date `main`: one change per branch and pull request. Never commit to
  `main` or push it.
- MUST sign off every commit (DCO): `git commit -s`. The `dco` check fails a PR with an unsigned commit; fix it with
  `git rebase --signoff main` and a force-push of the feature branch.
- MUST stage named paths (`git add <path>`), not `git add -A` or `git add .`, and check `git status` for stray files.
- MAY push feature branches and open pull requests without asking. Write the PR description for reviewers: what
  changes, why, and how it was checked.
- MUST NOT merge a pull request, create a tag or release, dispatch a release workflow, or change repo settings or
  secrets without the user's explicit approval for that action, each time. Approval for one action does not carry
  over to the next.
- PRs are squash-merged (the repo allows nothing else); `main` is protected and CI must be green.

## Before pushing
- `dotnet format --verify-no-changes --severity warn` (the CI style check), the build (warnings are errors), and the
  tests: `dotnet test`.
- `dotnet tool restore && dotnet cheese doctor --strict`: the repo against the suite standards. A deliberate deviation
  goes in `cheese.json` → `exceptions` with its reason, never silently.
- A user-visible change adds a changelog fragment: `dotnet cheese changes add --type <added|changed|fixed|removed|security|deprecated> --summary "..."`
  (or the `write-changelog-fragment` skill). Internal changes need none; their PR gets the `no-changelog` label.

## CI and releases
- Wait on CI with `"$CHEESEHUB_REPO/tools/wait.sh" pr <App>#<number>` (run it in the background and wait for it to
  exit; `"$CHEESEHUB_REPO/tools/wait.sh"` alone prints its other modes). Report a failure with its log; do not merge
  around it.
- A release: dispatching `release.yml` opens a "Release vX.Y.Z" PR (the version comes from the fragments); merging it
  tags the version and builds every package. Both steps need the user's approval.
- Renovate opens the "Update CheeseHub" PRs that bring new hub versions; review and merge them like any PR.

## What lives in the hub
- Managed files (`.editorconfig`, `.gitattributes`, `.claude/`, `.github/workflows/dco.yml`, `nightly.yml`,
  `nightly-watch.yml`, `changelog-label.yml`, the community files) come from CheeseHub's `templates/`: `cheese sync` writes them and
  `cheese doctor` checks them. Change them in the hub, not here.
- Suite-wide decisions are recorded in the hub (`work/decisions.md`, ADRs in `docs/adr/`). Do not rely on personal or
  agent memory for anything about the suite: if it matters across machines or people, write it in a repo.
- Coding conventions: CheeseHub `docs/standards/coding.md`.
