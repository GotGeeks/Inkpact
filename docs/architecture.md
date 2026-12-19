# Inkpact — project plan

Oct 22, 2026 · @Jos · v1.1, Oct 24, 2026: roadmap split into runs, model and effort per run added

Frozen as v1 on 22 October 2026: this plan changes only when implementation uncovers a problem. v1.1 changes only how the work is executed (runs, models, effort), not what is built. v1.2, Nov 11, 2026: the project review (`docs/review-2026-11-11.md`) split run B.5 into what is merged and what is not, and added runs B.9, B.10 and 2.9b and a line to run 2.2 for work that had no run.

## Vision and goals

Inkpact (ink + pact: an agreement written in ink, the promise of conflict-free sync) is a fully free, self-hosted notes app with real multi-user collaboration, Postgres storage and instant sync — no seat limits, no open-core paywall. The web UI ships first and is the only interface until it is solid; a desktop app follows on the same codebase.

**The gap:** Joplin has weak mobile/web and a bloating sync store; Trilium is single-user; AFFiNE and AppFlowy cap self-hosted users; Docmost and Outline lack offline and app clients.

**Goals for v1**

- Responsive web UI that works well on a phone browser (and installs as a PWA)
- Multiple users, private and shared workspaces, read/write permissions
- Real-time collaborative editing with automatic conflict resolution (CRDT)
- Postgres as the single source of truth; storage that stays compact over time
- One `docker compose up` deployment, easy to run on Unraid
- Import from Joplin and Markdown, export to Markdown at any time
- Easy sharing of a notebook or a single note with a user or by link (after the MVP, in phase 2)

**Core principle:** your data is yours. At any time you can export everything to standard Markdown plus attachments, without needing Inkpact to read it.

**No paid features:** every feature is free and open source under AGPL-3.0, for everyone. Development is funded by feature bounties, not by paywalls or seat limits.

**Non-goals for v1:** databases/tables-as-apps, whiteboards, AI features, plugins, end-to-end encryption, native mobile apps.

## Architecture and tech stack

One ASP.NET Core container serves the web app, a REST API and a WebSocket sync hub, backed by Postgres; the desktop app later wraps the same web bundle in Electron.

All edits flow through the sync hub as Yjs updates; everything else (tree, permissions, search, files) goes through the REST API.

Inkpact runs as exactly one application instance. The sync hub keeps connection state in memory, so running several instances or clustering is out of scope, and the README says so.

| Layer | Choice | Why |
| --- | --- | --- |
| Backend | ASP.NET Core (.NET 11), minimal APIs + WebSockets, EF Core | Your strongest stack; fast, single container |
| Database | PostgreSQL via Npgsql | Requirement; `bytea` for CRDT state, built-in full-text search |
| CRDT | Yjs on the client, Yjs in a Node sidecar on the server where needed | Most mature CRDT ecosystem, editor bindings ready-made |
| Editor | TipTap (ProseMirror) with the Yjs collaboration extension, Notion-style block handles and a slash menu | Proven rich editor, works in mobile browsers |
| Frontend | Vue 3 (Composition API), TypeScript, Vite, Pinia, pnpm workspaces | Official TipTap bindings (@tiptap/vue-3); same bundle for web and desktop |
| Styling | Tailwind CSS v4 with headless components (Reka UI) | Utility-first, easy responsive layouts and a light and a dark theme from the same tokens, no component-library lock-in |
| i18n | vue-i18n on the client; the server returns codes and writes no language of its own | English and Dutch from the first commit |
| Testing | xUnit, NSubstitute, Testcontainers, Vitest, Vue Test Utils, Playwright | Unit tests for everything, plus integration and end-to-end |
| Desktop | Electron (phase 3) | Reuses the web bundle |
| Deployment | Docker image + compose file, Unraid template | Fits your Traefik-fronted Unraid setup |

## Data model and sync design

Each page is one Yjs document; the server stores its update log in Postgres and compacts it into a snapshot, so storage stays proportional to current content plus bounded history — the fix for Joplin's ever-growing store.

**Page titles are metadata,** deliberately separate from the document content: the editor shows the title as its own field, not as a first heading. That keeps tree queries, search and renames fast and gives each title one source of truth.

**Core tables (Postgres)**

