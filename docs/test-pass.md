# Manual test pass

Hands-on testing is done once, just before the first public release (run 2.10b in `docs/architecture.md`), not per run or per phase. This was decided on 2026-11-07. Until then, implementation goes on, and Joplin stays the main app.

This file collects everything that needs a person, a phone or the Unraid box. Every run adds the checks it cannot automate here, under its own run number, and keeps them in its card's "For the test pass" section (the older cards call it "For the trial"). A check that fails becomes an issue and a bug-fix run before 2.11.

**Setup:** the app on the Unraid box behind Traefik on its subdomain, the laptop, and an Android phone. A real Joplin export is needed for the import checks.

## The gates

- [ ] **Phase 1A:** you use it daily on phone and laptop next to Joplin for two weeks, re-importing as needed, and no note is lost or broken. Then Joplin is retired.
- [ ] **Phase 1B:** nothing in daily use makes you miss Joplin.
- [ ] **Phase 2:** a second person in your household uses a shared workspace without help.

## Phase 1A

### 1.13: running on Unraid
- [ ] The instance runs on Unraid behind Traefik on the test subdomain. You sign in, create a page, and edit it from a phone.

### 1.14: attachments
- [ ] A photo from the phone's camera roll, added from the toolbar, shows on the laptop.
- [ ] A large PDF downloads through Traefik.
- [ ] After `docker compose pull && up -d`, earlier attachments are still there.

### 1.15 and 1.16: the Joplin import
- [ ] Your real Joplin export imports, and the report's list of imperfect conversions makes sense.
- [ ] A few notes with images, tables and checklists look right on the phone and on the laptop.
- [ ] Re-import: change a note in Joplin, one in Inkpact and one in both. Export, import again, and check the three outcomes and the report.
- [ ] A note open on the phone updates while you watch during a re-import.
- [ ] Links between your notes work on the phone and the laptop.
- [ ] Your largest note opens, and the large-page notice makes sense.

### 1.17: search
- [ ] Search for a word you know is in an old Joplin note, with and without its accents, and half typed.
- [ ] Search on the phone: open, type, open a result, and the keyboard does not cover the results.
- [ ] Type a new word into a page, wait two minutes, and search for it.

