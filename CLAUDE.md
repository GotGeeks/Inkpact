# Inkpact

Self-hosted, multi-user notes app with real-time collaborative editing. Replaces Joplin for the maintainer first, then for other self-hosters. AGPL-3.0, no paid features.

- Architecture and decisions: `docs/architecture.md` (frozen v1; change it only when implementation proves it wrong, in the same PR)
- Detail that used to be in the plan: `docs/design-notes/` (import, re-import, links, tags, search, large pages, export, the offline copy). The plan links to each; read a note only when the run touches its subject
- Designs: `docs/design/` (screenshots + `DESIGN.md` with the design tokens)
- Style guide: `docs/style-guide.md` (the logo, which token and component to use when, how text is written). Read it before changing anything people see
- Current phase: **Phase 2 (multi-user and sharing)**. The runs of phases 1A and 1B are done. Manual testing (phone, Unraid behind Traefik, the phase gates) is deferred to one test pass before the first public release (run 2.10b, `docs/test-pass.md`): don't block a run on it; put such checks in the card's "For the test pass" section and add them to `docs/test-pass.md`. Do not build features from later phases unless the issue says so.

## Repository layout

```
server/    ASP.NET Core (.NET 11): REST API, WebSocket sync hub, compaction worker
  sidecar/ Node process running Yjs, the only decoder of Yjs updates (pnpm package, TypeScript run by Node 26, no build)
web/       Vue 3 + TypeScript client (Vite, Pinia, TipTap, Tailwind v4, Reka UI)
desktop/   Electron shell around web/ (phase 3, not yet)
deploy/    docker-compose.yml, docker-compose.demo.yml (filled by web/demo), Unraid template
docs/      architecture, design; guides/ (for users and self-hosters, also the pages of the website), screenshots/ (taken by a script)
site/      builds the website (GitHub Pages) from docs/guides and the screenshots; plain Node, no framework
```

## Commands

```bash
# Client (pnpm only, never npm or yarn)
pnpm install --frozen-lockfile
pnpm --filter web dev
pnpm --filter web test          # Vitest
pnpm --filter web lint          # ESLint incl. vue-i18n rules + Prettier
pnpm --filter web typecheck     # vue-tsc
pnpm --filter web e2e:install   # once: Playwright browsers
pnpm --filter web e2e           # Playwright against the built bundle and the real server (needs Postgres); a git worktree gets ports of its own

# Yjs sidecar (server/sidecar)
pnpm --filter sidecar test      # Vitest
pnpm --filter sidecar typecheck # tsc
pnpm --filter sidecar lint      # Prettier

# Server
pnpm install --frozen-lockfile  # before dotnet test: the tests start the real sidecar, which needs Node 26 and its dependencies
dotnet build server
dotnet test server              # unit + Testcontainers integration (needs Docker); the timing tests run last, alone
dotnet test server --filter "Category!=Slow"   # leaves out the timing tests (5,000-note import, 10,000-page search)
dotnet test server --filter "FullyQualifiedName~Inkpact.Api.Tests.Search"   # one area while working
dotnet format server --verify-no-changes
dotnet ef migrations add <Name> --project server/src/Inkpact.Data

# Postgres for development and e2e (port 5432)
docker compose -f deploy/docker-compose.dev.yml up -d --wait

# Everything
docker compose -f deploy/docker-compose.yml up

# Guides, screenshots and the website
pnpm docs:check                 # seconds: links, pictures, names of menus and settings in the guides, and the site's tests
pnpm site:dev                   # the website on http://localhost:4173
pnpm screenshots [name...]      # takes docs/screenshots again (needs Postgres); without a name all of them, ~2 min
./start-demo.ps1                # Windows, for a person: database, server and web client with made-up notes, in Windows Terminal
dotnet run --project server/src/Inkpact.Api --launch-profile demo   # the same server by hand; fill it once with `pnpm demo:fill`
pnpm icons                      # makes the logo's files again after a change to web/src/brand/mark.ts

# Checks, from quick to complete
pnpm check:push                 # only what the change touches: ~40 s for the client, 1 to 2 min for most server areas, ~4.5 min for everything
pnpm check:push --base origin/<branch>   # only what changed since the last push, for a review fix
pnpm check:push --dry-run       # what it would run
pnpm check:fast                 # ~1 min: docs:check, lint, types and unit tests of web and sidecar, without caches
pnpm check                      # ~8 min, Postgres up: everything, with the timing tests and Playwright
gh workflow run ci.yml --ref <branch>    # everything, on GitHub: 7 to 9 min, and this PC stays free
```