| Table | Holds | Notes |
| --- | --- | --- |
| `users` | Accounts, password hash, OIDC subject | Optional OIDC later (Authentik, Authelia) |
| `workspaces` | Name, owner, history enabled flag, granular/daily/expiry windows, optional history payload cap | Every user gets a private workspace on signup. One owner per workspace, also in `workspace_members` with the role `owner` (handing ownership over is not planned yet). From run 2.1 anyone signed in makes more: `POST /api/workspaces` with `{ name }` (setup's rule, 1 to 200 characters trimmed, `workspace_name_invalid`; at most 50 owned, `409 too_many_workspaces`; the row, the member row and a `workspace_created` audit line in one save), and the owner renames one with `PATCH /api/workspaces/{id}`. `GET /api/workspaces` lists the person's workspaces with their role and `createdAt`; the web app opens the one last chosen on that device (per account, in `localStorage`), else the oldest one the person owns |
| `workspace_members` | User, workspace, role | Roles: owner, editor, viewer. Run 2.1: every member reads `GET /api/workspaces/{id}/members` (name, email, role, joined, and which one is the caller, owner first): members see each other's address, as they invite and recognise each other by it. The owner changes a member's role with `PATCH .../members/{userId}` (`{ role }`: `editor` or `viewer`, `member_role_invalid`; never the owner's own, `409 owner_role_fixed`) and removes a member with `DELETE .../members/{userId}`; anyone else may `DELETE` only themselves (leaving; the owner cannot, `409 owner_cannot_leave`). A removal takes the member row and that person's favorites and recent visits of the workspace's pages in one transaction; pages, versions and imports they made stay, under their name |
| `workspace_invites` | Id, workspace, email (normalised), role (`editor` or `viewer`), the SHA-256 of the link's token (unique), created by and at, expires at, accepted by and at, revoked at | Run 2.1. The owner makes one with `POST /api/workspaces/{id}/invites` (`{ email, role }`), which answers the link once (`{ id, url, expiresAt }`); the token is 32 random bytes, base64url, and is only ever in the link. A new invite for the same address revokes the open one (a unique index on the open invites: one per address and workspace); at most 50 open per workspace (`409 too_many_invites`); `already_member`, `invite_self`. `GET` lists the open ones without tokens, `DELETE .../invites/{inviteId}` revokes one. The link's page reads `GET /api/invites/{token}` (anonymous): the workspace, who invites, the role, the address and whether it has an account while the invite is open; only `expired` or `used` after that; `404 invite_not_found` for an unknown, malformed or revoked token alike. `POST /api/invites/{token}/sign-up` (anonymous, `{ displayName, password, workspaceName }`) makes the account with its own private workspace, the membership and the audit rows in one transaction and signs the person in; `POST /api/invites/{token}/accept` (signed in, the invite's address, `403 invite_other_account` otherwise) adds the membership or keeps the higher of the two roles. Both claim the invite first with one conditional `UPDATE` (open, and for a sign-up its maker still the administrator), so a link is used once and another sign-up never waits for or stops this one; a used link, or an address that got an account meanwhile, answers `409 invite_not_open` |
| `pages` | Id, workspace, parent page, title, sort key (fractional index), timestamps, soft-delete flag, to-do flag, completed at, due at, external source type and id (Joplin now, other importers later) | Tree lives here, not in the CRDT, so permission checks stay cheap |
| `page_snapshots` | Page id, compacted Yjs state (`bytea`), state vector, watermark (highest update sequence number folded in), version, update count, whether the page's full history is still in the archive | One current row per page |
| `page_updates` | Page id, sequence, Yjs update (`bytea`), user, timestamp | Appended live; folded into the snapshot by a compaction job |
| `page_updates_archive` | The same columns as `page_updates`, with the sequence number the row had, and when it was archived | Where merged updates go in phase 1A; purged after 30 days |
| `page_versions` | Page id, full Yjs state, title, file-note search text, created at/by, kind, protection deadline, payload byte count, the state's fingerprint and the page's last sequence number when it was observed | Full snapshots, chosen for simplicity over storage; thinned by a configurable retention: everything for 24 hours, then daily for 30 days, then weekly for a year; history can be capped or turned off per workspace if storage becomes a problem. The title and file-note text are needed because they are not in the Yjs state. The fingerprint tells that a later capture would be the same document |
| `page_history_state` | Page id (key), the last sequence number and the number of stored updates its newest version saw, failed attempts in a row and when it last failed, attempts that were only put off (the sidecar was down), when to try again, a failure code (`unreadable`, `full`) | How far a page's history has got. Nothing on the edit path writes it: the capture worker works out what is still to capture from the stored updates and this row. The updates are counted (those in the snapshot and the live ones) because one can commit late, with a sequence number below one already captured |
| `page_restores` | Operation id (key, the client's), page, the version restored, who, the safety version and the restore version, the title and metadata version after it, when | One row per restore (run B.5b): a request repeated with the same id gets the first answer, also after the version was pruned, and is never restored twice; the same id for another page, version or person is refused. The version ids are not foreign keys, as versions can be pruned. Kept for good: a row is a few dozen bytes per restore |
| `page_title_changes` | Id, page, the new title, the page's metadata version after the rename, when, who | A title a page was given, written in the rename's own transaction (a person's, or a Joplin re-import that takes a new title) and kept until the capture worker has made a version with it, or has dropped it because the workspace's history is off, so two renames in a row leave two versions without the tree's lock waiting for the sidecar |
| `attachments` | Id, page, file name, MIME type, size, SHA-256 (the storage key), created at, created by, external source type and id | Files on disk or S3-compatible storage, not in Postgres; one row per upload, one stored file per content. A file that an import found in several notes has a row on each page, with the same external id (unique per page). A file pasted or dropped from another page has a row of its own on the page it lands on (run 2.3), with `adopted_from_id` naming the row it was copied from (not a foreign key: the copy outlives the original; unique per page, so a page has one copy of a file) |
| `tags`, `page_tags` | A tag: workspace, name, lower-case name (unique per workspace), external source type and id. A tag on a page: page, tag | Stored by the Joplin import (phase 1A); read and changed from the interface from run B.2. No delete: a tag on no live page is left out of the workspace's list and the suggestions, but kept, so typing its name again reuses it rather than making a duplicate |
| `reminders` | Id, page, user, remind at, delivered at, created at | One per imported to-do with a due date, for the person who imported; delivered from phase 2 |
| `push_subscriptions` | Id, user, session (unique), endpoint (unique, at most 2,048 characters), the browser's `p256dh` and `auth` keys, locale, origin, created at, last delivered at | A device that takes reminders (run 2.6): one per session, gone with it, so every way a session ends (signing out, a remote sign-out, a password change, the command-line reset, expiry) stops that device's reminders. `POST /api/push/subscriptions` (signed in, `{ endpoint, keys: { p256dh, auth }, locale }`) stores this session's, replacing the one it had; the same endpoint under another session (the browser signed in as someone else) moves to this one. `GET` and `DELETE /api/push/subscriptions/current` read and remove this session's (`404 push_subscription_not_found`); `POST /api/push/test` sends it a test notification (five a minute per person; `502 push_failed` when the push service does not take it; a subscription it no longer knows is deleted and answered as none). An endpoint must be HTTPS on the default port at a host on `Push:AllowedHosts` (`400 push_endpoint_not_allowed`); `p256dh` an uncompressed point on P-256 and `auth` 16 bytes, base64url, and the locale a language tag (`400 push_subscription_invalid` with the field). At most 20 per person: another replaces the one used least recently |
| `push_keys` | Id (always 1), public key (65 bytes), private key (32 bytes), created at | The server's VAPID key pair (RFC 8292), made on first use; `GET /api/push/key` gives its public key, base64url, to subscribe with. In the database beside the subscriptions it signs for, so a restore brings back both; not encrypted, as whoever reads the database reads every note |
| `imports` | Id, workspace, user, source type, file name and size, state (`queued`, `running`, `completed`, `failed`), error code, items total and processed, started and finished, counts and report as JSON, the title of a conflict copy in the uploader's language (`{title}` where the note's goes) | One row per import, from the upload to the report; read by whoever started it, while they have a role in the workspace. One waiting or running import per workspace (a partial unique index) |
| `import_items` | Workspace, source type, external id (unique together), kind (notebook, note, tag), the id it became, SHA-256 of the item's content as imported, for a note the Yjs state vector right after the import, the import that made it | How an item that was imported is recognised, and what the re-import's three-way comparison needs (run 1.16): a content hash (the fast path: an unchanged file is not parsed), `base` (what the other app had, field by field, when last imported), `page_fingerprint` (whether the page was edited here), `converter_version` and `page_seq`. Details: [import-reimport.md](design-notes/import-reimport.md) |
| `page_links` | Source page id and target page id (the primary key), one row for each page that a page's content links to, found in the content by the sidecar and written by the compactor in its own transaction (run B.1). Cascade on the source; no foreign key on the target, since a link may point to a page that does not exist yet (the import makes such links) or no longer exists. An index on the target is the backlinks of a page. `pages.links_indexed` is the version of the extraction that last indexed the page (0: not yet) | A link is a `link` mark with the address `/p/<uuid>` exactly: the editor stores a page address pasted in full, on its own origin, in that form (run B.1b), and a full address is not counted, since the server cannot tell its own host names from another installation's. See "Links between notes" |
| `favorites` | User id, page id (the primary key), created at. Both foreign keys cascade, so a page deleted for good takes its favorites with it. Private to the user: nobody else reads them, not even the workspace's owner | Run B.3. `PUT` and `DELETE /api/pages/{id}/favorite` (viewer role on the page; both idempotent, 204; a page in the trash cannot be starred, `page_in_trash`, but can be unstarred; at most 200 per user and workspace, `too_many_favorites`; whether the page is live is the walk up from it, not the workspace's whole tree). A star and a visit lock the user's own row for their transaction, so one person's parallel changes (two devices) run one after the other: two stars cannot pass the limit together, and two visits never prune the same rows at once. `GET /api/workspaces/{id}/favorites` answers the ids of the user's live pages that they may see (one query joined on `visible_live_pages`, run 2.3) in the order they were starred; a page in the trash is left out and kept, so it is back when the page is restored. Nothing here changes the page's `version`, `updated_at` or the tree version, and no audit line is written |
| `page_visits` | User id, page id (the primary key), opened at; an index on (user, opened at). Both foreign keys cascade. Private to the user | Run B.3. `POST /api/pages/{id}/visit` (viewer role) sets opened at to now and, in the same transaction, deletes the user's visits beyond the 50 newest in that workspace. The web app sends it once when a page opens, puts the page at the front of its own list at once, ignores a failure, and reads the list only after the visits it is still sending are answered. `GET /api/workspaces/{id}/recent` answers `[{pageId, openedAt}]` for live pages, newest first, at most 50 |
| `pages (search)` | Columns on the page row, no separate table: `content_text` (the plain-text extract, refreshed by compaction and by the import), `file_text` (the text of a note that the page keeps as a file, written by the import and never by the compactor; the vectors are made from `content_text` and `file_text` together, at most 200,000 characters), `tag_text` (the names of the page's tags, one space between them, kept by triggers on `page_tags` and `tags`, so no way of changing tags can leave search behind), and two generated, stored `tsvector` columns with a GIN index each: `search_vector` (title as weight A, tags B, the first 200,000 characters of the text C) and `title_vector` (title and tags only) | Postgres full-text search (run 1.17). The configuration `inkpact_search` is `simple` with `unaccent` in front, so case and accents do not matter and English and Dutch both match without stemming; a search word is a prefix. Only the first 200,000 characters of a page's text are indexed. The vectors are generated, so they are right after every write, and search reads the pages of the SQL function `visible_live_pages` (`live_pages` for a member; run 2.3). `GET /api/workspaces/{id}/search?q=` returns at most 30 results, title and tag matches first, with matches marked by the server, so no markup reaches the client. Details: [search.md](design-notes/search.md) |

**A page's first paragraph is made once.** Two clients typing into a brand-new empty page would each create their own first paragraph, and the page would end up with two. So every client applies the same fixed Yjs update to a new document before it subscribes: one empty paragraph with an empty text inside, made by a constant client id. Yjs treats every copy as the same item, so a second one changes nothing, and a paragraph the person deleted does not come back. Pages that never had it get it when first opened; the Joplin import must start its pages from it too.

**Sharing (phase 2):** a `page_shares` table (run 2.2) links a page to a person, with a role (viewer, editor), the member who created it (or last gave it its role) and when; one share per person per page, gone with the page or either account. A person's share has no expiry and no password. Link shares (run 2.4: a token, an optional expiry and password, no person) have tables of their own, as they have another shape and an anonymous way in: `link_shares` (page, role `viewer` or `editor`, the SHA-256 of the token (unique), the Argon2id hash of the password or null, expires at or null, creator, created at, revoked at) and `link_sessions` (the SHA-256 of a session key, the link, created, expires and last seen at; gone with the link). A link never changes: to give it another role, expiry or password, it is revoked and another one made. `GET /api/pages/{id}/links` lists the links on a page and above it (a member who is editor or owner of the workspace, as for shares; never a token or a hash: whether each has a password, its expiry, its creator, whether it counts now), `POST` with `{ role, expiresAt?, password? }` makes one (`link_role_invalid`; `link_expiry_invalid`: not in the future, or more than 366 days away; the password 8 to 128 characters, `link_password_too_short` and `link_password_too_long`, a looser rule than an account's because the token is the secret; `409 page_in_trash`; at most 20 that work per page, `409 too_many_links`) and answers the address once, `https://<host>/s#<token>` (32 random bytes, base64url; in the fragment, which a browser never sends, so it is in no access log), and `DELETE .../links/{linkId}` revokes one and deletes its sessions. Opening is `POST /api/links/open` with `{ token, password? }` (anonymous; see "Security from day one"); what a guest may do is under `/api/links/{linkId}`: `GET .../tree` (the link's page, without its parent, and the live pages below it, in tree order, with the link's role; nothing of the workspace), `GET .../pages/{pageId}`, `GET .../attachments/{attachmentId}`, `GET .../attachments/limits` (the largest file, for the client's check before an upload, as `/api/attachments/limits` is for people) and, with an edit link, `POST .../pages/{pageId}/attachments` (the file belongs to no account: `created_by` is null, and it is never attributed to whoever else the browser is signed in as). An edit link changes text and files only: there is nothing for a guest that makes, renames, moves or trashes a page. A page that is not in the link's subtree, in the trash, or outside it is 404; no guest cookie is 401 `link_session_invalid`. In the client (run 2.4, PR 4) `/s#<token>` takes the token out of the address bar before anything else and opens the link, asking for its password when it has one; someone signed in who already has the page goes to `/p/{pageId}` with their own role, anyone else to `/s/{linkId}/{pageId}`, which works on the link's cookie, so a reload needs no token. That guest view is the page's title, the subtree as a small tree and the editor, nothing else of the app; its sync is the same client on the link's socket with no subprotocol and nothing kept on the device (no IndexedDB copy, so the editor is read-only while the socket is not open), files go through the link's addresses with no adopt, and a link in the text opens a page of the subtree in the guest view and marks any other as not available. When the server ends the link or a page, the view reads the subtree again: a refused read closes the page with "This link no longer works". A notebook is a top-level page, so sharing it covers its whole subtree; access follows the permission resolution rules below. `GET /api/pages/{id}/shares` lists the shares on a page and above it (whether each counts now), `POST` with `{ email, role }` makes one or gives it a new role (an account must have that address, `404 share_no_account`; `share_self`, `share_role_invalid`; at most 100 per page, `409 too_many_shares`), and `DELETE .../shares/{shareId}` takes one away (a member who may share, or the person it is for, even after it stopped counting). Sharing again with the same role makes the caller its creator, which is how a share that stopped counting counts again. A member who is removed or leaves loses the shares given to them on that workspace's pages too.

**To-dos and reminders (phase 2):** any page can be marked as a to-do with a completed state and an optional due date, stored as columns on `pages`. A `reminders` table holds page, user, remind-at time and delivery state; a background job sends due reminders as web push (PWA), email, or later desktop notifications. The phase 1 Joplin import already stores to-do status and due dates, so nothing is lost before the feature exists. Run 2.5: the tree, the trash, a page and every change's answer carry `isTodo`, `completedAt` and `dueAt` for a to-do (none of the three for a page that is not one), so the client's lists and the to-do overview are computed from the tree it has, in the browser's time zone; the guest view of a share link has none. `PATCH /api/pages/{id}/todo` (editor on the page) takes `{ isTodo?, completed?, dueAt? }` and changes only the fields it names (`"dueAt": null` clears it): last write wins per field, with no expected version. It takes the tree's lock and raises the page's time of change but not its `version`, which counts changes to the place and the title (the re-import works the same way), so a tick never shows as a conflict to a rename. Completing a done to-do keeps the time it was done; `isTodo: false` also clears the due date and the completion, since a page that is not a to-do has neither, and setting one of them on such a page is `409 page_not_todo` (clearing it is not refused). A due date is a time with its offset, from 1970 to the year 9999 (`400 todo_due_invalid`), kept to the millisecond in UTC as Joplin's; `todo_invalid` is a request that names no field, `409 page_in_trash` a page in the trash. An undelivered reminder at the old due date moves with it, and goes when the due date is cleared; a page that stops being a to-do loses every reminder not yet delivered, at whatever time; a completion leaves it (run 2.6 decides what a done to-do's reminder does). A new page can start as a to-do (`isTodo` on create). The overview (`/todos`) is the open workspace's to-dos in five sections (overdue, today, upcoming, no due date, completed), computed in the client from the tree and moved on every minute, narrowed to one notebook (a top-level page) through `?notebook=`; the sidebar's entry counts the overdue ones.

**Sync flow**

1. The client opens one WebSocket per session and subscribes to each open page over it; every message carries its page id, and on subscribe the client sends that page's state vector.
2. The server checks membership, loads the page's stored updates, and asks the Yjs sidecar for the diff the client is missing. It replies with that one diff and the server's own state vector, which the client needs to send the server what it lacks. When the sidecar cannot answer (not started yet, restarting, no Node, or an update it cannot decode) it replies with the stored updates in order and an empty state vector, and the client works out what the server lacks, so syncing never depends on the sidecar. A page whose stored updates are over `Sync:MaxDiffBytes` (2 MiB) is answered that way too, without asking the sidecar: the diff of a large page can take longer than the sidecar's 2 s diff timeout, which restarts the sidecar for everyone, and a client that opens such a page has little of it anyway (run 1.16d). The reply is `[type][pageId][state vector][count][updates]`. After every (re)connect the client subscribes again with its own state vector, applies the reply and sends back what the server lacks (in log mode it works the server's state vector out from the stored updates), so a lost frame never matters: every sync repairs everything. The client pings every 3 s and drops a connection that has been silent for 8 s, because a phone that loses its network does not close its socket.
3. Each local edit is sent as a small Yjs update; the server appends it to `page_updates` and broadcasts it to other connected clients.
4. Awareness messages (cursors, who is viewing) are relayed but never stored.
5. A background job merges updates into the snapshot once a threshold is hit (500 updates, or 2 MiB of them (`Compaction:LiveBytesThreshold`, run 1.22: the hub sends a page with a larger log as it is stored, every update of it, so a large page that clients or an import wrote to is compacted at the next round, within 30 seconds), or 2 minutes without a new one, which is also how soon a typed word can be found by search) and moves the merged rows to the archive table in the same transaction; in phase 1A they are kept for 30 days and then purged. Writing a version point if due waits for phase B (run B.5).
6. In the same transaction the page's plain-text extract (`content_text`) is refreshed for search, and its rows in `page_links` are made the links of what was merged (run B.1), so the link index is never ahead of or behind the snapshot. The title belongs to the tree and is not touched.
7. **Edits a Sync would delete are kept as a copy.** Yjs deletes text whose block is deleted, also text that reaches the block's document later, so a client that typed offline into a paragraph someone else (or the Joplin import) deleted meanwhile would lose it on reconnect. Before applying a Sync the client notes the items it made that the server's state vector does not cover; if applying the Sync deletes any, it keeps the page as it was and makes a new page right after the original (`POST /api/workspaces/{id}/pages` with a client-chosen `id` and `content`, stored together in one transaction, idempotent), titled "<title> (your offline changes)" in the person's language, and tells the person where it is. A copy that cannot be made yet is tried again when the connection is back; the size limits (`SyncOptions.MaxPageBytes`, `MaxCopyBytes`, `content_too_large`) and the other cases: [offline-copy.md](design-notes/offline-copy.md). Live Updates are not checked: online, the window is one round trip. The exception is a replacement the server makes itself (a re-import, a restored version), which is sent as a Sync so that this check runs for it (run B.5b; `docs/sync-protocol.md`).

**Offline (desktop phase):** the client keeps its Yjs state in IndexedDB (web) or SQLite (desktop) and replays on reconnect; CRDT merge makes this conflict-free by design.

**Server CRDT handling:** keep the server mostly agnostic — store and relay opaque update blobs, and only decode them for compaction, diffs, text extraction and export (the sidecar's `read` gives a page as the editor's document, ProseMirror JSON, the inverse of `build`: what the schema does not have is left out and counted). A small Node sidecar running Yjs does that work; YDotNet was evaluated in spike 0.4 and diverges from Yjs on out-of-order updates (see `docs/spike-findings.md`). Compaction applies updates one at a time, never in one transaction, and verifies by comparing Yjs snapshot fingerprints. The compaction's answer also holds the page's text and the pages its link marks point to, and a links-only operation gives just the latter (protocol version 2 in run B.1, 3 in run 2.2b, which added the status that names an update that does not apply: the server and the sidecar refuse each other at start-up when their versions differ, and they are one image). The sidecar is a child process that the server supervises: it starts in the background (the app never waits for it), is restarted with a backoff when it dies or hangs, and speaks length-prefixed binary frames over stdin and stdout. It has no network port and starts with an empty environment (the server's holds the connection string), a V8 heap limit and Node's permission model, so it can read only its own folder and cannot write files or start processes. Appending an update never needs it.

## Working in runs with Claude Code

Inkpact is built with Claude Code on a Claude Pro subscription. Pro usage is limited per 5-hour window and per week, so the whole roadmap is cut into **runs**: one run is one focused Claude Code session that fits in a single 5-hour window and ends in a mergeable pull request.

### What a run is

- **One deliverable, one PR.** A run touches one feature slice, ideally under about 10–15 files, and has a done-criterion you can check yourself.
- **Fresh context.** Start every run with `/clear` (or a new session). The run gets its context from `CLAUDE.md`, this document and the run card, not from earlier chat history.
- **Starts from a run card.** Each run has a short card in `docs/runs/<id>.md`: goal, inputs (which sections of this plan apply), done-criterion, and model and effort. Write the card before the run, or let the planning step write it.
- **Ends green and handed off.** A run ends with tests passing, a commit or PR, and a three-line handoff at the bottom of its card: what was done, what was left, anything surprising. The next run reads only that.
- **Stops cleanly when the budget runs out.** If the window is close to its limit, stop at the last green commit, write the handoff and continue in the next window as `<id>b`. Never leave a run half-merged.
- **Tests, i18n, accessibility and security are part of every run**, as in the quality standards, not separate runs.

### Model and effort

Only two models are used: **Sonnet 5.5** for nearly all implementation, **Opus 5.5** for the parts where a wrong design loses data or opens a security hole. Fable is not used. Opus uses a Pro window several times faster than Sonnet, so it is reserved for planning and reviewing critical runs, not for typing out code.

| Notation | Meaning | Used for |
| --- | --- | --- |
| **S·low** | Sonnet, low effort | Mechanical work: config, docs, translations, renames, CI YAML from an existing example |
| **S·med** | Sonnet, medium effort | The default: UI components, CRUD endpoints, wiring, tests for clear specs |
| **S·high** | Sonnet, high effort | Implementation with tricky logic but a settled design: import parsing, search queries, attachment handling |
| **O·high → S** | Opus high in plan mode, then Sonnet executes | Critical design: sync, compaction, tree conflict rules, auth and security, permissions, re-import merge. Opus writes the plan into the run card; Sonnet (medium or high, as stated) implements it. Use the `opusplan` model setting if your Claude Code version has it, otherwise switch with `/model` after the plan is approved |
| **O·high** | Opus high for the whole run | Only where the work is investigation rather than typing: the spike's unknowns, and debugging data-loss bugs |
| **O·xhigh** | Opus extra-high effort | Escalation only: a property test that keeps failing, a merge that loses data, a bug two Sonnet runs could not fix. Never planned in advance |

Rules that keep the budget healthy:

- **Max effort is never planned.** Use it only for a bug that blocks the gate, and only after xhigh failed.
- **Fallback when Opus is not available or the weekly cap is near:** run the O-step on Sonnet high and add a short review run on Opus later (`/code-review` at high) before the PR merges. Critical PRs (sync, compaction, auth, permissions, import, sanitising) never merge without one Opus pass, plan or review.
- **No subagents by default.** Each subagent starts cold and re-reads context; on Pro that is the expensive path. Do the work in the main session.
- **Keep logs out of the context.** Redirect `dotnet build`, `dotnet test` and Playwright output to a file and summarise it with the local model (`summarize_file`) instead of reading it.
- **Plan mode for anything over an hour of work,** even on Sonnet: a reviewed plan prevents the most expensive failure, a run that builds the wrong thing.
- **Code review:** `/code-review` at medium on Sonnet for ordinary runs; at high on Opus for critical runs.
- **Rhythm:** about one run per window, at most two windows a day. Expect two to three Opus-heavy runs per week at most; weeks with more critical runs simply go slower.

### Run budget

About 60 runs to the first public release, of which about 18 need Opus for planning or the whole run. At four to six runs a week that is roughly three to four months to phase 2's gate, with phase 1A's code after about 25 runs. Joplin is retired after the manual test pass before the first public release (run 2.10b).

## Phased roadmap

Four phases, each closed by a gate you can test yourself. **Changed on 2026-11-07:** the hands-on testing (the checks that need the maintainer, a phone or the Unraid box, and the gates of phases 1A, 1B and 2) is done once, in a manual test pass just before the first public release (run 2.10b), not at the end of each phase. Implementation goes on from phase to phase without waiting for it. Nothing about the automated tests changes: every run still ships its tests and passes them. The checks that pile up meanwhile are listed in `docs/test-pass.md`, and every run card's "For the test pass" section adds to it. The web UI is the only interface until phase 3, and mobile apps are explicitly out of scope until after that. Each phase is a list of runs in the order they should be done; each run lists what it delivers and its model and effort.

Phase 1A, Joplin escape velocity, is the main milestone: the point where you can stop using Joplin.

### Phase 0 — Sync spike (throwaway code)

Prove the sync core before building anything around it. Spike code lived in `spike/` and was deleted after the gate (it stays reachable at the git tag `phase0-spike`); only the findings and test scenarios survive.

| Run | Delivers | Model |
| --- | --- | --- |
| 0.1 | ASP.NET Core WebSocket endpoint that relays Yjs updates between clients of one page; minimal Vite page with TipTap and the Yjs collaboration extension; Postgres in a compose file | S·med |
| 0.2 | Append updates to Postgres and rebuild the page state on reconnect; one WebSocket per session with page-id multiplexing; several tabs of the same user on one page — no duplicate updates, presence shown sensibly | O·high → S·med |
| 0.3 | Scripted test: two browsers editing at once, one going offline and reconnecting, server restart mid-edit (Playwright, reused in 1A) | S·med |
| 0.4 | Try YDotNet for decoding a snapshot to plain text and merging updates; note what works; if it falls short, a minimal Node sidecar prototype | O·high |
| 0.5 | Compaction stress test: 50,000 random edits with repeated compaction; the plain text and Yjs state must match an uncompacted replay every time | O·high → S·high |
| 0.6 | TipTap on Android: Chrome and Firefox, with Gboard and the Samsung keyboard if available — typing, autocorrect, selection, lists, the on-screen keyboard. You test by hand from a checklist Claude writes; Claude fixes what is fixable | S·low |
| 0.7 | `docs/spike-findings.md`: what worked, YDotNet or sidecar decision, numbers from the stress test, Android issues; sync scenarios listed for 1A | S·low |

**Gate:** concurrent and offline edits always merge with nothing lost, and storage does not grow without bound after compaction.

### Phase 1A — Joplin escape velocity

The smallest version you can use daily instead of Joplin. Build login, tree, editor, sync and Joplin import first, so you can start trialling within weeks; search, attachments and export follow before Joplin is retired. Tests, i18n, accessibility and the security baseline are not separate tasks but part of how each item is built: set up at the start they cost hours, retrofitted they cost weeks.

**Foundation**

| Run | Delivers | Model |
| --- | --- | --- |
| 1.01 | Monorepo scaffold: `server/`, `web/`, pnpm workspaces with Corepack and the supply-chain settings, Vue 3 + Vite + Pinia, Tailwind v4 theme tokens, Reka UI, vue-i18n with English and Dutch and its ESLint plugin, xUnit + NSubstitute + Shouldly, Vitest; repository `CLAUDE.md` with commands, conventions and the run rules above | S·med |
| 1.02 | CI for pull requests: dotnet format, build, unit tests, ESLint, Prettier, vue-tsc, Vitest; commitlint, DCO check, issue forms, CONTRIBUTING, SECURITY.md, CODEOWNERS | S·low |
| 1.03 | EF Core with Npgsql, first migration (users, workspaces, pages), migrations on startup with `pg_dump` beforehand, refusal to start against a newer database; Testcontainers integration test base | S·high |
| 1.04 | Security headers and strict CSP, SPA served by ASP.NET Core, Playwright harness on desktop and phone viewports that fails on any CSP violation | O·high → S·med |
| 1.05 | Local account and login: Argon2id, cookie authentication with the Postgres `ITicketStore`, `__Host-` cookie, logout everywhere, Data Protection keys on the data volume, login page in both languages | O·high → S·high |
| 1.06 | CSRF tokens, login rate limiting with lockout backoff, security audit log table, deny-by-default permission service with the test that fails for any endpoint without a policy | O·high → S·high |

**Core of the app — trial starts after 1.16**

| Run | Delivers | Model |
| --- | --- | --- |
| 1.07 | Tree API: create, rename, move, nest, delete to trash and restore, following the conflict rules; fractional indexing; page version numbers; FsCheck property tests for move and delete sequences | O·high → S·high |
| 1.08 | Tree UI: sidebar with nesting, drag and drop, rename inline, trash view, keyboard navigation, mobile drawer | S·med |
| 1.09 | Production sync hub from the spike: cookie auth, Origin check, message size and rate limits, permission check on subscribe, persistence and broadcast; spike scenarios become integration tests | O·high → S·high |
| 1.10a | The Yjs sidecar: a supervised Node child process with binary framing and the codec contract tests; the sync hub answers sync step 1 with a diff and the server's state vector, and falls back to the stored log when the sidecar is down | O·high → S·high |
| 1.10b | Compaction worker with every compaction guarantee: transaction, watermark, advisory lock, idempotence, verification, archive table and its 30-day purge; plain-text extract for search; property tests with injected crashes | O·high → S·high |
| 1.11a | The TypeScript sync client: one socket per tab, ping, reconnect with backoff, resync in diff and log mode, close codes, a status pill on the page; tested against a fake hub and in the browser | O·high → S·high |
| 1.11b | Editor: title field, headings, lists, checklists, code blocks, tables, links, on the sync client; the first paragraph made once; the browser sync scenarios from the spike as Playwright tests; DOMPurify on paste | S·med |
| 1.12a | Editor polish: slash menu, mobile toolbar with undo and redo above the keyboard | S·med |
| 1.12b | Editor polish: Notion-style block handles, block menu, table menu, editor lazy-loaded | S·med |
| 1.13 | Docker image (non-root, read-only root filesystem), compose file, `edge` image to GHCR on merge; running on Unraid behind Traefik on a test subdomain | S·med |
| 1.14 | Attachments, as far as the import needs them: storage interface with local volume, SHA-256 dedupe, upload, download, inline images, safe serving headers, size limits | S·high |
| 1.15 | Joplin import part 1: JEX reading, notebooks, notes, tags, resources, timestamps, to-do and alarm fields; Markdown to editor content with server-side sanitising; import report | O·high → S·high |
| 1.16 | Joplin import part 2: repeatable re-import with the three-way comparison and conflict copies, internal `:/noteId` links, large-note handling; 5,000-note timing check | O·high → S·high |

**Trial starts:** import your Joplin notes and use Inkpact next to Joplin. *(Since 2026-11-07 the trial is informal: Joplin stays the main app, Inkpact is used when convenient, and the hands-on checks wait for the test pass, run 2.10b.)*

**Before Joplin is retired**

| Run | Delivers | Model |
| --- | --- | --- |
| 1.17 | Full-text search: `tsvector` with weights, unaccent, prefix matching; search UI with search-as-you-type | S·high |
| 1.18 | Export of everything to Markdown plus attachments as a zip, readable without Inkpact; round-trip test with the import (1.18a the Markdown writer and its round trip, 1.18b the zip, the endpoint and the menu item) | S·med |
| 1.19 | Responsive and accessibility pass: phone layout of every screen, keyboard navigation, labels, contrast; Playwright checks on the phone viewport | S·med |
| 1.20 | CI security: CodeQL, dependency review, `pnpm audit`, vulnerable NuGet check, Trivy image scan, licence check, Dependabot for every ecosystem with auto-merge of web dev-tooling patches | S·low |
| 1.21+ | Bug-fix runs for what use turns up, one bug or small group per run (1.21 and 1.22 done); a bug found later gets a run where it is found, in whatever phase | S·med; O·high for anything that loses or corrupts data |

**Gate** (tested in the test pass, run 2.10b; phase 1B starts without it): you use it daily on phone and laptop next to Joplin for two weeks, re-importing as needed, and no note is lost or broken. Then Joplin is retired.

### Phase 1B — Daily-use polish

| Run | Delivers | Model |
| --- | --- | --- |
| B.1 | Links between notes with a backlinks panel; a link to a deleted page stays in place and is marked as broken | S·high |
| B.1c | Fix a flaky test found in B.1b's full run: `ImportEndpointTests.An_uploaded_export_is_accepted_imported_in_the_background_and_reported` asserts that the upload's temp file is gone the moment the import reports "completed", and fails now and then under a full parallel run; find whether the deletion races the status (a server bug) or only the test, and fix that | S·low |
| B.2 | Tags in the UI (already stored by the import), with add/remove set operations | S·med |
| B.3 | Favorites and recently opened notes; light and dark theme following the system setting | S·low |
| B.4 | Quick switcher and command palette (Ctrl+K), keyboard shortcuts | S·med |
| B.5 | Version history, foundation only (merged in #122): the `page_versions` schema, the per-workspace policy API, the retention job and the snapshot builder. Versions are captured from run B.5b's capture PR on, which also turns the retention job on | O·high → S·high |
| B.5b | The rest of version history, after an Opus review of #122: automatic capture, the history panel with preview, restore with its safety version, and the owner's retention setting in the interface. The cards are [`docs/runs/B.5.md`](runs/B.5.md) (what it must do) and [`docs/runs/B.5b.md`](runs/B.5b.md) (the plan: five PRs) | O·high → S·high |
| B.6 | PWA: installable, with an offline cache and IndexedDB Yjs state | O·high → S·med |
| B.7 | Health endpoint, structured logging, documented backup and restore (pg\_dump plus the attachments volume), admin password reset via CLI | S·low |
| B.8 | Release pipeline: release-please, versioned and signed images with SBOM and provenance, Unraid template and its automatic update, update check, migration upgrade test in CI. The card is [`docs/runs/B.8.md`](runs/B.8.md) (three PRs) | S·med |
| B.9 | Account settings (added by the review of 2026-11-11, `docs/review-2026-11-11.md`): change your own password (the current one asked, every other session ended), change the display name, and the list of signed-in devices with "sign out this device". No run had these, and the session table already keeps what the list needs. The card is [`docs/runs/B.9.md`](runs/B.9.md) (two PRs) | O·high → S·med |
| B.10 | A limit on what live edits can make of a page (same review): the sync hub refuses an update that would take a page's stored bytes past what a client can be sent (three quarters of `Sync:MaxQueuedBytes`, `SyncOptions.MaxStoredBytes`), with an error the editor shows, so a page cannot grow until nobody can open it. The card is [`docs/runs/B.10.md`](runs/B.10.md) (two PRs) | O·high → S·med |

**Gate** (tested in the test pass, run 2.10b; phase 2 starts without it): nothing in daily use makes you miss Joplin.

### Phase 2 — Multi-user and sharing

| Run | Delivers | Model |
| --- | --- | --- |
| 2.1 | Invite users; shared workspaces with owner, editor and viewer roles. The card is [`docs/runs/2.1.md`](runs/2.1.md) (three PRs) | S·high |
| 2.2 | Permission resolution as designed: one function, one recursive query, per-request cache, table-driven test of every combination; the `page_shares` table and the share endpoints with their audit entries; changing a page's place takes editor on every parent involved; a change of access (membership, a share, a move) reaches the sockets that are open (review of 2026-11-11). The card is [`docs/runs/2.2.md`](runs/2.2.md) | O·high → S·high |
| 2.2b | Bad updates (review of 2026-11-11, finding 2.2): bytes that are not a Yjs update make a page fail compaction for good and break it for every client that opens it. When compaction finds one, it is moved out of the log and the administrator is told. Before run 2.3 opens sharing to people outside the workspace. The card is [`docs/runs/2.2b.md`](runs/2.2b.md) | O·high → S·high |
| 2.3 | User shares in the client: share dialog on any notebook or note in two clicks (on the endpoints of run 2.2), "Shared with me" section in the sidebar, the lists (favorites, recent, search, tags) for shared pages, editability per page (the page's own role), an offline copy beside a shared page going to the person's own workspace; and a pasted or dropped attachment from another page getting a row of its own on its new page (see "Attachments"). The card is [`docs/runs/2.3.md`](runs/2.3.md) | S·high |
| 2.4 | Share links for people without an account: view-only or edit, optional expiry and password, revocable. The card is [`docs/runs/2.4.md`](runs/2.4.md) | O·high → S·high |
| 2.5 | To-do notes and the to-do overview: overdue, today, upcoming, completed, filterable per notebook. The card is [`docs/runs/2.5.md`](runs/2.5.md) | S·med |
| 2.6 | Reminders at a to-do's due time, delivered as web push (PWA); by email from run 2.10. The card is [`docs/runs/2.6.md`](runs/2.6.md) | S·high |
| 2.7 | Live cursors and presence via Yjs awareness; per-user history: who changed what, and when | S·med |
| 2.8 | Optional OIDC login (Authentik, Authelia, Keycloak) | O·high → S·med |
| 2.9 | Admin page: users, storage use, backups; per-user quotas and storage reports; the updates compaction refused (run 2.2b), with their page and user | S·med |
| 2.9b | Deleting for good (added by the review of 2026-11-11; both were deferred without a run): trash retention (30 days by default, configurable) with "delete now" in the trash, and the daily job that removes stored files no page refers to after 30 days. Before it (run 2.3 does it): a pasted attachment gets a row of its own on the page it is pasted into (see "Attachments"). A file that a page version names counts as used for as long as that version can still be restored (run B.5b): a restore refuses a version whose file is gone | O·high → S·high |
| 2.10 | Before the first release: metrics endpoint, password reset by email, reminders by email (on the same mail settings as the reset, run 2.6), threat model document | O·high (threat model), S·med (rest) |
| 2.10b | Manual test pass: every check in `docs/test-pass.md` and the gates of phases 1A, 1B and 2, on the Unraid box behind Traefik, a phone and the laptop; what it finds becomes bug-fix runs before 2.11. Then Joplin is retired | S·low to plan the pass; the fixes as 1.21+ |
| 2.11 | First public release (v0.x): self-hosting docs, demo mode with screenshots, performance targets checked against the seeded data set | S·med |

**Gate** (tested in the test pass, run 2.10b): a second person in your household uses a shared workspace without help.

### After the first public release — Feature bounties

Bounties are Inkpact's only funding model. Supporters buy credits and pledge them to the features they want, as in nzb360. The features with the most credits show what to build next and fund the work. Bounties start once real users exist, small and on existing tools: a custom payment and credits platform is a product of its own and only gets built if the simple version proves people want it. Bounties express interest and fund development effort; they never guarantee a feature or a delivery date.

- [ ] Step 1: GitHub issues labelled `bounty`, funded through an existing funding platform, with no custom payment or credits code (one S·low run for labels, templates and the rules page)
- [ ] Published rules: bounties are not delivery guarantees; what happens to funds when a feature ships, is dropped, or is merged with another
- [ ] Check KvK registration and tax obligations for the income before taking the first payment (your task, not a run)
- [ ] Step 2, only if step 1 gets real use: in-app "Feature bounties" page, fed through the server so the CSP stays strict, with an opt-out setting like the update check (S·med)
- [ ] Step 3, only if needed: own credits system through a merchant-of-record provider that handles EU VAT (planned separately, O·high → S·high)

### Phase 3 — Desktop app

| Run | Delivers | Model |
| --- | --- | --- |
| 3.1 | Electron shell loading the same web bundle, pointed at a configurable server | S·med |
| 3.2 | Local SQLite store for Yjs state, full offline editing, sync on reconnect; offline tree changes queued and replayed through the conflict rules | O·high → S·high |
| 3.3 | System tray, global quick-capture shortcut, native reminder notifications | S·med |
| 3.4 | Signed builds for Windows, macOS and Linux with auto-update via CI | S·med |

### Later (not planned yet)

Android app via Capacitor around the web bundle, web clipper, end-to-end encryption, public page sharing.

## Design rules

These rules are fixed before the code that depends on them is written, and each one gets its own tests.

### Tree and metadata conflicts

Yjs merges note content, but the page tree, titles, tags and to-do fields live in Postgres and need their own rules. All tree operations go through the server, which applies them one at a time in a transaction and validates each against the current state.

| Situation | Rule |
| --- | --- |
| Rename vs rename | Last write wins; both titles stay visible in the page's history |
| Move vs move | Last write wins, but a move into the page's own subtree (a cycle) is rejected |
| Move into a deleted parent | Rejected; the client refreshes its tree |
| Edit vs delete | Content edits to a page in the trash are kept; the page stays in the trash |
| Delete a parent | Its children go to the trash with it and come back with it |
| Restore when the parent is gone | Restored to the workspace root, with a notice |
| Restore vs move | Restored to its last location; if that is no longer valid, to the root |
| Tag changes | Stored as add and remove operations on a set, so concurrent changes merge instead of overwriting (`POST /api/pages/{id}/tags`, run B.2: the page row is locked `for update` for the change, so two requests on one page run one after the other; a name already on the page or an id it does not have is a no-op) |
| To-do completed vs edited | Last write wins per field; completing a to-do never touches its content |
| Offline tree changes (desktop, phase 3) | Queued and replayed through these same rules; rejected changes are shown to the user |

Every page carries a version number, raised by every change to its title or place. Clients send the version they last saw, so the server can detect and log conflicts even where last write wins: the change is applied, logged as `tree_conflict`, and the answer says `conflict: true`.

**How the rules are kept:**

- **One change at a time per workspace.** Every tree operation runs in its own transaction and starts by raising the workspace's `tree_version`, which locks the workspace row until the transaction ends. Each operation is therefore checked against the state the one before it left, which is what stops two moves that are each valid from forming a cycle together, and two inserts at the same spot from getting the same key. A unique index on the keys of live siblings (the top level included) makes a tie a database error too.
- **The trash marks only the page that was deleted.** Its descendants are in the trash because an ancestor is, so they leave and come back with it, and a child that was trashed on its own earlier stays in the trash when its parent is restored. The trash shows the top-most trashed pages, which is what a person restores. A page that is only hidden by an ancestor cannot be restored alone (`restore_the_parent`). Metadata operations on a page in the trash are refused (`page_in_trash`).
- **Restoring** puts a page back between the same neighbours when its parent is still usable and its old key is free; if the key was taken it goes right after the nearest key below it; if the parent is gone or in the trash it goes to the end of the top level and the answer says `restoredTo: "root"`.
- **Clients never send a key.** They say where a page goes by naming its neighbours (`afterId`, `beforeId`, which must be live siblings next to each other), and only the server makes the key.

**Ordering:** siblings are sorted by fractional index keys, strings that always leave room between two neighbours, using the established fractional-indexing algorithm (as used by Figma and Linear) rather than a home-grown scheme; use a maintained library on both sides, and only if no maintained .NET one exists, port the small reference implementation and test it against the original. Dragging a page writes one row and never renumbers its siblings.

**The port:** no maintained .NET library exists (the only package is a 2024 release with no license). `FractionalIndex` is therefore a port of `fractional-indexing` 4.0.0 (CC0) with its default alphabets, and a test checks it against about 2,100 cases made by the original package (the generator script is in the repository; the original is not a dependency), plus FsCheck properties on ordering and key length.

### Permission resolution

A user's role on a page is the highest role granted by any of these, and there are no deny rules:

1. Workspace membership (owner, editor, viewer)
2. A user share on the page itself
3. A user share on any ancestor page, so sharing a notebook covers its whole subtree

What follows from this:

- Grants only add up, so no grant can take away access another one gives; checks stay predictable and cheap
- Permissions follow location: moving a page out of a shared notebook drops the access that came from that notebook, while shares on the page itself move with it
- Moving a page to another workspace needs editor rights on both sides
- Members of the workspace with the role editor or owner can share (run 2.2); someone who has a page only through a share does not share it further. Every share records its creator and only counts while that creator is still a member of the page's workspace with at least the shared role, so removing someone, or making them a viewer, switches off the (editor) shares they made, and making them editor again switches them back on. Whether a share counts therefore never depends on another share
- **Changing where a page is takes editor on every parent involved** (run 2.2), the workspace's top level counting as a parent that needs the workspace role: making a page (under its parent), moving one (its parent and the new one), trashing one (its parent) and restoring one (where it goes back to). Someone with an editor share on a notebook edits, makes, moves and trashes pages inside it and renames it, but cannot move the notebook or put it in the trash. A new parent they cannot see is `parent_invalid`; a place they can see but not change is 403; making a page where they have no role at all is 404, asked before the workspace is locked
- A link share gives anyone with the token a role on one page and its subtree, never more than its creator's role, and stops working when the creator loses access. The SQL function `link_role(link, page, at)` (run 2.4; the time is the application's, so a test can move it) gives the link's role when the link is not revoked or expired at `at`, its creator is still a member of the page's workspace with at least that role, the page is the link's page or below it, and no page from it up to the top of the tree is in the trash (a guest never sees the trash, and a page moved out of the shared notebook leaves the link at once); else 0. A property test checks it against a model. A guest is not a user: the endpoints under `/api/links/{linkId}` use the policy `link-guest` (the link's session cookie) and `RequireLinkRole` (the role on the page or file asked for: 404 when none, 403 when too low), and no other endpoint reads the cookie
- **What someone who reaches a workspace only through shares sees** (run 2.3). The SQL function `counting_shares(person, workspace?)` lists the shares to a person that count (their creator is still a member with at least the role they give); `visible_pages(person, workspace)` is the pages those shares name and everything below them (the trash not looked at, as in `page_role`); `visible_live_pages(person, workspace)` is the workspace's `live_pages` for a member and, for anyone else, those among them that `visible_pages` reaches. A page is in `visible_pages` of a non-member exactly when `page_role` gives them a role on it (a property test says so). The policy `RequireWorkspaceAccess` lets a member in with their role, and someone with a counting share in as viewer, which only means "may ask for the lists below"; anyone else is 404. These read endpoints use it and show a non-member only what `visible_live_pages` gives: the tree (`GET .../pages`: a page whose parent is not shown has no parent; the answer also lists `shares`, the caller's counting shares on pages of the tree with their role, for anyone who is not an editor of the workspace, so the client can work out what they may change), the trash (the trashed pages on or below a shared page, a parent that is not theirs left out), search, the tags and a tag's pages (a tag none of their pages has is 404 to a non-member; a page's parent title is left out unless they may see the parent), favorites and recent (a star or a visit is kept when a share goes and shows again when access returns). Everything else stays on the workspace role, so a share-only person gets 404 there: the workspace itself, its members, the export, imports, renaming a tag, and making a page at the top level. `GET /api/workspaces` also lists the workspaces where the person is not a member but has a counting share, after their own, with `role: null` and `shared: true`; `GET /api/shared` lists the person's counting shares in workspaces they are not a member of (page, title, workspace, who shared, role, when), newest first, at most 200, without pages in the trash
- One function computes the effective role, covered by a table-driven test of every combination. It resolves all grants for a page in one recursive query and caches the result per request; that is the first place to optimise if checks get slow. Built in run 2.2 as the SQL function `page_role(person, page)`, behind `IPermissionService.GetPageRoleAsync`, with a property test against a model of the rules. A share gives viewer or editor, so it can raise only a viewer or someone who is not a member: an editor or owner is answered from the membership alone, and anyone else runs the recursive query only when they have a share in that workspace at all (one cached query per request and workspace). A commit-time check (a restore of a version) reads the role again with `LockPageRoleAsync`, which locks what it rests on: the membership, the person's shares on the page and above it, and the memberships of those shares' creators

Phase 1A implemented the workspace-membership part (rule 1) behind the single `IPermissionService`, with per-request caching; run 2.2 added shares and ancestors there, and changed only the endpoints that change a page's place (above). Only a workspace's owner invites, changes roles and removes members (run 2.1). The sync hub reads a role when a page is subscribed, under the page's lock; a change of access reaches the sockets that are open too (runs 2.1 and 2.2): after the commit the hub takes the lock of each affected open page in turn and reads the role of every subscriber again (`page_role`, one query per page; never a role it was told, so two changes close together end in the committed one). No role ends the subscription (`page_not_found`, the page leaves the room with the person's presence, and what the client still sends for it is dropped); a change between viewer and editor sets it in place and says `access_changed`, on which the client subscribes again to read it; an unchanged role says nothing. The affected pages are the open pages of the workspace after a member's role changes or they leave (the shares they made may stop counting for others), the page and its subtree after a share is made, changed or taken away, and the moved page and its subtree after a move in a workspace that has shares (a page moved to another workspace, not planned, would do the same). If reading fails, the sockets that have those pages open close, and their pages read the committed role when they subscribe again. An update is checked under the same lock, so it is stored with the role before the change or refused with the one after it. A Joplin import also checks, before it writes anything and with every page, that the person who started it is still an editor or the owner; otherwise it stops (`import_access_ended`). Every endpoint names a policy (`signed-in`, `admin`) or a role on a workspace or page, and a test fails, naming the endpoint, for any endpoint that does not and is not on the reviewed list of anonymous ones. A caller with no access at all gets 404, so the existence of other people's data does not leak; a caller with too low a role gets 403.

**A share link's guest on the sync hub (run 2.4):** `GET /api/links/{linkId}/sync` (the link's session cookie, the app's own Origin, no user subprotocol) opens a socket on the same hub and with the same frames as `/api/sync`; its connection belongs to the link, not to a user (`SyncPrincipal`). The role of a page is read when it is subscribed, under the page's lock, from `link_role` (never from `page_role`), so a page outside the link's subtree, or in the trash, is `page_not_found`. A guest's update is stored with `user_id` null; a view link's is refused (`read_only`). At most 5 sockets per guest session (`Sync:MaxConnectionsPerLinkSession`, a browser's tabs) and 20 per link (`Sync:MaxConnectionsPerLink`), `429 too_many_connections`, counted apart from the person's 20; someone who opens the link several times can still fill the 20, and they hold the link anyway. Access ends as it does for a member, and a guest has no account to lose: revoking the link closes its sockets at once (`4401 session_ended`, as a logout does); the page and its subtree are read again after a **trash** (`RecheckTrashedAsync`, by a person or by a re-import, only in a workspace with links) and after a move; a creator made viewer or removed is read again with the workspace (`link_role` gives 0, so `page_not_found`: a link gives its own role or nothing, never a lower one). What no event announces is found by the socket's own check, which looks again every `Sync:SessionCheckInterval` and at the moment its session or the link ends, whichever is first: the session is gone or has run out, or the link gives nothing on its page now (expired, revoked, creator lost the role). Each look renews the session as a request does (`ILinkPermissions.HoldSessionAsync`), so a guest who only types is not taken for idle; a look that fails is tried again within 5 seconds, and once the end it last saw has passed the socket closes (`server_error`), so a database that is down for a while never lets a socket outlive its link. The hub asks every link rule of `ILinkPermissions`, never `link_role` itself.

### Compaction guarantees

A page's content is always its snapshot plus the updates after it, and compaction may never change that result.

- **Transactional:** the new snapshot and the removal of merged updates commit in one Postgres transaction, so a crash leaves the old state or the new one, never a mix
- **Watermark:** a snapshot records the highest update sequence number it contains, and never lowers it. Exactly the rows the compaction read are removed, not "every row up to the watermark": sequence numbers are handed out before commit, so a row with a lower number can commit after the read, and deleting by number would lose it. Updates arriving during compaction are untouched
- **One at a time:** a Postgres advisory lock per page prevents two compactions on the same page at the same time; a second one that asks while the lock is held skips. One that asks after the first has committed runs, and takes the next batch of what is still live, so no update is merged twice
- **Idempotent:** running compaction again once nothing is live changes nothing, and the page (snapshot plus live updates) is the same however many runs there were. Under a batch limit a second run is not a no-op: it folds the next batch, as the line above says
- **Verified:** before committing, the new snapshot is decoded and compared with a full replay of the old snapshot plus its updates; a mismatch aborts and logs an error
- **Safety net:** in phase 1A, merged updates move to an archive table and are kept for 30 days instead of being deleted
- **A bad update does not stop a page (run 2.2b):** bytes that are not a Yjs update are found when compaction replays the log (the sidecar answers with its own status and the positions of all of them, protocol version 3). Those rows alone are set aside, in a transaction of their own and under the page's lock: it goes to the archive with `refused_at` set, an `update_refused` audit row names the user whose session sent it, the workspace and the page, and a warning with the update's number and size is logged; then the compaction starts again without them, in the same call. It is in no snapshot, so the full-history check and the history capture leave it out, and the purge never deletes it: it goes when its page is deleted for good, for the administrator to look at (admin page, run 2.9). A snapshot that does not apply is not set aside: the server wrote it, so it stays a failure. A subscribe whose diff is refused because of a live update is sent the stored log as before and asks the compaction worker to take the page in its next round (past the idle wait and the backoff; a request that could not be served, because another compaction held the page or the sidecar was away, is made again). A client skips an update it cannot apply and goes on, and the content of a new page (`POST /pages` with `content`) is checked by the sidecar before it is stored (`400 content_invalid` only when the sidecar names it as not an update; stored unchecked when it is not available or fails otherwise). The hub still does not check updates as they arrive
- **Tested:** property-based tests with random edits, concurrent clients and injected crashes must always end in identical documents

### Attachments

- Stored by SHA-256 hash, so a file uploaded twice is stored once
- Behind one storage interface: a local volume in phase 1A, S3-compatible storage later without changing callers
- Configurable size limit per file, 50 MB by default. A page whose Yjs state is over 5 MiB stays editable but shows a notice that it may be slow. What a page can be is set by what the sync hub can send: a page is opened by one reply that holds its whole state, and a client whose send queue goes over `Sync:MaxQueuedBytes` (16 MiB) is dropped. So an imported note is converted only up to `Import:MaxNoteTextBytes` (8,000,000 bytes of text) and `Import:MaxNoteUpdateBytes` (8 MiB for its update); a note over either becomes a page that holds the note whole as a file (`stored_as_file`), and a body over the file limit is skipped (`item_too_large`). Live edits stop at three quarters of the queue (`SyncOptions.MaxStoredBytes`, 12 MiB): the hub refuses an update that would take the page's stored bytes past it, except a small one (a deletion) up to 13 MiB, so a full page can still be made smaller (run B.10, [sync-protocol.md](sync-protocol.md)). The page keeps the note's text for search in `file_text`. Details, with the arithmetic: [large-pages.md](design-notes/large-pages.md)
- A daily job finds files that no page refers to and deletes them after a 30-day grace period. Not in 1.14: it needs the ids each page's content holds, which compaction will extract next to the plain text, so it gets a run of its own after the trial starts
- An attachment belongs to the page it was uploaded to: whoever may read that page may read the file, wherever its id is shown. Copying it into another page would copy only the id, so there it would show only to people who can read the first page, and break when that page is deleted for good. So a paste or a drop into another page gives the copy a row of its own on that page, pointing at the same stored file (run 2.3). `POST /api/pages/{id}/attachments/adopt` with `{ ids }` (editor on the page, 1 to 200 ids; 400 `attachment_ids_invalid` otherwise) answers `{ ids: { old: new } }`: an id on this page answers itself; one on a page the caller may read (viewer on it, through any role or share) gets a new row here with the same name, type, size and stored file (no new file, no new quota), once, since asking again finds the copy; an unknown id and one on a page the caller may not read are both left out, so the answer does not say which. The client asks after a paste or a drop that brought files, and once when an editor opens a page online, for every file in it (which also repairs a paste made offline or on another device, and the pages pasted into before this run), and then names the new ids in one change that is not in the undo history; when the server cannot be asked the ids stay as they are
- Per-user quotas and storage reports arrive with multi-user in phase 2

### Export

Your data is yours: `GET /api/workspaces/{id}/export` (run 1.18b) gives everything the person can read in a workspace as one zip of Markdown and attachments that opens without Inkpact. The viewer role is enough; a stranger gets 404. Each export that sends anything is a `workspace_exported` line in the audit log, with the workspace (`audit_events.workspace_id`), written when the first byte is about to leave; one that ends as an error sent nothing and is not logged. The download is a link the browser follows, so the app cannot read its answer: the client first asks `GET /api/workspaces/{id}/export/check` (204, or `503 export_unavailable` when the sidecar does not answer; 401 and 404 as everywhere), shows a translated message when that fails, and only then starts the download.

- **Layout.** A page is `Title.md`, the pages under it are in the folder `Title/` beside it, in tree order; attachments are in `_attachments/`, one copy per content; `README.md` at the top explains the layout in the client's language (`export.readme.*`).
- **Pages** have YAML front matter (`title`, `id`, `created`, `updated`, `tags`, to-do fields) and the writer's Markdown (run 1.18a) as body; links between pages and to files are relative paths. File names are valid on Windows, macOS and Linux.
- **Left out:** the trash and what is below it, Yjs state, history, accounts, and files no exported page uses.
- **Streaming, whole or failed.** The zip is written into the response as it is made, with no temporary file; a failure after the first send cuts the connection without writing the zip's index, so a broken download never opens. A file or page that cannot be read is left out and listed in the README.
- The naming rules, the front matter's escaping, the link encoding, the measurements and the known limit (Windows paths over 260 characters): [export.md](design-notes/export.md)

### Joplin import mapping

The import must lose nothing Joplin users care about, and it must be repeatable. Each imported item keeps its Joplin id, so importing again updates pages instead of duplicating them, which lets you run both apps side by side during the switch. A re-import compares three versions of each note: the one last imported, the one in Joplin now and the one in Inkpact now. Changed only in Joplin: updated. Changed only in Inkpact: left alone. Changed in both: Inkpact keeps its version, the Joplin version is saved as a conflict copy beside it, and the report lists it.

| Joplin | Inkpact |
| --- | --- |
| Notebook and nested notebooks | Page with child pages, same nesting; a page lists the pages right under it below its title, so a notebook shows its notes as in Joplin |
| Note (Markdown body) | Page, with the Markdown converted to editor content |
| Internal link `:/noteId` | A link mark to `/p/<pageId>` (run 1.16c): see "Importing again" and the next paragraph. A `#anchor` is dropped (`note_link_anchor_dropped`) |
| Resource (image or file) | Attachment; a picture of a type the editor shows inline (PNG, JPEG, GIF, WebP) becomes an inline image, anything else (SVG included) a file in the text |
| Tags | Tags (stored in 1A, shown and changed in the UI from run B.2) |
| To-do, completed state, due date | To-do fields on the page (UI in phase 2) |
| Alarm | Reminder record for the importing user, from the to-do's due date (delivered from phase 2). Joplin keeps alarms on each device, so a JEX has none; `todo_due` is the alarm time |
| Created and updated times | Kept as the page's timestamps |
| Encrypted notes | Imported decrypted, from a JEX export made in the Joplin desktop app |

Every import ends with a report: counts per type, plus a list of anything skipped or converted imperfectly, such as unsupported Markdown or broken links.

**How the import runs (run 1.15b) and how a note's content is converted (run 1.15).** The export is uploaded once, streamed to `/data/imports`, and one background worker reads it with `System.Formats.Tar`; one workspace imports one file at a time, one transaction per note. Markdig parses Markdown and AngleSharp parses HTML, a mapper builds the editor's own nodes without copying markup through, and the Yjs sidecar writes them as the page's first update, which starts from the fixed first-paragraph update. The paste sanitiser's allow-list (`web/src/editor/allowList.json`) is the one the server's mapper uses. Encrypted items and items in Joplin's trash are left out and said so; while the sidecar is down the import waits, then fails with `sidecar_unavailable`. Details: [import-pipeline.md](design-notes/import-pipeline.md).

- **Links between notes** (run 1.16c). A page made from a Joplin note or notebook gets an id worked out from the workspace and the Joplin id (`PageIds`, a version 8 UUID), so a `:/id` link can become a link mark to `/p/<pageId>` before the note it points to is imported. A link to a note this import does not make points to the page it will have and the report says `note_link_missing`. The editor allows exactly `/p/<lowercase uuid>` as an in-app path (`links.ts`). Details: [links.md](design-notes/links.md)
- **Backlinks and broken links** (run B.1a). The compactor makes a page's rows in `page_links` from the `link` marks the sidecar finds, so backlinks are as fresh as search text; the `LinkBackfill` job indexes pages from before the index. `GET /api/pages/{id}/backlinks` answers from the index with the live pages the person may view. A link to a page in the trash or not found is struck through in the editor. Details: [links.md](design-notes/links.md)
- **Making links** (run B.1b). Typing `[[` opens a menu of the workspace's live pages (read from the tree the tab has, so it works offline); Enter or a click makes a link to `/p/<id>`. **Ctrl+K (Cmd+K) means two things:** with text selected or the caret in a link it opens the link picker, anywhere else it opens search. A link to a page of this app is stored as `/p/<id>` however it was written. Details: [links.md](design-notes/links.md)
- **Tags in the interface** (run B.2). A page's tags show under its title as pills; an editor adds and removes them through `POST /api/pages/{id}/tags` (`{add: names, remove: ids}`). Names are cleaned by the import's rule (`TagNames.Clean`) and matched by lower case, accents counting. The "Tags" view lists tags on at least one live page; a tag's page lists its live pages and lets an editor rename it (`tag_name_taken` and `tag_name_taken_in_trash` refuse a name another tag has). Details: [tags.md](design-notes/tags.md)
- **Importing again** finds every item by its external id in `import_items`; nothing is duplicated. An unchanged note is not parsed. A note that changed is compared three ways (the base, Joplin now, the page now), for its content (run 1.16a) and for each field (run 1.16b): changed only in Joplin, it is taken (the content as one Yjs update written under the hub's page lock, only when nothing was stored since the page was read); changed here, it stays; changed in both, the page keeps its content and Joplin's version becomes a new page right after it. A page the person edited is never overwritten, a note missing from the export is never deleted, and a note Joplin trashed goes to the trash here only when nothing was changed here. A replacement that would leave the page over `Import:MaxNoteUpdateBytes` is compacted right after it is written (run 1.22). Report codes (`title_kept`, `deleted_in_joplin_kept`, `note_link_missing` and the rest), the tree rules for moves and the handling of interrupted imports: [import-reimport.md](design-notes/import-reimport.md)

### Database migrations

- EF Core migrations are the single source of truth for the schema; no manual SQL changes
- Pending migrations are applied automatically on startup, the norm for single-instance self-hosted apps. Regular backups are the admin's responsibility; by default the app also writes a `pg_dump` to the data volume before migrating, which stays quick because attachments live outside the database, and a setting turns it off for large installs. A brand-new database is not dumped (there is nothing to lose), and a failing dump stops the upgrade. The image therefore needs the PostgreSQL client tools (`pg_dump`)
- The app refuses to start against a database newer than itself, with a clear message
- Downgrades are unsupported: roll back by restoring the backup taken before the upgrade
- Backups carry their schema version (the migrations history table is part of every dump)
- CI runs an upgrade test (`deploy/test-upgrade.sh`, run B.8) before any image is published, and on a pull request that adds a migration. The previous release's image (or `edge` before the first release) makes a database and data volume with real content, from a Joplin import, a rename and a favorite. The new image then takes them over, and must give the same answers through its API: the full export byte for byte, the pages, tags, favorites, versions, a search and a file. When it migrated, a dump must be in `/data/backups`. The xUnit suite is not run against the migrated database: it makes a database per test

## Project setup

The whole repository is licensed AGPL-3.0, so anyone running a modified version, including as a hosted service, must share their changes. Contributions come in under the same license with a DCO sign-off; no CLA is needed, since there are no paid features to protect.

**Repository layout (monorepo)**

- `server/` — ASP.NET Core API, WebSocket sync hub, EF Core with Npgsql, background compaction worker; `server/sidecar/` is the Node process running Yjs, a pnpm workspace package that Node runs as TypeScript, without a build step
- `web/` — TypeScript client (Vue 3 + Vite + Pinia), TipTap + Yjs editor, shared by web and desktop
- `desktop/` — Electron shell around `web/` (phase 3)
- `deploy/` — `docker-compose.yml` (app, Postgres; Redis joins when something needs it), Unraid template XML
- `docs/` — architecture notes, sync protocol (`docs/sync-protocol.md`), self-hosting guide, run cards in `docs/runs/`
- `CLAUDE.md` — build and test commands, conventions and the run rules, kept short so every run loads it cheaply

**Tooling**

- pnpm as the only Node package manager from the first commit: pnpm workspaces for `web/` and `desktop/`, version pinned through the `packageManager` field and Corepack, lockfile committed, `pnpm install --frozen-lockfile` in CI
- pnpm supply-chain settings: dependency install scripts blocked except an explicit `onlyBuiltDependencies` allow-list, and a `minimumReleaseAge` so freshly published (possibly compromised) versions aren't installed straight away
- GitHub Actions for everything; see CI/CD below
- Integration tests with Testcontainers for Postgres; sync tests that run two headless clients against one server
- Semantic versioning from v0.1; changelog from conventional commits

**Your own deployment:** run it on Unraid behind Traefik on a test subdomain from phase 1, and dogfood it next to Joplin before migrating.

## CI/CD

GitHub hosts everything, and every step from pull request to an update on your Unraid server is automated, in the same style as GarageStack. The pipeline is built up over runs 1.02, 1.13, 1.20 and B.8 rather than in one go.

Nothing reaches users unless every check is green, and a release is a single merge of the release PR.

**Repository**

- Branch protection on main: pull requests only, required checks, linear history, merged through the merge queue (squash), which tests each pull request on top of main and the ones ahead of it instead of requiring branches to be up to date
- Conventional commits enforced by commitlint; release-please turns them into versions and changelogs
- Issue forms, Discussions, CODEOWNERS, CONTRIBUTING, SECURITY.md with private vulnerability reporting, and a DCO sign-off check on every commit
- Dependabot (part of GitHub, no app to install, as in GarageStack) for npm, NuGet, GitHub Actions, the Docker images and the .NET SDK, grouped, with a 3-day cooldown so it never proposes a version pnpm's `minimumReleaseAge` refuses. Only patch and minor updates of web dev tooling (lint, types, unit-test tooling, commitlint) are merged automatically, since a pull request's checks test all of their effect; runtime dependencies (auth, database, crypto, security libraries), NuGet, Playwright and GitHub Actions always get a manual review

**Every pull request**

To keep waiting short on the free plan, the slow suites do not run on a pull request: the server tests (Testcontainers) and the Playwright run are run locally (`pnpm check:push` before every push, `pnpm check` once per pull request) and by CI in the merge queue, on every merge to main and on manual trigger. A pull request gets lint, types, unit tests, format and build, and the commit checks. The list below is the full set; the pull request runs the quick part, and the merge queue and main run all of it. The queue is what stops a Dependabot update that breaks the server or the editor: nobody runs `pnpm check` for it, and the queue runs the slow suites before anything reaches main. Playwright runs in Playwright's own container image, which has the browsers and their system libraries, so no package mirror is involved.

- Server: dotnet format check, build, xUnit unit tests, Testcontainers integration tests, migration upgrade test; the tests start the real Yjs sidecar, so the job has Node and the workspace dependencies
- Client: ESLint (including the vue-i18n rules), Prettier, vue-tsc type check, Vitest; the same checks for the Yjs sidecar package
- End-to-end: Playwright on desktop and phone viewports (and WebKit) against the real server and the built bundle (the container from 1.13); any CSP violation fails the run
- Security (from 1.20): runs on every pull request, on main, daily at 05:00 UTC (`security.yml`: advisories appear without any change) and, for CodeQL and the Trivy rescan of `edge` and `latest`, weekly
  - `audit`: `pnpm audit` fails on high or worse anywhere and on moderate or worse in what ships; the NuGet check (`.github/scripts/nuget-audit.mjs`) fails on moderate or worse in the shipped projects and high or worse in the test project. NuGetAudit in the build only warns, so a new advisory never turns an unrelated pull request red. An npm advisory without a fixed version that cannot reach what ships may be ignored in `pnpm-workspace.yaml` (`auditConfig.ignoreGhsas`), with a comment that says why and when to drop it; anything else gets fixed
  - `licenses`: every npm and NuGet package against `.github/license-policy.json` (AGPL-3.0 compatible licences, per-package entries with a reason for what has no SPDX expression); `pnpm check:licenses` runs it locally
  - `dependency-review`: fails a pull request that adds a dependency with a moderate or worse advisory
  - CodeQL (`security-extended`) for C#, TypeScript and the workflows, and Trivy for the image (the findings with a fix to the Security tab, so it lists what can be acted on, and HIGH and CRITICAL ones fail the run, plus a Dockerfile misconfiguration scan). CodeQL is not a required job; the ruleset's code scanning rule blocks a merge that adds a high or critical alert
  - `audit`, `licenses` and `dependency-review` are required checks
- Reports posted on the PR: coverage, and bundle size compared with main, with a warning on regressions

**Main and releases**

- Every merge to main publishes an `edge` image to GHCR (amd64 and arm64, each built on its own runner, tied into one index), handy for your own Unraid test instance. It goes through the same checks, signing and attestations as a release (`image.yml`, one path for both)
- Docs and screenshots are rebuilt: Playwright captures screenshots from a demo mode with sample data, as in GarageStack
- Merging the release PR tags the version and creates the GitHub Release with its changelog. release-please opens that PR with a GitHub App's token, because a PR opened with `GITHUB_TOKEN` runs no checks (`release.yml`, run B.8)
- Release images are tagged `x.y.z`, `x.y` and `latest` on GHCR, signed with cosign (keyless), with SBOM and build provenance attestations. They are published after the GitHub Release, once their checks pass
- When the weekly rescan finds fixed vulnerabilities in `latest` (Ubuntu packages fixed after the release), a manual run of `image.yml` with "rebuild release" builds the newest release again from its tag. It goes through the same checks, gets today's packages, and moves `x.y.z`, `x.y` and `latest` to the new digest: same version and code, a different digest. Without it, `latest` would keep the fixed vulnerabilities until the next release
- The Unraid template in your community-apps repository is updated through a pull request there whenever the template changes. The sync is switched off by a repository variable until the first public release (2.11), since a template there is listed in Community Apps
- The app checks GitHub for newer releases through its own server, so the CSP stays strict, and shows a notice; a setting turns this off
- The performance targets are checked against the seeded data set before each release
- From phase 3: Electron installers for Windows, macOS and Linux are built, signed and attached to the release, with auto-update through electron-updater (code-signing certificates for Windows and macOS cost money yearly; budget them before phase 3)

## Quality standards

Every feature ships with unit tests, every user-facing string goes through i18n, all styling uses Tailwind, and the security baseline holds from the first commit — enforced in CI rather than by discipline.

**Testing**

- Backend unit tests: xUnit with NSubstitute; use Shouldly or plain asserts, since FluentAssertions v8+ needs a paid license for commercial use
- Backend integration tests: Testcontainers with a real Postgres for repositories, permission checks and the sync hub
- Frontend unit tests: Vitest + Vue Test Utils for components, Pinia stores, composables and TipTap extensions
- End-to-end: Playwright on a desktop and a phone viewport, including two clients editing one page and one client going offline
- CI gate: all tests pass. Every feature ships with tests, and the critical paths (sync, compaction, tree operations, permissions, import, sanitising) need thorough ones; coverage is reported on every PR but is not a gate, so tests follow risk rather than a percentage
- Phase 0 code is throwaway; its sync scenarios become the first integration tests in phase 1A. Compaction and tree operations also get property-based tests with FsCheck: random edit, move and crash sequences must always converge without data loss

**Accessibility and responsive layout** (run 1.19; a screen added later is added to these)

- `web/e2e/a11y.spec.ts` opens every screen and state on the desktop, a Pixel 7, an iPhone 15 and a 320-pixel phone (the `narrow` project) and fails on any WCAG 2.2 A or AA violation by axe, on sideways scrolling, and, on a touch screen, on a control under 44 by 44 pixels. An exception is written beside the element it is for, with its reason, and never as a rule off for a file
- `web/e2e/keyboard.spec.ts` runs a session without the mouse (sign in and out, the skip link, a new page, rename, move, search, typing, export, trash, restore) and checks where the focus is and that it shows
- `web/src/contrast.test.ts` checks the colour pairs the app uses (text 4.5:1, focus rings and field edges 3:1) and fails on the classes that failed before: a focus ring in `primary-container`, a field edge in `border-subtle`, a to-do faded with opacity, and `outline-none` on an element with a focus ring (Tailwind 4 sets the outline style to none and `outline-2` keeps it)
- The tab's title names the page or screen, a polite live region says which page opened, and a skip link leads past the sidebar

**Internationalisation**

- English and Dutch from the first commit; English is the fallback language
- Client: vue-i18n with one JSON file per language; no hard-coded strings, enforced by the vue-i18n ESLint plugin (missing or unused keys fail the build)
- Server: API errors return codes that the client translates. The server has no texts of its own so far: the few it writes (the export's README) come from the client's `en.json` and `nl.json`, built into the server. How emails get their texts is decided when email arrives (run 2.6 or 2.10)
- Dates, numbers and file sizes formatted with `Intl` in the user's locale
- Language follows the browser, with a per-device override in the user menu (kept in the browser, as built)

**Styling**

- Tailwind CSS v4 with design tokens (colours, spacing, typography) defined once in the theme
- Mobile-first breakpoints; light and dark themes through the tokens themselves: each colour token is `light-dark(<light>, <dark>)` with `color-scheme: light dark` on the root, so the system setting applies with no script and no flash, and no component uses a `dark:` variant. A choice in the user menu (System, Light, Dark; per device, `localStorage`) sets `data-theme` on the root element before the app mounts. The contrast test checks both palettes
- Headless, accessible components (Reka UI) styled with Tailwind; no separate component-library CSS

**Security from day one**

These are in place in phase 1A, because each is painful to add once code and data exist.

- **Strict CSP:** `default-src 'self'`, no `unsafe-inline` or `unsafe-eval`, no nonces or hashes, `frame-ancestors 'none'`, `object-src 'none'`, `base-uri 'none'`, `connect-src 'self'`, which also covers the app's own WebSocket. The editor fits under it: TipTap's own stylesheet (a `<style>` element) is switched off and its few rules are in `style.css`, and the table is serialised without the `style` attribute TipTap would write. Vue's runtime-only build and Tailwind's static CSS need no exception. `upgrade-insecure-requests` is deliberately left out, because it blanks every page of an install served over plain HTTP on a LAN address. The ASP.NET Core app sets the policy on every response, including errors and 404s; a CI end-to-end test (Chromium, Pixel 7, iPhone 15 on WebKit, and plain HTTP on a non-localhost name) fails on any CSP violation or uncaught page error. The exact value is pinned in a server test, so loosening it shows up in review
- **Other security headers:** HSTS (set in Traefik), `X-Content-Type-Options: nosniff`, `Referrer-Policy: no-referrer`, a restrictive `Permissions-Policy`, `Cross-Origin-Opener-Policy` and `Cross-Origin-Resource-Policy: same-origin`, `X-Frame-Options: DENY`, and no `Server` header
- **Content sanitising:** pasted HTML, imported Markdown and rendered content pass through an allow-list sanitiser (DOMPurify on the client, `web/src/editor/sanitize.ts`, and a matching server-side check on import), so stored XSS can't reach shared notes later. Content from other clients arrives through Yjs and never passes a paste handler, so a link's address is also checked when it is rendered: only `http`, `https` and `mailto`
- **Safe attachment serving:** files served with `Content-Disposition: attachment` (images excepted), their own sandboxing CSP and `nosniff`; SVG never rendered inline. Notes reference attachments by id, never by URL, so moving them to a separate domain or S3 later needs no content migration
- **Deny-by-default authorisation:** every endpoint and every WebSocket connection goes through the one permission service, even while there is a single user; a test fails for any endpoint without an explicit policy
- **WebSocket hardening:** authenticated by the same session cookie, Origin header checked against the app's own (a missing one is refused), per-connection message size and rate limits, a cap on sockets per user and pages per socket, bounded send queues, and the role checked on every subscribe (viewers read, editors write). Logout and logout everywhere close the session's sockets at once; a periodic check catches sessions that ended otherwise
- **Sessions:** standard ASP.NET cookie authentication with a Postgres-backed session store (ITicketStore): the cookie holds only a session id, so logout everywhere, revoking one session and removing a user take effect on the next request, without a custom session system. A person sees their own signed-in devices under Settings and signs out any of them, or all but the one they use (run B.9); a changed password signs out all but the one it was changed on; the list shows a handle derived from each session's key (16 bytes of its SHA-256), never the key the cookie holds. 30 days, sliding. Cookies are `HttpOnly` and `SameSite=Lax`. Whenever the browser is on HTTPS (also behind Traefik, through `X-Forwarded-Proto` from a trusted proxy) the cookie is `Secure` and named `__Host-inkpact`; on plain HTTP, which many self-hosters use on a LAN address, it is named `inkpact` without `Secure`, because a browser refuses a `__Host-` cookie there. `Auth:CookieSecure` can force the flag on (`true`) or off (`false`). State-changing API calls must also be `application/json`, which a cross-site form cannot send
- **CSRF:** every state-changing API call (POST, PUT, PATCH, DELETE under `/api`, login and setup included) carries an ASP.NET Antiforgery token in the `X-CSRF-Token` header. `GET /api/auth/state` hands it out, tied to whoever is signed in at that moment, so the client asks again after every login and logout and repeats a call once when the server finds its token out of date. Its cookie (`inkpact-csrf`, `HttpOnly`, `SameSite=Strict`) has no `__Host-` prefix, because Antiforgery uses one fixed cookie name; the token's tie to the user and the JSON-only rule make that harmless
- **Yjs sidecar:** the only code that decodes Yjs updates, which are bytes a user sent. It has no network port, an empty environment, `--disallow-code-generation-from-strings`, a heap limit, a timeout on every call (a stuck request kills the process) and Node's permission model: read access to its own folder only, no writes, no child processes. A Yjs bug reached with crafted bytes should therefore not be able to read the server's configuration, or its environment through `/proc`
- **Passwords:** Argon2id (libsodium; 46 MiB, one iteration, as the OWASP cheat sheet gives first) as an encoded string that is upgraded at login when the parameters change; 12 to 128 characters and no composition rules; an unknown email costs the same time as a wrong password and gets the same answer. A person changes their own under Settings (run B.9): the current password is asked and guarded as a login is (the per-address limit, and a wrong one counts toward the lockout of their email, which also refuses the change while it holds); the new one follows the same rules and may not be the current one; a wrong current password is `400 current_password_invalid`, since the person is still signed in. In one transaction the hash is replaced (only over the hash that was checked, so of two changes at once the second changes nothing; a hash a login only upgraded meanwhile is verified again and taken), every other session of the person is removed, expired ones too, and the lockout is cleared; then the other devices' sync sockets close. Login writes the user's row only over the hash it checked (also when it upgrades the hash) and keeps that row locked until its session is stored, so a login that checked the old password is refused or loses its session to the change; a login whose commit fails signs its stored session out again. A forgotten password is reset from the command line (run B.7)
- **Login throttling:** one address may make 10 login or setup attempts a minute (429, `Retry-After`). Per email address, five wrong passwords lock further logins for a minute, doubling with every further failure up to 15 minutes, and a success or a day without failures starts the count again. An address without an account is counted and locked exactly like one with an account, so the lockout does not show who is registered; its key is a hash, so typed addresses are not kept. The accepted cost: anyone can keep a known address from *new* logins for a while (sessions that exist keep working)
- **ASP.NET Data Protection keys:** persisted to the data volume, so restarts don't log everyone out. They are not encrypted by default: under the trusted-administrator model anyone who can read the volume can read every note, so a certificate kept next to the keys would add nothing. `DataProtection:CertificatePath` encrypts them for installs that keep the certificate elsewhere
- **Invites (run 2.1):** a link is a key for one address: one use, seven days, revocable, and the server keeps only its token's SHA-256, as it keeps a session's handle apart from its key. Only the administrator brings in someone without an account: another owner's invite for an unknown address is refused (`403 invite_needs_admin`), and a sign-up checks again that the invite's maker is still the administrator. The trade-off: that answer tells an owner whether an address has an account here. Every owner is someone the administrator let in, so this is accepted. The two anonymous endpoints (reading an invite and signing up through it) and accepting are rate-limited per address as login is, counted apart from it so a household behind one router can still sign in, and an invite that cannot be used says only `expired` or `used`, nothing about the workspace
- **Shares (run 2.2):** only a member of the workspace with the role editor or owner shares a page, lists its shares or takes one away; the person it was given to may remove their own. Sharing never makes an account: an address without one answers `404 share_no_account`, which tells a workspace editor whether the address has an account here. Every editor is someone an owner let in, so this is accepted, as for invites
- **Web push (run 2.6):** the server's only requests to other hosts. A subscription's endpoint must be HTTPS on the default port, without credentials, at a host on `Push:AllowedHosts` (by default the push services of Chromium browsers, Firefox, Apple and Windows), checked when it is stored and again before every request, so the server cannot be made to call an address of someone's choosing. The requests go through one named `HttpClient` that follows no redirect and gives up after ten seconds. A message is encrypted for the browser (RFC 8291, `aes128gcm`), so the push service sees no title, and signed with the server's VAPID key (an ES256 token per push service, for 12 hours). The endpoint is a secret: no log line holds it (the client factory's own request logging is taken out), nor the keys or the message; the log has the subscription's id, the push service's host, the status and the time it took
- **Share links (run 2.4):** the token is 32 random bytes, only its SHA-256 is stored, and it travels in the address's fragment and in the body of `POST /api/links/open`, never in a path or a query, so no access log holds it; the password is Argon2id. Opening is anonymous, rate-limited per address (counted apart from login and invites) and a link's password is locked per link as an address is at login (five wrong ones, then a minute, doubling to 15; the key is a hash of a different kind from an address's, so nothing typed at a login can count against a link). A link that is unknown, malformed, revoked, whose creator lost the role or whose page is in the trash answers `404 link_not_found`; an expired one `410 link_expired`; a password link `401 link_password_required` before anything is checked. The answer is a session in the cookie `inkpact-link` (`__Secure-inkpact-link` over HTTPS), `HttpOnly`, `SameSite=Strict`, with the `Path` `/api/links/{linkId}/`, so a browser sends it to that link's addresses only and several links can be open in one browser (a `__Host-` cookie must have `Path=/`). The session lasts 30 days from its last use (renewed after a day), never past the link's expiry; only the SHA-256 of its key is stored; a link keeps its 200 most recently used sessions, so opening it again and again pushes out the oldest rather than filling the table (opening is outside the cookie's path, so a browser's earlier session cannot be reused); revoking the link deletes its sessions, and an hourly job removes the expired ones. Anything the guest endpoints answer carries `X-Robots-Tag: noindex`, as does the page `/s` that opens a link. The trade-off, as at login: anyone who holds a link can keep it locked for a while by guessing its password wrongly. Accepted: they hold the link anyway
- **First-run setup:** the first account is created on the setup page and becomes the administrator, but only with a setup code that the server writes to its log at startup (or `Auth:SetupCode`), so whoever reaches a fresh internet-facing install first cannot take it over. Setup is closed for good once an account exists
- **Security audit log:** setup, logins (succeeded, failed, locked), logout and logout everywhere, a device signed out from the settings (`session_revoked`, and `sessions_revoked` for all the others; run B.9), a password changed there (`password_changed`, and `password_change_failed` for a wrong current password; one refused by the lockout is `login_locked`, as at login), a workspace made (`workspace_created`, with the workspace; run 2.1), invites (`invite_created` with the invited address, `invite_revoked`, `invite_accepted`, and `account_created` with the address for an account made through one; each with its workspace; run 2.1), members (`member_role_changed`, `member_removed`, `member_left`, with the workspace, and as the user the member it is about; run 2.1), and shares (`share_created`, `share_changed` and `share_revoked`, with the person who did it as the user and the address it was for, as an invite's row; `share_left` by the person it was given to; each with its workspace and its page; run 2.2), a bad update that compaction set aside (`update_refused`, with the user whose session sent it, the workspace and the page; run 2.2b), share links (`link_created` and `link_revoked` with the member who did it, the workspace and the page; `link_opened` and `link_password_failed` with no user, never the token or the password; run 2.4), in the `audit_events` table: time, type, user, the address that was typed for failed logins, IP address, user agent, and the workspace and page it concerned. Each event is written when it happens and a failing write fails the request. There is no way to read it yet (admin page, run 2.9). Events older than `Audit:RetentionDays` (365 by default, `0` keeps everything) are deleted by a daily job, in batches, whatever their type (run B.7). A password set from the command line (`reset-password`, run B.7) is an event too, without an address
- **Supply chain:** Dependabot for dependency updates (its pull requests skip the commit-message and sign-off checks, which a bot cannot satisfy and nobody can fake, since GitHub sets a pull request's author); `dotnet list package --vulnerable`, `pnpm audit`, CodeQL and a Trivy scan of the container image in CI; the container runs as a non-root user with a read-only root filesystem

**Encryption at rest** is left to the host (disk or volume encryption); Inkpact does not encrypt its database or files itself, and end-to-end encryption remains a non-goal.

**Trusted administrator:** whoever runs the container is trusted. Anyone with access to the database or the attachments volume can read all data, and Inkpact does not try to protect data from the server owner; this follows from leaving end-to-end encryption out of scope.

## Performance targets

Targets hold on your Unraid server over the LAN, against a seeded test set of 10,000 pages and 2 GB of attachments, checked by an automated Playwright run before each release.

| Measure | Target |
| --- | --- |
| Open a page (95th percentile) | under 500 ms |
| Search, first results (95th percentile) | under 200 ms |
| Remote edit visible on another device | under 1 s |
| App usable on a phone from a cold start | under 2 s |
| JavaScript bundle (editor lazy-loaded on first page open) | no hard limit; size tracked in CI, regressions warned |
| Joplin import of 5,000 notes | under 5 minutes |
| Server memory, idle, with 10,000 pages | under 500 MB, so it fits a 2 GB VPS next to Postgres |

## Risks and open decisions

The biggest risk is scope and maintenance load, not technology; every phase must end in something you use daily.

| Risk | Mitigation |
| --- | --- |
| Scope creep toward "Notion clone" | Non-goals list above; feature requests wait until after v1.0 |
| Yjs decoding in .NET is immature | Server stores opaque blobs; a Node sidecar running Yjs does compaction, diffs and text extraction (decided in spike 0.4) |
| Mobile editing on TipTap has rough edges (selection, virtual keyboard) | Test on your own Android phone from phase 1, not at the end |
| Second long-term project next to GarageStack | Ship small phases, keep CI and releases automated, recruit contributors early |
| Storage growth from update logs | Compaction job and history retention from the first release |
| Pro usage limits slow progress | Work in runs that fit one window; Opus only for planning and review of critical runs; logs summarised by the local model; upgrade the plan only if runs regularly stall on limits |
| Sonnet gets a critical path subtly wrong | Every critical run is planned or reviewed by Opus; property tests on sync, compaction and tree operations catch what review misses |

**Deferred on purpose, each with a trigger**

- Metrics endpoint (OpenTelemetry, Prometheus format) with open WebSocket connections, sync latency, compaction duration and database query timings: before the first public release, earlier if a performance target slips
- Password reset by email: before the first public release; CLI reset until then
- Threat model document: before the first public release
- Full accessibility audit: before v1.0, on top of the baseline in 1A
- Search beyond Postgres full-text (fuzzy matching, better ranking): when search annoys you in daily use
- Single server only: stated in the README; clustering is out of scope
- Trash retention: 30 days by default, configurable
- Backup targets: lose at most one day of data and restore within an hour, using nightly pg\_dump plus the attachments volume

**Open decisions**

- [x] Frontend framework: Vue 3 (decided)
- [x] Editor UI: TipTap with Notion-style block handles (decided)
- [x] Data access: EF Core (decided); raw SQL only where a recursive query needs it
- [x] Auth: local accounts in 1A, OIDC in phase 2 (decided)
- [x] Attachment storage: local volume behind a storage interface from day one, S3 implementation later (decided)
- [x] License: AGPL-3.0 for the whole repository, DCO sign-off for contributions, no paid features (decided)
- [x] Build process: runs sized to one Pro usage window; Sonnet by default, Opus for critical design and review, no Fable (decided)
- [x] Project name: Inkpact (decided); still to claim the GitHub org, Docker Hub and GHCR names, npm and NuGet prefixes, and a domain