### 1.18: export
- [ ] Export, open the zip on the laptop, and open a few notes in a text editor and in Obsidian (or Joplin's "Import Markdown"): pictures show, links between notes work, nested notebooks are folders.
- [ ] Export on the phone: the download starts and ends.
- [ ] Behind Traefik, export a large library and check that it arrives whole (the zip opens). The proxy must not buffer the response or time it out.

### 1.19: responsive and accessible
- [ ] With TalkBack on the phone: open a page from the drawer and hear its title; open search and hear the results.
- [ ] With the phone's text size at its largest: the drawer, a page, search and the import report still fit without scrolling sideways.
- [ ] Keyboard only on the laptop, for a while of real use: anything the automated walk did not cover.

### 1.21: offline edits on a large page
- [ ] Behind Traefik, on the laptop, open an imported note of several MB. Go offline in DevTools and type at the end. On the phone, delete that paragraph. Bring the laptop back online. A copy appears beside the note and holds your text. This also checks that Traefik lets a request of about 13 MB through.
- [ ] The same with the phone as the offline side (airplane mode), on a small note.

### 1.22: a changed large note
- [ ] Change a note of several MB (up to about 5 MB of text) in Joplin, export, and import again. The report says it was updated (no file), and the page opens at once on the phone and on the laptop with the new text.

## Phase 1B

### B.1a: backlinks and broken links
- [ ] With your real library: a note you know other notes link to shows them under "Linked from", on the laptop and on the phone. (Right after the update, give it a minute: the index is made when the server starts.)
- [ ] Trash a page that others link to: their links to it are struck through, and "Linked from" on it still lists what links to it. Restore it: the links are whole again.
- [ ] Open a note with a broken link with a screen reader (TalkBack): the reason is read after the link.

### B.1b: making links
- [ ] On the phone, with the on-screen keyboard open: type `[[` in a note and pick a page; the link opens that page. Then select a word, tap the Link button in the toolbar and link it to a page; then tap the Link button with nothing selected: the menu of pages opens.
- [ ] On the laptop: select a word and press Ctrl+K, link it to a page; press Ctrl+K again with nothing selected: search opens.
- [ ] Link a word to a web address with Ctrl+K, then change it and remove it from the menu under the link.
- [ ] Paste a page's address from the address bar into another page: after a few minutes the other page lists it under "Linked from".
- [ ] With TalkBack (phone) or a screen reader (laptop): the menu of pages and the picker are announced, with the number of results and the option that is chosen.

### B.2: tags in the interface
- [ ] With your real library: a note you tagged in Joplin shows its tags, on the laptop and on the phone; the "Tags" view in the sidebar lists them with sensible counts.
- [ ] On the phone, with the on-screen keyboard open: add an existing tag and a new one to a note, remove one.
- [ ] Rename a tag from its own page, remove a tag from a note, then import the same Joplin export again: both changes are still there.
- [ ] With TalkBack (phone) or a screen reader (laptop): the tag row and the add-tag field are announced, with the number of suggestions.

### B.3: favorites, recently opened pages and the light theme
- [ ] On the phone, switch the system between light and dark: Inkpact follows, also in the browser's bar; on the laptop, choose Light in the user menu with a dark system, reload: still light.
- [ ] Read a long note in the light theme in daylight on the phone, and in the dark theme at night: both comfortable; the editor's toolbar, menus, notices and the import report readable in both.
- [ ] Star a page on the laptop: it is at the top of the sidebar on the phone. Open a page on the phone: it is first under "Recently opened" on the laptop.
- [ ] With TalkBack (phone) or a screen reader (laptop): the star is announced as a toggle with its state, and the recent list with its heading.

### B.4: quick switcher, command palette and keyboard shortcuts
- [ ] On the phone, open the palette with the on-screen keyboard up; switch between pages, tags and commands, scroll the results, open a page and a tag, and check that the keyboard does not cover the chosen item.
- [ ] Star and open pages on one device, then open the palette on the other and clear the Pages field: Favorites and Recent are current, do not repeat a page, and no trashed page is offered.
- [ ] On the laptop, check Ctrl+K in the editor with and without a selection and with the caret in a link; try the command and new-page shortcuts, including in an input and with a dialog open. Check a non-Latin or AltGraph layout (US-International: Ctrl+Alt+N outside text makes a page, AltGr+N in text still types "ñ") and Cmd/Option on a Mac if available.
- [ ] With TalkBack on the phone and a screen reader on the laptop, hear the active scope, results, errors and shortcut help; move through the list and dismiss it back to the opener, or the menu button when the drawer was closed.
- [ ] With the real Joplin library, search and switch pages quickly, and type in the editor with the palette closed: neither action should feel held up by the palette.

### B.5: version history, restore and retention
_Built in run B.5b: capture (PR 1), the panel (PR 2), the protection of typing during a replacement (PR 3), restore (PRs 4 and 5) and the settings screen (PR 5). On restore: when the page's newest version already shows the page as it is, that version is protected and becomes the safety version, so the history shows no copy of it labelled "Before a restore"._
- [ ] On the laptop, change a page's title and content, wait for a version, preview and restore an earlier one, then restore the before-restore version. Check a picture and an internal link, and confirm tags and the page's place did not change.
- [ ] Open the same page on the phone and laptop. Edit it on the phone with the tab kept open and offline, restore an older version on the laptop, then reconnect the phone: the offline text remains in the page or an announced copy. Also try restoring while the other device is editing.
- [ ] In a spare test workspace, change the history windows and cap, turn history off and on, reload, and check the warning and availability of older versions. A non-owner cannot change the setting; do not use the real library to test destructive limits.
- [ ] On the phone and with TalkBack or a laptop screen reader, open the history list, preview, confirmation and settings; check labels, focus, scrolling, both themes and returning to the editor.
- [ ] After the upgrade that brings the capture (B.5b, PR 1), leave the real library alone for an afternoon and check that pages get their first version (`select count(distinct page_id) from page_versions` grows towards the number of pages), that typing stays smooth meanwhile, and that the app's log names no page as unreadable.
- [ ] Run a Joplin re-import of a changed note while typing in that note on the phone: the typed text is in the page or in an announced copy (B.5b, PR 3).

### B.6: installable PWA and offline Yjs persistence
- [ ] On the laptop over HTTPS, install Inkpact if the browser offers it. Open a page online, disconnect the network, edit and reload the same page URL; confirm the text survives with an honest local-only/offline status. Reconnect and confirm a second client receives the edit once.
- [ ] Repeat on an Android phone. On an iPhone, add the app to the Home Screen manually, then check offline reload and reconnect; do not expect the same install prompt as Chromium.
- [ ] Open a page never loaded on the device while offline and confirm it is reported unavailable, not shown as empty. Check that tree mutations and attachment uploads are unavailable offline.
- [ ] With an offline edit pending, make a newer app version available. Confirm the open editor is not forced to reload and the edit is not discarded; update after the pending change is safe.
- [ ] With nothing pending and Inkpact open in one tab (and in the installed phone app), make a newer version available and choose **Update now**: the app reloads in the new version. With a second tab open it asks to close that tab first.
- [ ] Sign out on a shared laptop profile, then check the browser's site data (or reopen a cached page URL offline): synced pages of that account are gone; a page with an edit that had not reached the server is still there for that account only.
- [ ] Restart the server or switch the phone between Wi-Fi and mobile data while a page is open: the sidebar, header and title stay; only the sync status changes. Typing in a large imported note stays smooth with the network on and off.
- [ ] In a spare account/profile, sign out and sign in as another account. Confirm the prior account's cached notes and pending edits are not visible or sent as the new account.
- [ ] In a disposable multi-user workspace when available, downgrade or revoke a user's access while that user has a pending offline edit. On reconnect, confirm the edit stays on the device and is not sent; restore edit access and check that the original account can recover it. Also confirm a viewer can read a previously confirmed page but cannot edit it.
- [ ] If using an HTTP LAN install, confirm it still works online and does not claim PWA installation or service-worker caching support.

### B.7: health, logs, backup and restore, password reset
- [ ] On Unraid, let the daily backup of the appdata folder run (or the script in the self-hosting guide, with User Scripts), then restore from that folder alone into a spare stack within an hour, following the guide word for word: notes, tags, attachments and sign-in are there.
- [ ] Stop Postgres while the app runs: Unraid's Docker tab shows Inkpact unhealthy, and healthy again after Postgres is back. Upgrade across a migration with the real library: the dump before it does not mark the container unhealthy.
- [ ] Reset the password from the container console, sign in with it, and check that the other signed-in browser (the phone) is signed out within five minutes.
- [ ] Read the app's log in Unraid's log viewer: one line per entry, nothing from a note in it.
- [ ] With a PostgreSQL you already run: `deploy/inkpact.sh backup`, then `restore` into an emptied database. CI does not run these two; they were run by hand against a stack on a PC in run 2.9.

### B.8: releases, the Unraid template and the update check
_Built in three PRs: the version and the update check, the release pipeline, the Unraid template. The first release is cut once the release App is set up (CONTRIBUTING, "Releases")._
- [ ] Signed in as the administrator with an older version running, the account menu says a newer one is out, and the settings screen links to its notes. As another account (from phase 2), neither says so.
- [ ] With `UpdateCheck__Enabled=false`, the container makes no request to `api.github.com` (the router's or Pi-hole's log).
- [ ] Install Inkpact on Unraid from the template's URL with a PostgreSQL 18 container: the `chown`, the connection string, the setup code. The Docker tab shows it healthy, and it works behind Traefik.
- [ ] After the next release, Unraid's "Check for updates" offers it; updating keeps notes, attachments and sign-in, and a dump appears in `/data/backups` when the release has a migration.
- [ ] `cosign verify` of the installed tag on the laptop, with the guide's command.
- [ ] At 2.11: switch `UNRAID_CA_SYNC` on, merge the first sync PR in the CA repository, and find Inkpact in Community Apps.
### B.9: account settings
- [ ] **Devices:** on the laptop, Settings → "Signed-in devices" shows the laptop and the phone with readable names ("Safari on iOS"). Sign the phone out from the laptop: the phone goes to the login page within seconds if the app is open, or at its next request.
- [ ] **All the others:** sign in on a third browser, then "Sign out all other devices" on the laptop: the other two are signed out, the laptop is not.
- [ ] **Display name:** change it; the account menu shows the new name at once, and so does the author of the next renamed page's version.
- [ ] **Password:** with a page open on the phone, change the password on the laptop. The phone is signed out at once; the laptop stays signed in; the new password signs in on the phone, the old one does not. The browser offers to save the new password.
- [ ] **Lockout:** type a wrong current password five times. The change is refused for a minute (it says when to try again), and so is a login with that email on the phone.

### B.10: a size limit on live edits
- [ ] **The limit, on the laptop:** paste a large text (a few MB) into one page again and again. Before it passes about 12 MB, the editor says the change was not saved. Copy a line from the page, then discard the change: the page is editable again, as it was before the last paste.
- [ ] **Shrinking:** on a page at the limit, delete a large part. Within a minute the page takes a paste again.
- [ ] **The phone:** open that page on the phone while the laptop is refused. It opens, and shows nothing of the refused paste.
- [ ] **A reload keeps it:** with a change refused on the laptop, reload the page. The notice is back, with the change; only "Discard unsaved change" removes it.

### The review of 2026-11-11
- [ ] With the device in dark mode, start the installed app (laptop and phone): note whether the title bar and the first screen are light until the page has loaded (the manifest has one theme colour, the light one). If it flashes, that is a finding for a fix run.
- [ ] Read the whole interface in Dutch once. 13 strings are the same in English and Dutch; most are names (Inkpact, Joplin), but note any that should have been translated.
- [ ] If the install sits behind two proxies (a tunnel in front of Traefik), set `Network__ForwardLimit` to `2`, make a wrong login from two networks and check that the audit log shows two different addresses, neither of them the tunnel's.
- [ ] On an Android phone, look at the installed app's icon: without a maskable icon Android crops the plain one into a circle. Note whether it looks cut off.

Runs B.7 and B.8 add their checks here.

## Phase 2

Runs 2.1 to 2.10 add their checks here.

### 2.1: several workspaces, invites and members

- **Workspaces on a phone:** open the drawer, make a workspace from the switcher at its top, and switch back and forth. Each shows its own pages; the phone opens the last one chosen after a reload, and the laptop keeps its own choice.
- **A page link of the other workspace:** with one workspace open, open a link to a page of the other (copied from the address bar). The page opens and the switcher shows its workspace.
- **The household gate:** invite a second person in the household on their phone. They open the link, make an account, find the shared workspace, and edit a page you see change on the laptop, without help.
- **Only the administrator brings in someone new:** as the second person, make a workspace and invite an address that has no account. The form says it needs the administrator.
- **A viewer:** invite someone as a viewer. On their phone, nothing can be changed: no editing, no new pages, no moving.
- **A used link:** open the same invite link a second time, and once after revoking it. The page says why it no longer works.
- **Copying the link on a phone:** "Copy link" puts it on the clipboard (over HTTPS behind Traefik); paste it into a message.
- **Removing:** remove the second person while they have a page open on their phone. The page says it cannot be found at once, without a reload, and the workspace leaves their switcher. Put the phone offline afterwards: the workspace's pages are no longer on it, except one with an edit that had not reached the server.
- **Changing a role:** make an editor a viewer while they have a page open. The page turns read-only without a reload; make them editor again and they can type, and what they typed meanwhile is not lost.
- **Leaving:** as the second person, leave the shared workspace from the settings. Their own workspace opens, and the owner's member list no longer has them.

### 2.2b: bad updates

- **A bad update in the log:** with a page open on two devices, put a bad update into the page's log (a script against the server's database: `insert into page_updates (page_id, data, created_at) values ('<page id>', '\xffffffff', now())`). Keep typing on both: both stay in sync and nothing shows. Within a couple of minutes the row is in `page_updates_archive` with `refused_at` set, there is one `update_refused` row in `audit_events`, and the page's search text and history still work.