**Which tests when.** Everything runs before a change reaches main, in the merge queue. What runs on this PC is there to find most mistakes quickly, and grows with the change:

- **While working:** the tests of what you change: its server test classes (`--filter "FullyQualifiedName~..."`), `pnpm --filter web exec vitest related <files>`, the Playwright spec of the screen on one device (`pnpm --filter web e2e e2e/search.spec.ts --project=desktop`). Name the file with its folder: the filter looks at the whole path, so `search` alone runs all 929 tests in a worktree called `one-search`. Run them before saying a task is done.
- **Before every push:** `pnpm check:push`. It runs the checks of the parts you touched, and of the server only the tests of the areas you changed, of the areas that use them and the guards (security, logging); all of them when you touch what everything rests on. Plus the Playwright spec of any screen you changed, on every device, once per PR.
- **Before merging a risky change** (sync, compaction, tree operations, permissions, sanitising, Joplin import, a migration, the CSP, the editor as a whole, the Playwright or CI setup): the full suite on GitHub, `gh workflow run ci.yml --ref <branch>`, once, when the review is done. Any other PR goes to the queue without it.
- **Not as a routine:** `pnpm check` on this PC. It repeats what the queue does, and slows down the other sessions.
- **In the merge queue:** CI runs everything the change touches, Dependabot's PRs included. A PR's own CI only runs the quick checks, and so does main after a merge: the queue already tested that exact commit. For a commit that the queue did not pass, main runs everything. When the queue fails, run that test here, fix it or its flakiness, and never just queue again without looking.

Say so if a part could not be run.

## Non-negotiables

These hold for every change. Never weaken one to make something pass; stop and ask instead.

1. **Tests with every change.** New logic gets unit tests in the same PR. Critical paths need thorough tests: sync, compaction, tree operations, permissions, Joplin import, sanitising. Compaction and tree operations also get property-based tests (FsCheck). Never delete or skip a failing test to get green.
2. **No hard-coded user-facing strings.** Everything goes through vue-i18n with keys in both `en.json` and `nl.json`. English is the fallback. The server returns error codes, the client translates them. Format dates, numbers and sizes with `Intl`.
3. **Strict CSP stays strict.** No inline scripts, no inline `style` attributes in templates (the one exception: `:style` bindings for the position of a floating menu, never for colours or sizes), no `eval`, no `v-html` with unsanitised content, no external hosts. Use the Vue runtime-only build. A Playwright test fails on any CSP violation.
4. **Styling is Tailwind only**, using the theme tokens from `docs/design/inkpact_slate/DESIGN.md` (colors, type scale, spacing, radii). No arbitrary hex values or one-off CSS. Mobile-first.
5. **Security baseline from `docs/architecture.md` → "Security from day one".** In short: deny-by-default authorisation on every endpoint and WebSocket connection, sanitise all imported or pasted HTML, serve attachments safely, cookie auth with the Postgres-backed ticket store, Argon2id passwords.
6. **pnpm only.** Ask before adding any dependency (npm or NuGet) and say why it is needed. Never add packages to `onlyBuiltDependencies` without asking.
7. **Conventional commits with DCO sign-off**: `git commit -s -m "feat(editor): ..."`.

## Backend conventions

