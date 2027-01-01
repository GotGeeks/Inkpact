# Contributing to Inkpact

Inkpact is a self-hosted notes app with real-time collaboration, licensed AGPL-3.0 with no paid features. Contributions are welcome. Please open an issue before starting anything large, so we can agree on the approach first. A rough idea or a question goes in the [discussions](https://github.com/GotGeeks/Inkpact/discussions). Everyone keeps to the [code of conduct](CODE_OF_CONDUCT.md).

Read `docs/architecture.md` for the design and `CLAUDE.md` for the conventions; they apply to people as well as to the coding assistant. Before you change something that people see, read the [style guide](../docs/style-guide.md): the logo, the colours, the parts to build with, and how the text is written.

## Setup

You need .NET 11, Node 26 (Corepack no longer ships with it: install pnpm with `npm install --global pnpm`; the version in `packageManager` is then used automatically), and Docker for the server integration tests.

```bash
pnpm install --frozen-lockfile
pnpm --filter web dev
dotnet tool restore   # installs dotnet-ef, for migrations
dotnet build server
```

Run `pnpm install` before `dotnet test`: the server tests start the real Yjs sidecar (`server/sidecar`), a Node process that needs its dependencies.

**With notes in it.** An empty app shows little. On Windows, one script starts all of it as [the demo](../docs/guides/demo.md), with made-up notes and a database of its own beside the one you develop with:

```powershell
./start-demo.ps1          # the database, the server and the web client, with a menu beside them
./start-demo.ps1 -Fresh   # the same, and the notes as new
./start-demo.ps1 -Dev     # your own development database instead
```

It needs PowerShell 7 and a running Docker, and Windows Terminal shows it at its best. `q` in the menu stops what the script started, apart from the database. By hand, or on another system:

```bash
docker compose -f deploy/docker-compose.dev.yml up -d --wait
dotnet run --project server/src/Inkpact.Api --launch-profile demo
pnpm demo:fill           # in a second terminal, once
pnpm --filter web dev    # and open the address it prints
```

The notes are in [`web/demo/sample.ts`](../web/demo/sample.ts), and the screenshots show the same ones. A new feature that needs something to show gets it there. To begin again: `docker exec deploy-postgres-1 dropdb -U postgres --force inkpact_demo`. To try the demo in the image: `docker build -t inkpact:local .` and `INKPACT_IMAGE=inkpact:local deploy/test-demo.sh`.

The .NET SDK is pinned to an exact version in `global.json`, so every machine and CI build the same way (and so a broken new release cannot stop the build). Dependabot opens a pull request when a newer SDK is out; CI checks that the build works with it, then you merge it. The `dotnet/sdk` image in the `Dockerfile` must hold the same version: Dependabot opens a second pull request for it (it cannot group two ecosystems), and the image check fails until both are merged.

Use pnpm only, never npm or yarn. Ask in the issue before adding a dependency, and say why it is needed.

A new dependency must pass `pnpm check:licenses`. If it fails because the package has no SPDX licence expression (a NuGet package with only a licence URL, say), check the licence yourself and add an entry under `packages` in `.github/license-policy.json` with the real licence and the reason. A licence that is not on the `allowed` list needs a discussion first: it must be compatible with AGPL-3.0.

Dependabot keeps dependencies current in small grouped pull requests (Mondays, with a 3-day wait after a release). It merges only patch and minor updates of tooling by itself, after their checks pass: web dev tooling (lint, types, unit-test tooling, commitlint) and the server's test framework (xunit, the test SDK). Runtime dependencies, the other NuGet packages, Playwright, GitHub Actions and the Yjs group are reviewed and merged by hand.

pnpm itself is pinned in `package.json` (`packageManager`), which Dependabot does not update. `.github/workflows/pnpm.yml` does: on Mondays it opens a pull request with the newest release of the same major that is at least 3 days old, to be merged by hand. Close it to skip that version. To look now, run `gh workflow run pnpm.yml`. A new major is moved by hand; the run warns when there is one.

## Before you open a pull request

```bash
pnpm docs:check
pnpm --filter web lint
pnpm --filter web typecheck
pnpm --filter web test
pnpm --filter sidecar lint
pnpm --filter sidecar typecheck
pnpm --filter sidecar test
dotnet format server --verify-no-changes
dotnet test server
pnpm --filter web e2e   # needs Postgres: docker compose -f deploy/docker-compose.dev.yml up -d --wait
```

`pnpm check` runs all of it (about 8 minutes). You rarely need that: **run `pnpm check:push` before every push**, which looks at what you changed and runs only the checks of those parts, and the end-to-end spec of a screen you changed (`pnpm --filter web e2e e2e/<name>.spec.ts`). `pnpm check:push --dry-run` says what it would run. For a risky change (sync, compaction, the page tree, permissions, sanitising, the import, a migration), run `pnpm check` once when the review is done, or ask a maintainer to start the full run on GitHub.

A pull request's CI only runs the quick checks (the guides, lint, types, unit tests, format and build, commit messages). The merge queue runs the server tests and the end-to-end suite before the merge, so nothing reaches main without them. Main does not repeat them for a commit that passed in the queue. A pull request is merged through the merge queue, which tests it on top of main, so it never has to be brought up to date by hand. A red main is fixed or reverted at once.

 Changing the `Dockerfile`, `deploy/` or the image workflow? Build it (`docker build -t inkpact .`) and run the Playwright suite against it: `docker compose -f deploy/docker-compose.yml -f deploy/docker-compose.e2e.yml up -d --wait` with `INKPACT_IMAGE=inkpact`, `POSTGRES_PASSWORD` and `AUTH_SETUP_CODE=E2ESETUP` set, then `E2E_BASE_URL=http://127.0.0.1:8080 pnpm --filter web exec playwright test`. CI does not: it is too slow there.

 Keep a pull request to one testable slice, with its tests and its translations.

## Guides, screenshots and the website

The guides are Markdown files in [`docs/guides/`](../docs/README.md). You can read them on GitHub, and the same files become the pages of the [website](https://gotgeeks.github.io/Inkpact/). A change that someone notices while using or running Inkpact changes the guide too, in the same pull request.

```bash
pnpm site:dev      # the website at http://localhost:4173, built again on every change
pnpm docs:check    # what CI checks, in a few seconds
pnpm screenshots   # takes the pictures again
```

- **Write for someone who sees Inkpact for the first time.** Say what to do and what they will see, in short steps. How it works inside belongs in `docs/architecture.md`.
- **Name buttons and menus as the app does.** Put a way through the menus in bold with arrows, such as **Settings → About**. The check compares every part of it with `en.json`, and what follows **Settings** with its tabs.
- **A new guide** needs a line in a table of [`docs/README.md`](../docs/README.md). The menu of the website comes from there, and its search box finds the guide by itself.
- **Pictures** are taken by a script, with made-up notes. [How to take and add them](../docs/screenshots/README.md#taking-new-ones).

`pnpm docs:check` finds links that lead nowhere, pictures that are missing or have no description, and menus and settings that the app does not have. The website is published after a merge to main (`.github/workflows/pages.yml`).

**Set up once:** in the repository's Settings → Pages, choose *GitHub Actions* under *Source*. Without it, `pages.yml` builds the website, publishes nothing and says so in its run.

## The logo and the icons

The logo is drawn in one place, [`web/src/brand/mark.ts`](../web/src/brand/mark.ts). After a change there, run `pnpm icons`, which makes every icon file again with Playwright's Chromium (`pnpm --filter web e2e:install`, once), and commit what it writes. [What each file is for](../docs/style-guide.md#the-files).

**Set up once:** GitHub takes two things only by hand.

1. Settings → General → *Social preview*: upload `site/assets/social-preview.png`, and again when the logo changes.
2. Discussions → the pencil beside *Categories*: add one called *Feedback*, with the format *Open-ended discussion*. Its form is `.github/DISCUSSION_TEMPLATE/feedback.yml`, and GitHub shows it only when the category has that name.

## Rules that are not negotiable

- New logic comes with tests.
- No hard-coded user-facing text: add keys to both `en.json` and `nl.json`.
- The Content Security Policy stays strict: no inline scripts or styles, no `eval`, no unsanitised `v-html`.
- Styling is Tailwind with the theme tokens; no arbitrary colours.

## Commits

Commit messages follow [Conventional Commits](https://www.conventionalcommits.org/), for example `feat(editor): add slash menu`. Every commit must carry a Developer Certificate of Origin sign-off:

```bash
git commit -s -m "fix(sync): close dead sockets"
```

The `-s` flag adds `Signed-off-by: Your Name <you@example.com>`, which certifies that you wrote the change or have the right to submit it under the project license ([developercertificate.org](https://developercertificate.org/)). CI checks both the format and the sign-off.

Pull requests are merged with **Squash and merge** (the only way the repository allows): main gets one commit per pull request, whose message is the pull request's title and description. So the **title** is a conventional commit, and it is what the release notes list; the description holds no `feat:` or `fix:` lines of its own, which would be listed again. The commits on the branch are checked for their format and sign-off before the merge.

The commit types decide the release notes: `feat` (Features), `fix` (Fixes), `perf` (Performance) and `revert` are listed; `docs`, `test`, `ci`, `build`, `chore`, `refactor` and `style` are not. A change that needs care when updating says so in a `BREAKING CHANGE:` footer.

## Releases

A release is one merge. On every push to `main`, release-please keeps a pull request open titled `chore(main): release x.y.z`, with the next version (from the commit types since the last release) and its changelog. Merging it tags the version, makes the GitHub release, and publishes the image as `x.y.z`, `x.y` and `latest`. The image is published only after its checks pass: inspection, backup and restore, the upgrade from the previous release, and Trivy. It is signed, with its SBOM and provenance (`.github/workflows/release.yml` and `image.yml`). Until 1.0 a breaking change raises the minor version.

**Set up once:** release-please needs a GitHub App, because a pull request opened with the workflow's own token runs no checks.

1. Create a GitHub App (Settings → Developer settings → GitHub Apps) with no webhook. Give it repository permissions *Contents*, *Pull requests* and *Issues*, read and write, and let it be installed on any account.
2. Install it on `GotGeeks/Inkpact`, and on `joszz/unraid-community-apps` for the Unraid template's copy (see [the guide for Unraid](../docs/guides/unraid.md)).
3. In this repository's Actions secrets, set `RELEASE_APP_CLIENT_ID` (the App's client id) and `RELEASE_APP_KEY` (a private key made on the App's page).

Without them, `release.yml` makes no release pull request and says so in its run.

**Security fixes between releases.** `image.yml` rescans `edge` and `latest` every Monday and lists the findings that have a fix on the Security tab. `edge` gets those fixes with the next merge to main. For `latest`, run the *Image* workflow by hand on `main` with **rebuild release** on (`gh workflow run image.yml --ref main -f rebuild_release=true`). It builds the newest release again from its tag with today's Ubuntu packages, runs the release's checks, and moves `x.y.z`, `x.y` and `latest` to the new, signed digest. The version and the code stay the same. The rescan at the end of the run updates the Security tab.