### 2.3: sharing in the client (PR 2)

- **The household gate, with a share:** share one notebook (not the workspace) with the second person, in the dialog: "Share…" in the notebook's row menu, and "Share" in its page header. On their phone they find it under "Shared with me", and see nothing else of the workspace: the tree, search, tags, favorites and recent pages hold only the notebook.
- **Viewer then editor:** share as viewer; they cannot type. Make them editor while the page is open on their phone: they can type without a reload, and add a page inside the notebook, but not move or trash the notebook itself.
- **Taking it away:** remove the share while it is open on their phone: the page closes and the section empties.
- **Leave:** as the second person, tap "Leave" on the row (and in the page header): they are asked, and the page goes from their sidebar.
- **Offline copy:** as the second person, edit the shared page offline, have the owner trash it meanwhile, and come back online: the copy is in the second person's own workspace and the notice says so.

### 2.3: the share dialog (PR 3)

- **Two clicks, on the phone too:** "Share…" in a row's menu and "Share" in the page header both open the dialog, with the keyboard open over it and the list scrolling inside it. Only the owner and the editors of the workspace see either.
- **Wrong addresses:** an address with no account answers in words under the field (and does not reveal more than that); your own address and a 101st person do too. The Dutch text reads well.
- **A role in the dialog while the other person has the page open:** viewer to editor and back: the other phone follows at once. Removing asks first, and the page closes on the other phone.
- **A share on a notebook, seen on a page inside it:** the dialog of the inner page lists the person "from <notebook>", with a link that opens the notebook, and no way to change it there.
- **A share that stopped counting:** make the one who shared a viewer (or remove them from the workspace), open the dialog as an owner: the share says "Not active", and "Make active" brings it back under your name.