- .NET 11, minimal APIs, nullable reference types on, warnings as errors.
- EF Core with Npgsql. Migrations are the only way to change the schema. Raw SQL only for recursive tree queries (also the search query, which reads the visible tree through the `live_pages` function) and for the compaction's advisory lock and its `for update` read of the snapshot row, and the history's advisory lock per workspace, and the `for share` locks of `LockPageRoleAsync` (the shares and memberships a page role rests on), and the visibility functions (`counting_shares`, `visible_pages`, `visible_live_pages`) with the few queries that read them (the lists of what a person may see, run 2.3, and who hears that a page tree changed), and the size of the database (`pg_database_size`, run 2.9), and adding to the list of the stored files (`stored_files`, `on conflict`, run 2.9b), and the locks of deleting for good (run 2.9b): `Compactor.HoldPageAsync` (a page's row `for key share`) and the insert of `PageUpdateStore.AppendAsync`, which looks for its page under the same lock, and `PageDeletion`'s `for update` of the pages that go and its read of `live_pages`, and the `for key share` of many pages in `FilesInUse`.
- **What a log line may hold:** ids, counts, codes, durations and the request's trace id. Never note content, page or tag titles, search text, file names, typed email addresses, passwords, tokens or cookies. The setup code is the one deliberate exception, while there is no account. `LogContentTests` checks it; a new flow that handles content gets a marker there.
- Every endpoint declares an authorisation policy; the single permission service resolves roles (rules in architecture → "Permission resolution"). The one exception is a share link's guest, who is not a user: the endpoints under `/api/links/{linkId}` use the `link-guest` policy, and `ILinkPermissions` resolves a link's role there (the SQL function `link_role`, run 2.4); no other endpoint reads a link's cookie.
- Tests: xUnit, NSubstitute, Shouldly (not FluentAssertions), Testcontainers with real Postgres. No in-memory database provider.
- Test classes run in parallel (12 at a time, one per core, `xunit.runner.json`). A class that needs Postgres takes `IClassFixture<PostgresFixture>` (one shared container, a database of its own per test: `CreateMigratedDatabaseAsync`, a copy of a template migrated once; `CreateDatabaseAsync` is the empty one, only for tests of the migrations); never a shared collection, which would run its classes one after another. A test that measures time gets `[Trait("Category", "Slow")]` and `[Collection(SlowCollection.Name)]`, so it runs after the rest, alone.
- The sync hub treats Yjs updates as opaque blobs. Decode them only for compaction, diffs and text extraction, in the Yjs Node sidecar (YDotNet was rejected in the spike, see `docs/spike-findings.md`).
- One multiplexed WebSocket per client session; every message carries its page id.

## Frontend conventions

- `<script setup lang="ts">` with the Composition API. Pinia for shared state.
- Components from Reka UI (headless, accessible), styled with Tailwind. Keyboard navigation and labels on everything interactive.
- Editor: TipTap with the Yjs collaboration extension, Notion-style block handles and a slash menu. Lazy-load the editor route.
- Tests: Vitest + Vue Test Utils for components, stores and composables; Playwright for end-to-end on desktop and a phone viewport.

## Data and sync rules (easy to get wrong)

- **Page titles are metadata** on the `pages` row, not the first heading of the document.
- **Tree operations go through the REST API**, never through the CRDT. Follow the conflict table in architecture → "Tree and metadata conflicts".
- **Sibling order uses fractional index keys** from a maintained library; never renumber siblings.
- **Compaction must meet every guarantee** in architecture → "Compaction guarantees": transactional, watermark-based, advisory lock per page, idempotent, verified against a full replay. In phase 1A merged updates are archived, not deleted.
- **A page's document starts from one fixed update** that makes its first paragraph (`web/src/editor/firstParagraph.ts`, client id 1, an empty text inside the paragraph), applied by every client before it subscribes. Never change it, and a page made any other way (the Joplin import) must start from it too: two clients typing into an empty page would otherwise each make their own paragraph.
- **Pasted HTML goes through the DOMPurify allow-list** in `web/src/editor/sanitize.ts`, and a link's address is checked (`links.ts`) when it is made, pasted and rendered, because content from other clients arrives through Yjs and never passes a paste handler.
- **Attachments** are stored by SHA-256 behind the storage interface and referenced by id, never by URL.
- **Joplin import** follows the mapping table and the three-way re-import rules; it must be repeatable and lose nothing.

## Using the designs

The Stitch designs in `docs/design/` are a **visual reference, not code**. Their HTML loads Tailwind from a CDN and uses inline styles, which break the CSP and the pnpm setup: never copy it. Rebuild components in Vue using the tokens from `docs/design/inkpact_slate/DESIGN.md`.

Ignore these design elements; they are not in the plan:
- Knowledge graph
- Markdown source pane next to the editor
- "CRDT vault buffer" widget
- Claims about cryptographically signed updates

Version history, to-dos, presence avatars and sharing appear in the designs but belong to phase 1B or 2.

## How to work

- One GitHub issue per session. Read the issue and the relevant section of `docs/architecture.md`, then propose a short plan before writing code.
- Keep PRs small and vertical: one testable slice, with its tests and i18n strings.
- A change that people notice while using or running Inkpact changes its guide in `docs/guides/` in the same PR, and retakes the screenshots it shows in (`pnpm screenshots <name>`; how: `docs/screenshots/README.md`).
- If the plan turns out to be wrong or ambiguous, say so and propose an update to `docs/architecture.md` instead of silently deviating.
- Don't refactor unrelated code in the same PR.
- Phase 0 code is throwaway: keep it simple, but its sync scenarios become the first integration tests in phase 1A.