### 2.3: a picture across pages (PR 4)

- **A picture into a shared notebook:** on the laptop, copy a picture from a private note and paste it into the shared notebook (and drag one from another tab): on the second person's phone the picture shows, and keeps showing after the private note goes to the trash. Their phone cannot open the private note.
- **Pasted offline:** paste a picture from another page while offline, then come back online and reopen the page: the picture is the page's own now (the second person sees it).
- **Old pages:** a page that had a picture pasted into it before this run, opened by an editor once, shows to the second person afterwards.
- **A viewer:** a viewer opening such a page changes nothing and sees no error.

### 2.4: share links (PRs 3 and 4)

- **A link to someone without an account:** in the share dialog, make an edit link with a password to one notebook, copy it, send it to a phone that is not signed in. It asks for the password, shows the notebook and its pages, and lets them type; the laptop sees it live, and the phone sees the laptop's typing.
- **Behind Traefik:** the link opens over HTTPS, the cookie is `__Secure-inkpact-link` with the path `/api/links/<id>/`, and Traefik's access log has `/s` without the token. After opening, the phone's address bar shows `/s/<link>/<page>`, never the token; a reload there needs no password.
- **Ending it:** revoke the link while it is open on the phone: the page closes and says the link no longer works. A link that ended (pick today as its end date and wait past midnight): the same, at the latest after the session check's interval. Moving the page out of the notebook, or putting it in the trash: the same.
- **A view link:** the phone reads and cannot type, and the files and pictures show.
- **Someone with an account:** opening a link to a page they already have (as a member, or shared to them) takes them to it with their own role.
- **The end date:** pick a day from the date field on the phone (iPhone and Android) and on the laptop; a date typed by hand that the browser cannot read is refused under the field, not made into a link without an end.
- **Nothing else:** from the guest's phone, try another page's address under the link (`/api/links/<id>/pages/<other>`) and the member's `/api/...` addresses: nothing answers.


### 2.5: to-dos (PRs 2 and 3)

- **Joplin's to-dos:** after importing a JEX with to-dos (some done, some with a due date), a notebook's list shows a box in front of each to-do, ticked for the done ones, and none in front of a note; the sidebar shows the same state as an icon. Tick one on the phone; on the laptop it is ticked after opening its notebook again.
- **The due date field:** pick a date and a time on the phone (iPhone and Android) and on the laptop; the same wall-clock time shows on both in the same zone. A to-do due a minute from now says it is overdue on its open page within a minute.
- **A re-import after ticking here:** the tick stays, and the import's report says Joplin's state was not taken when it differs.
- **Offline:** tick a to-do with the network off: the box goes back and a notice says why.
- **The overview:** on the phone and the laptop, `/todos` shows the to-dos of the open workspace in their sections; a to-do due a minute from now moves to Overdue while the overview is open, and the count beside the sidebar's To-dos goes up. Narrow it to one notebook, reload: it stays narrowed. New to-do makes one in that notebook and opens it with the title to type.


### 2.6: reminders (PRs 2, 3 and 4)

- **Devices:** turn reminders on in Settings and send a test notification from Chrome on Android (the installed app), an iPhone (added to the home screen), and Firefox and Chrome on the laptop. Each arrives with every Inkpact tab closed. On the iPhone in Safari without the home-screen app, Settings says to add it.
- **Behind Traefik on Unraid:** the container can reach the push services. `Push__Subject` is set, or the origin is the real HTTPS address (Apple refuses `localhost`).
- **A to-do:** set a due date two minutes ahead; at that time every device with reminders on shows its title. Tapping the notification opens the page, in the app if it is open. The time in the text is the device's local time, in Dutch when the app was in Dutch when reminders were turned on, and after switching the language in the account menu.
- **Stopping:** sign out on the phone, or sign it out from the laptop's Settings, and it gets no more reminders; its Settings show them off after signing in again. Tick the to-do before its time, and nothing arrives.
- **The import's reminders:** on the day this ships, the old Joplin to-dos do not all go off. A Joplin to-do due tomorrow reminds you tomorrow.
- **A shared notebook:** the second person in the household gets no reminder of your to-dos until they turn on their own bell (PR 4). When the share is taken away, their reminder does not arrive.
- **The bell (PR 4):** on the phone, the bell on a to-do's line is easy to tap and reads "Remind me" with its state to VoiceOver and TalkBack. On the iPhone in Safari, turning it on says this device shows no reminders and leads to Settings, which says to add Inkpact to the home screen. Turned off on the laptop, the phone's overview shows no bell on that to-do after a reload, and no notification arrives at its time.


### 2.7: presence (PR 2)

- **Two people:** on the laptop and the phone with two accounts, open one shared page. Each sees the other's initials and caret; the caret keeps its place while both type in the same paragraph. The name above the caret does not cover what you are typing on the phone, and the text does not move when a caret passes.
- **Coming and going:** lock the phone, and it goes from the laptop; unlock it, and it is back. Aeroplane mode: gone once the server gives up the connection.
- **A guest:** open an edit link in a private window. The member sees "Guest"; the guest sees "Someone" and no name anywhere.
- **Both themes:** the four colours are readable, on the caret's name and the initials, and a caret is easy to find on the page.
- **A screen reader:** the button above the page reads "Also here:" with the names, and a caret in the text is not read out.

### 2.7: who wrote a version (PRs 3 and 4)

- **History:** two accounts type in one page. Wait three minutes and open its history: the version names both. Look again after a week, when the versions have been thinned: the version that stayed names both.
- **Show changes (PR 4):** turn it on in that version: what was typed since the version before is underlined, and what was deleted is struck through but still readable. Look at it on the phone, in both themes, and with a long page: the marks appear quickly, or the panel says the versions are too large to compare.

### 2.7b: who changed a page outside its text

- **Two people:** one ticks a to-do, tags it and moves it to another notebook; the other opens its history and sees three lines with the right name. Someone who only has that page through a share sees that it was moved, but not from where or to where.
- **A re-import:** change a to-do and a notebook in Joplin and import again: the page's history says so, "through an import".

### 2.8: signing in through your own identity provider (PR 3)

- **Each provider:** Authentik on the Unraid box behind Traefik; Authelia and Keycloak in a container with a test user. Follow "Signing in with Authentik, Authelia or Keycloak" in the guide word for word, link the account, sign out, and sign in with the button.
- **The phone:** the button in the installed app on an iPhone and on Android: you come back in the app itself, signed in, and not in a browser next to it.
- **Two-factor:** with passwords off, the provider asks for its second step, and there is no other way in. The login page shows only the button.
- **An invite:** someone new takes one with the button and sees the shared workspace.
- **The provider off:** stop it. The button says that it cannot be reached; signing in with a password still works, and whoever is signed in notices nothing.
- **Wrong on purpose:** a wrong client secret, and Authentik without a signing key: the log has the line that the guide's table names.

### 2.9: the daily dump (PR 3)

- **On the Unraid box:** the morning after the update there is a dump in the appdata folder's `backups`, and after eight days there are seven. The appdata backup takes them along.
- **Back up now,** on the administrator's page: it says that it is being made and then that it is there, also with your real library, and it is in the list.
- **A disk that is nearly full:** with less than 2 GB free on the disk of the appdata folder, or less than twice the last dump, the status says so; with less than twice the last dump, none is made. With plenty of room, on a large array too, it says nothing.

### 2.9: the administrator's page (PR 4)

- **Blocking:** block the second person while the installed app is open on their phone. It signs out by itself, signing in says that the account is blocked, and a link they made does not open. Unblock them: they are back in with everything, and the link opens again.
- **The dot:** stop the sidecar, or make the disk nearly full, and open the app again: Administration in the account menu has a dot, and the page says why. Solve it and open the page: it says that everything works.
- **On the phone:** the four parts read well with your real data, the security log and its two filters too.
- **The numbers:** the free room is that of the share `/data` is on, and the size of the files is about that of `/data/attachments`.

### 2.9b: deleting for good

- **After the update on the Unraid box:** nothing in the trash is gone, and each page has 30 days from the update.
- **A real notebook:** delete a large imported notebook for good while someone else works in the same workspace: they notice nothing, except that a page of it they had open says that it is gone.
- **Joplin:** import again after deleting a few notes for good: they stay away and the report counts them; with **Also bring back notes that were deleted here** ticked, they are back.
- **The trash on the phone:** each page says in how many days it goes. **Delete now** and **Empty the trash** ask first, with a number that is right for a notebook of hundreds of pages. The second person, an editor, has neither button.
- **Typed on the train:** open a page on the phone, turn the connection off, type something; delete the page for good on the laptop; turn the connection on. The phone says that the page was deleted and still shows what you typed. Close the app and open the page again: it is still there. **Copy the whole page** (this could not be tested on a real iPhone), paste it into another page, and then remove it from the device.
- **The storage page** says after a deletion how much room comes back, and on about which day.
- **The room comes back:** set `Attachments__KeepUnusedDays` to `1`, delete a page with a large file for good, and look three days later: `/data/attachments` is smaller by about its size, and every other picture still opens. With a dump made by **Back up now** just before, the file stays until that dump is removed.
- **Every picture is still there:** after the update, a day after the first look, open some imported notes with many pictures, and an old version of one that had others: all of them show. Two months later once more.

### 2.9c: deleting a workspace or an account, and limits

- **The second person deletes their account** on the phone: the shared workspace is still there for you with what they wrote, and their own notes are gone. Invite them again: a new, empty account.
- **Delete a workspace** with a large imported notebook in it while the second person has a page of it open: they are told, and land in their own workspace.
- **A limit:** set one just above what someone uses, and add photos from the phone until it is reached: the message says what to do, and typing goes on.
- **An import that does not fit:** give yourself a limit below the size of your Joplin export: nothing is imported, and the page says how much is missing. Take the limit away: it goes in.
- **The installed app after deleting the account:** it shows the login page with "Your account is deleted", and with the connection off nothing of the notes is there.

### 2.10: mail and a forgotten password (PR 1)

- **Your own mail provider,** set up from the guide alone. Change your password: the mail that says so arrives, not in the spam folder, and reads well on the phone.
- **A wrong password for the mail account:** the administrator's page and the log say what is wrong, and the log has no address in it.

### 2.10: what goes by mail (PRs 2 and 3)

- **A reminder by mail** in the container on the Unraid box: at the right time in your own zone, with the date in your language. With both switches on, the notification and the mail both come, once.
- **On the phone, from the mail app:** ask for a new password, open the link, choose one, sign in. The laptop is signed out. The link opens in the browser and not in the installed app: see whether that is clear enough.
- **Another address:** change it to a second mailbox of yours. The link works only where you are signed in, the old mailbox hears of it, and "Forgot your password?" goes to the new one from then on.

### 2.10: metrics (PR 4)

- **Prometheus on the Unraid box,** set up from the guide alone, reads the numbers for a day of normal use. Put them next to the performance targets in `docs/architecture.md`: searching, opening a page, a change that goes on, memory when nobody works.

### 2.10: the threat model (PR 5)

- **After the update everyone is still signed in,** on the phone and the laptop, and a reminder still arrives on the phone.
- **Read `docs/threat-model.md` once as someone who does not know Inkpact:** is each accepted risk one that you would accept for your own notes?

### 2.10a: the key of an invite

- **Behind Traefik:** invite someone, let them take it on their phone, and look in Traefik's access log: it has `/invite` and no key.
- **From a chat app on the phone:** the link opens with its key, also in the browser that the chat app has inside it.
