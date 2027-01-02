# Manual test pass

Hands-on testing is done once, just before the first public release (run 2.10b in `docs/architecture.md`), not per run or per phase. This was decided on 2026-11-07. The plan of the pass is the card [`docs/runs/2.10b.md`](runs/2.10b.md).

This file collects everything that needs a person, a phone or the Unraid box. A run that cannot automate a check adds it here, to the sitting it fits in, with the number of the run in front, and keeps it in its card's "For the test pass" section (the older cards call it "For the trial"). A check that fails becomes an issue and a bug-fix run before 2.11.

**Setup:** the app on the Unraid box behind Traefik on its subdomain, the laptop, and an Android phone. Sitting 2 needs a real Joplin export, sitting 6 a Mac with Safari, and sitting 7 a second person.

**While testing:** tick what works. What does not: note the sitting, the check and what you saw. Issues are public, so no titles, text or pictures from your own notes go in them.

## Rehearsal: on a PC, before the sittings

Claude does these on the maintainer's PC, with the released image, a PostgreSQL and a real Traefik in Docker, and browsers in place of the phone. No real notes. What it finds is fixed before sitting 1.

Done on 2026-12-25, on `edge` of commit ecab94a (the code of 0.18.0). A tick means that it was seen to work there. What was found is in [the card](runs/2.10b.md#results-of-the-rehearsal).

- [x] 1.14 · A large PDF downloads through Traefik.
- [x] 1.14 · After `docker compose pull && up -d`, earlier attachments are still there.
- [x] 1.18 · Behind Traefik, export a large library and check that it arrives whole (the zip opens). The proxy must not buffer the response or time it out.
- [x] 1.21 · Behind Traefik, on the laptop, open an imported note of several MB. Go offline in DevTools and type at the end. On the phone, delete that paragraph. Bring the laptop back online. A copy appears beside the note and holds your text. This also checks that Traefik lets a request of about 13 MB through.
- [x] 1.22 · Change a note of several MB (up to about 5 MB of text) in Joplin, export, and import again. The report says it was updated (no file), and the page opens at once on the phone and on the laptop with the new text.
- [x] B.5 · In a spare test workspace, change the history windows and cap, turn history off and on, reload, and check the warning and availability of older versions. A non-owner cannot change the setting; do not use the real library to test destructive limits.
- [x] B.6 · Open a page never loaded on the device while offline and confirm it is reported unavailable, not shown as empty. Check that tree mutations and attachment uploads are unavailable offline.
- [x] B.6 · With an offline edit pending, make a newer app version available. Confirm the open editor is not forced to reload and the edit is not discarded; update after the pending change is safe.
- [x] B.6 · With nothing pending and Inkpact open in one tab (and in the installed phone app), make a newer version available and choose **Update now**: the app reloads in the new version. With a second tab open it asks to close that tab first.
- [x] B.6 · Sign out on a shared laptop profile, then check the browser's site data (or reopen a cached page URL offline): synced pages of that account are gone; a page with an edit that had not reached the server is still there for that account only.
- [x] B.6 · In a spare account/profile, sign out and sign in as another account. Confirm the prior account's cached notes and pending edits are not visible or sent as the new account.
- [x] B.6 · In a disposable multi-user workspace when available, downgrade or revoke a user's access while that user has a pending offline edit. On reconnect, confirm the edit stays on the device and is not sent; restore edit access and check that the original account can recover it. Also confirm a viewer can read a previously confirmed page but cannot edit it.
- [x] B.6 · If using an HTTP LAN install, confirm it still works online and does not claim PWA installation or service-worker caching support.
- [x] B.7 · Reset the password from the container console, sign in with it, and check that the other signed-in browser (the phone) is signed out within five minutes.
- [x] B.7 · With a PostgreSQL you already run: `deploy/inkpact.sh backup`, then `restore` into an emptied database. CI does not run these two; they were run by hand against a stack on a PC in run 2.9.
- [x] B.8 · Signed in as the administrator with an older version running, the account menu says a newer one is out, and the settings screen links to its notes. As another account (from phase 2), neither says so.
- [x] B.8 · With `UpdateCheck__Enabled=false`, the container makes no request to `api.github.com` (the router's or Pi-hole's log).
- [x] B.8 · `cosign verify` of the installed tag on the laptop, with the guide's command.
- [x] B.10 · **The limit, on the laptop:** paste a large text (a few MB) into one page again and again. Before it passes about 12 MB, the editor says the change was not saved. Copy a line from the page, then discard the change: the page is editable again, as it was before the last paste.
- [x] B.10 · **Shrinking:** on a page at the limit, delete a large part. Within a minute the page takes a paste again.
- [x] B.10 · **A reload keeps it:** with a change refused on the laptop, reload the page. The notice is back, with the change; only "Discard unsaved change" removes it.
- [x] review · If the install sits behind two proxies (a tunnel in front of Traefik), set `Network__ForwardLimit` to `2`, make a wrong login from two networks and check that the audit log shows two different addresses, neither of them the tunnel's.
- [x] 2.1 · **A page link of the other workspace:** with one workspace open, open a link to a page of the other (copied from the address bar). The page opens and the switcher shows its workspace.
- [x] 2.1 · **A used link:** open the same invite link a second time, and once after revoking it. The page says why it no longer works.
- [x] 2.2b · **A bad update in the log:** with a page open on two devices, put a bad update into the page's log (a script against the server's database: `insert into page_updates (page_id, data, created_at) values ('<page id>', '\xffffffff', now())`). Keep typing on both: both stay in sync and nothing shows. Within a couple of minutes the row is in `page_updates_archive` with `refused_at` set, there is one `update_refused` row in `audit_events`, and the page's search text and history still work.
- [x] 2.3 · **Wrong addresses:** an address with no account answers in words under the field (and does not reveal more than that); your own address and a 101st person do too. The Dutch text reads well.
- [x] 2.3 · **A share that stopped counting:** share a page with the right to edit, then make the one who shared a viewer (or remove them from the workspace), open the dialog as an owner: the share says "Not active", and "Make active" brings it back under your name.
- [x] 2.3 · **Pasted offline:** paste a picture from another page while offline, then come back online and reopen the page: the picture is the page's own now (the second person sees it).
- [x] 2.3 · **Old pages:** a page that had a picture pasted into it before this run, opened by an editor once, shows to the second person afterwards. (Made in a version from before run 2.3, then updated.)
- [x] 2.3 · **A viewer:** a viewer opening such a page changes nothing and sees no error.
- [x] 2.4 · **Behind Traefik:** the link opens over HTTPS, the cookie is `__Secure-inkpact-link` with the path `/api/links/<id>/`, and Traefik's access log has `/s` without the token. After opening, the phone's address bar shows `/s/<link>/<page>`, never the token; a reload there needs no password.
- [x] 2.4 · **Ending it:** revoke the link while it is open on the phone: the page closes and says the link no longer works. A link that ended (pick today as its end date and wait past midnight): the same, at the latest after the session check's interval. Moving the page out of the notebook, or putting it in the trash: the same.
- [x] 2.4 · **A view link:** the phone reads and cannot type, and the files and pictures show.
- [x] 2.4 · **Someone with an account:** opening a link to a page they already have (as a member, or shared to them) takes them to it with their own role.
- [x] 2.4 · **Nothing else:** from the guest's phone, try another page's address under the link (`/api/links/<id>/pages/<other>`) and the member's `/api/...` addresses: nothing answers.
- [x] 2.5 · **Offline:** tick a to-do with the network off: the box goes back and a notice says why.
- [x] 2.8 · **Two-factor:** with passwords off, the provider asks for its second step, and there is no other way in. The login page shows only the button.
- [ ] 2.8 · **The provider off:** stop it. The button says that it cannot be reached; signing in with a password still works, and whoever is signed in notices nothing. (Seen with Keycloak and Authelia. With Authentik the browser shows the proxy's error page instead, see the card.)
- [x] 2.8 · **Wrong on purpose:** a wrong client secret, and Authentik without a signing key: the log has the line that the guide's table names.
- [x] 2.9 · **A disk that is nearly full:** with less than 2 GB free on the disk of the appdata folder, or less than twice the last dump, the status says so; with less than twice the last dump, none is made. With plenty of room, on a large array too, it says nothing.
- [x] 2.9 · **The dot:** stop the sidecar, or make the disk nearly full, and open the app again: Administration in the account menu has a dot, and the page says why. Solve it and open the page: it says that everything works.
- [x] 2.9b · **After the update on the Unraid box:** nothing in the trash is gone, and each page has 30 days from the update. (On the PC: from a version before run 2.9b.)
- [x] 2.9b · **The room comes back:** set `Attachments__KeepUnusedDays` to `1`, delete a page with a large file for good, and look nine days later, when the daily dumps from before it are gone: `/data/attachments` is smaller by about its size, and every other picture still opens. With a dump made by **Back up now** just before, the file stays until that dump is removed.
- [x] 2.9c · **An import that does not fit:** give yourself a limit below the size of your Joplin export: nothing is imported, and the page says how much is missing. Take the limit away: it goes in.
- [x] 2.10 · **A wrong password for the mail account:** the administrator's page and the log say what is wrong, and the log has no address in it.
- [x] 2.10a · **Behind Traefik:** invite someone, let them take it on their phone, and look in Traefik's access log: it has `/invite` and no key.

## Sitting 1: the Unraid box

At the laptop, with the guide open. Afterwards Inkpact runs for real, and the two weeks of sitting 8 can start after sitting 2.

- [ ] B.8 · Install Inkpact on Unraid from the template's URL with a PostgreSQL 18 container: the `chown`, the connection string, the setup code. The Docker tab shows it healthy, and it works behind Traefik.
- [ ] 1.13 · The instance runs on Unraid behind Traefik on the test subdomain. You sign in, create a page, and edit it from a phone.
- [ ] B.7 · Read the app's log in Unraid's log viewer: one line per entry, nothing from a note in it.
- [ ] B.7 · Stop Postgres while the app runs: Unraid's Docker tab shows Inkpact unhealthy, and healthy again after Postgres is back. Upgrade across a migration with the real library: the dump before it does not mark the container unhealthy.
- [ ] 2.9 · **The numbers:** the free room is that of the share `/data` is on, and the size of the files is about that of `/data/attachments`.
- [ ] 2.6 · **Behind Traefik on Unraid:** the container can reach the push services. `Push__Subject` is set, or the origin is the real HTTPS address (Apple refuses `localhost`).
- [ ] 2.10 · **Your own mail provider,** set up from the guide alone. Change your password: the mail that says so arrives, not in the spam folder, and reads well on the phone.
- [ ] 2.10 · **A reminder by mail** in the container on the Unraid box: at the right time in your own zone, with the date in your language. With both switches on, the notification and the mail both come, once.
- [ ] 2.8 · **Each provider:** Authentik on the Unraid box behind Traefik; Authelia and Keycloak in a container with a test user. Follow the [guide for single sign-on](guides/single-sign-on.md) word for word, link the account, sign out, and sign in with the button. (Authelia and Keycloak are in the rehearsal; here only Authentik.)
- [ ] 2.10 · **Prometheus on the Unraid box,** set up from the guide alone, reads the numbers for a day of normal use. Put them next to the performance targets in `docs/architecture.md`: searching, opening a page, a change that goes on, memory when nobody works.
- [ ] 2.9 · **On the Unraid box:** the morning after the update there is a dump in the appdata folder's `backups`, and after eight days there are seven. The appdata backup takes them along.
- [ ] B.7 · On Unraid, let the daily backup of the appdata folder run (or the script in the [backup guide](guides/backup.md), with User Scripts), then restore from that folder alone into a spare stack within an hour, following the guide word for word: notes, tags, attachments and sign-in are there.
- [ ] B.8 · After the next release, Unraid's "Check for updates" offers it; updating keeps notes, attachments and sign-in, and a dump appears in `/data/backups` when the release has a migration.

## Sitting 2: your own notes

At the laptop, with a fresh export from Joplin. Joplin stays as it is.

- [ ] 2.9 · **Back up now,** on the administrator's page: it says that it is being made and then that it is there, also with your real library, and it is in the list.
- [ ] 1.16 · Your real Joplin export imports, and the report's list of imperfect conversions makes sense.
- [ ] 1.16 · A few notes with images, tables and checklists look right on the phone and on the laptop.
- [ ] 1.16 · Your largest note opens, and the large-page notice makes sense.
- [ ] 1.16 · Links between your notes work on the phone and the laptop.
- [ ] 2.5 · **Joplin's to-dos:** after importing a JEX with to-dos (some done, some with a due date), a notebook's folder in the sidebar shows a box in front of each to-do, the done ones under **Completed**, and none in front of a note. Tick one on the phone; on the laptop it is ticked too.
- [ ] 2.10c · **Your notebooks after the update:** note a few of them before the update (what is in them, which have text of their own), and compare after it. Each is a folder with the same pages in it; one with text of its own has that text as its first page. The log says how many there were. Then import again: nothing comes in twice.
- [ ] 2.6 · **The import's reminders:** on the day this ships, the old Joplin to-dos do not all go off. A Joplin to-do due tomorrow reminds you tomorrow.
- [ ] B.2 · With your real library: a note you tagged in Joplin shows its tags, on the laptop and on the phone; the "Tags" view in the sidebar lists them with sensible counts.
- [ ] B.1a · With your real library: a note you know other notes link to shows them under "Linked from", on the laptop and on the phone. (Right after the update, give it a minute: the index is made when the server starts.)
- [ ] 1.17 · Search for a word you know is in an old Joplin note, with and without its accents, and half typed.
- [ ] 1.17 · Type a new word into a page, wait two minutes, and search for it.
- [ ] B.4 · With the real Joplin library, type in the search field above the pages: the list keeps up with every letter, also with the advanced part open, and typing in the editor does not feel held up by it.
- [ ] B.1a · Trash a page that others link to: their links to it are struck through, and "Linked from" on it still lists what links to it. Restore it: the links are whole again.
- [ ] 1.18 · Export, open the zip on the laptop, and open a few notes in a text editor and in Obsidian (or Joplin's "Import Markdown"): pictures show, links between notes work, nested notebooks are folders.
- [ ] 1.16 · Re-import: change a note in Joplin, one in Inkpact and one in both. Export, import again, and check the three outcomes and the report.
- [ ] 2.5 · **A re-import after ticking here:** the tick stays, and the import's report says Joplin's state was not taken when it differs.
- [ ] B.2 · Rename a tag from its own page, remove a tag from a note, then import the same Joplin export again: both changes are still there.
- [ ] 2.7b · **A re-import:** change a to-do and a notebook in Joplin and import again: the page's history says so, "through an import".
- [ ] 2.9b · **Joplin:** import again after deleting a few notes for good: they stay away and the report counts them; with **Also bring back notes that were deleted here** ticked, they are back.
- [ ] 2.9b · **The storage page** says after a deletion how much room comes back, and on about which day.

## Sitting 3: the laptop

- [ ] B.6 · On the laptop over HTTPS, install Inkpact if the browser offers it. Open a page online, disconnect the network, edit and reload the same page URL; confirm the text survives with an honest local-only/offline status. Reconnect and confirm a second client receives the edit once.
- [ ] 1.19 · Keyboard only on the laptop, for a while of real use: anything the automated walk did not cover.
- [ ] 2.10c · **F6** in Chrome, Firefox and, if available, Safari on a Mac: from the middle of a text to the page list and back, and the cursor is where it was. The browser does not take the key for itself.
- [ ] B.1b · On the laptop: select a word and press Ctrl+K, link it to a page; press Ctrl+K again with nothing selected: the cursor is in the search field above the pages.
- [ ] B.4 · On the laptop, check Ctrl+K in the editor with and without a selection and with the caret in a link; try the command and new-page shortcuts, including in an input and with a dialog open. Check a non-Latin or AltGraph layout (US-International: Ctrl+Alt+N outside text makes a page, AltGr+N in text still types "ñ") and Cmd/Option on a Mac if available.
- [ ] B.1b · Link a word to a web address with Ctrl+K, then change it and remove it from the menu under the link.
- [ ] B.1b · Paste a page's address from the address bar into another page: after a few minutes the other page lists it under "Linked from".
- [ ] B.5 · On the laptop, change a page's title and content, wait for a version, preview and restore an earlier one, then restore the before-restore version. Check a picture and an internal link, and confirm tags and the page's place did not change. (When the newest version already shows the page as it is, that version becomes the safety version, and there is no copy called "Before a restore".)
- [ ] B.9 · **Display name:** change it; the account menu shows the new name at once, and so does the author of the next renamed page's version.
- [ ] B.9 · **All the others:** sign in on a third browser, then "Sign out all other devices" on the laptop: the other two are signed out, the laptop is not.
- [ ] B.9 · **Lockout:** type a wrong current password five times. The change is refused for a minute (it says when to try again), and so is a login with that email on the phone.
- [ ] review · With the device in dark mode, start the installed app (laptop and phone): note whether the title bar and the first screen are light until the page has loaded (the manifest has one theme colour, the light one). If it flashes, that is a finding for a fix run.
- [ ] review · Read the whole interface in Dutch once. 13 strings are the same in English and Dutch; most are names (Inkpact, Joplin), but note any that should have been translated.
- [ ] 2.10 · **Read `docs/threat-model.md` once as someone who does not know Inkpact:** is each accepted risk one that you would accept for your own notes?

## Sitting 4: the phone, with the laptop next to it

An Android phone with the app installed.

- [ ] sync · **To-dos follow by themselves:** with the list or the to-dos on both screens, tick and untick one on the laptop: the phone shows it within a second, without touching it, and the other way round. Lock the phone for a few minutes, untick two on the laptop, and unlock: they are right within about three seconds. The same with a checklist inside a page that is open on both.
- [ ] sync · **So do tags, favorites, the bell and shares:** with one page open on both screens, star it, give it a tag and turn its bell off on the laptop: the phone follows within a second. Share a page with someone who has Inkpact open: it appears under **Shared with me** without a reload, and goes when you take it away.
- [ ] review · On an Android phone, look at the installed app's icon: without a maskable icon Android crops the plain one into a circle. Note whether it looks cut off.
- [ ] 2.1 · **Workspaces on a phone:** make a workspace with **Workspace** in the account menu (your name, at the bottom right), and switch back and forth, also from the to-dos. Each shows its own pages; the phone opens the last one chosen after a reload, and the laptop keeps its own choice.
- [ ] home · **The home screen,** on Android and on an iPhone: the list scrolls smoothly, and the bar at the bottom is easy to reach with one hand, also on an iPhone with a line for the home gesture below it. (The iPhone half goes with sitting 6.)
- [ ] home · **The bar makes room,** on Android and on an iPhone: scroll down in a long page and the bar slides away, scroll up a little and it is back. It is also there at the end, and does not come and go by itself when the page springs back there. Write something: the buttons of the editor are right above the keyboard, without the bar between them. Put the keyboard away: the bar is there, with the buttons above it. (The iPhone half goes with sitting 6.)
- [ ] home · **Back, in the installed app,** on Android and on an iPhone: open three pages, one after the other through their links, and swipe back. You go through them and end at the list, at the place where it was. One more swipe leaves the app on Android. On an iPhone, which swipes from the left edge, nothing flashes or shows twice. (The iPhone half goes with sitting 6.)
- [ ] home · **Finding the way back,** on Android and on an iPhone: swipe along the pages under "Recently opened", also to the right at their start, which must not go back a page. Open one from the middle of the list and go back: its line lights up for a moment, and the list did not move. (The iPhone half goes with sitting 6.)
- [ ] home · **Back after a reminder:** open the app by tapping a reminder while it was closed. The arrow at the top left goes to the list.
- [ ] home · **Away for a while:** with a page open, use other apps until the phone has thrown Inkpact out, and open it again. The page is there, and the arrow and Pages both go to the list.
- [ ] menu · **Moving pages with a finger,** on Android and on an iPhone: hold a page until its menu opens (no text is selected, and the page does not open when you let go), and unlock the list with the lock above it and drag a page by the six dots in front of it: onto another, between two, and in a long list to a place that was not on the screen. (The iPhone half goes with sitting 6.)
- [ ] menu · **The menu of a row,** with TalkBack on Android and VoiceOver on an iPhone: the rows have no button that is drawn, but swiping past a page gets to “Actions for” with its title, and a double tap opens the menu. (The iPhone half goes with sitting 6.)
- [ ] B.3 · On the phone, switch the system between light and dark: Inkpact follows, also in the browser's bar; on the laptop, choose Light under Settings → Display with a dark system, reload: still light.
- [ ] B.3 · Read a long note in the light theme in daylight on the phone, and in the dark theme at night: both comfortable; the editor's toolbar, menus, notices and the import report readable in both.
- [ ] 1.19 · With the phone's text size at its largest: the home screen with its bar, a page, search and the import report still fit without scrolling sideways.
- [ ] 1.14 · A photo from the phone's camera roll, added from the toolbar, shows on the laptop.
- [ ] 1.17 · Search on the phone, on Android and on an iPhone: on a page, tap the magnifying glass. The list comes with the cursor in the field at the top and the keyboard up. The same from the list itself, where the field takes the place of the app's name, and the arrow beside it closes it. Type: the list above the keyboard changes, and its last result can be scrolled into view. Enter on the keyboard puts it away. Open a result, then go back: the results are still there. (The iPhone half goes with sitting 6.)
- [ ] B.1b · On the phone, with the on-screen keyboard open: type `[[` in a note and pick a page; the link opens that page. Then select a word, tap the Link button in the toolbar and link it to a page; then tap the Link button with nothing selected: the menu of pages opens.
- [ ] B.2 · On the phone (iPhone and Android), with the on-screen keyboard open: **Add tag** opens a dialog that stays above the keyboard with its **Close** button; add an existing tag and a new one to a note, remove one. Zoom in on the dialog with two fingers: it does not get smaller.
- [ ] B.4 · On the phone, open the advanced part of the search with the on-screen keyboard up; switch between pages, tags and commands, scroll the results, open a page and a tag, and check that the keyboard does not cover the chosen item.
- [ ] B.3 · Star a page on the laptop: it is at the top of the sidebar on the phone. Open a page on the phone: it is first under "Recently opened" on the laptop, and the other way around on top of the phone's list.
- [ ] #54 · **Page icons:** on the phone, choose **Add icon** on a page and pick an emoji from the phone's own keyboard, with the keyboard open: it is before the title there and on the laptop. After an import, your Joplin notebooks have their icons in the sidebar.
- [ ] B.4 · Open pages on one device, then go to the empty search field on the other: the recently opened pages are current, and no trashed page is offered.
- [ ] 2.5 · **The overview:** on the phone and the laptop, `/todos` shows the to-dos of the open workspace in their sections; a to-do due a minute from now moves to Overdue while the overview is open, and the count beside the sidebar's To-dos goes up. Narrow it to one notebook, reload: it stays narrowed. New to-do makes one in that notebook and opens it with the title to type.
- [ ] B.6 · Restart the server or switch the phone between Wi-Fi and mobile data while a page is open: the sidebar, header and title stay; only the sync status changes. Typing in a large imported note stays smooth with the network on and off.
- [ ] 1.21 · The same with the phone as the offline side (airplane mode), on a small note.
- [ ] 2.9b · **Typed on the train:** open a page on the phone, turn the connection off, type something; delete the page for good on the laptop; turn the connection on. The phone says that the page was deleted and still shows what you typed. Close the app and open the page again: it is still there. **Copy the whole page** (this could not be tested on a real iPhone), paste it into another page, and then remove it from the device.
- [ ] B.5 · Open the same page on the phone and laptop. Edit it on the phone with the tab kept open and offline, restore an older version on the laptop, then reconnect the phone: the offline text remains in the page or an announced copy. Also try restoring while the other device is editing.
- [ ] 1.16 · A note open on the phone updates while you watch during a re-import.
- [ ] B.5 · Run a Joplin re-import of a changed note while typing in that note on the phone: the typed text is in the page or in an announced copy (B.5b, PR 3).
- [ ] B.10 · **The phone:** open that page on the phone while the laptop is refused. It opens, and shows nothing of the refused paste.
- [ ] 2.6 · **A to-do:** set a due date two minutes ahead; at that time every device with reminders on shows its title. Tapping the notification opens the page, in the app if it is open. The time in the text is the device's local time, in Dutch when the app was in Dutch when reminders were turned on, and after switching the language in the account menu.
- [ ] 2.6 · **Stopping:** sign out on the phone, or sign it out from the laptop's Settings, and it gets no more reminders; its Settings show them off after signing in again. Tick the to-do before its time, and nothing arrives.
- [ ] B.9 · **Devices:** on the laptop, Settings → Account → "Signed-in devices" shows the laptop and the phone with readable names ("Safari on iOS"). Sign the phone out from the laptop: the phone goes to the login page within seconds if the app is open, or at its next request.
- [ ] B.9 · **Password:** with a page open on the phone, change the password on the laptop. The phone is signed out at once; the laptop stays signed in; the new password signs in on the phone, the old one does not. The browser offers to save the new password.
- [ ] 2.1 · **Copying the link on a phone:** "Copy link" puts it on the clipboard (over HTTPS behind Traefik); paste it into a message.
- [ ] 2.10a · **From a chat app on the phone:** the link opens with its key, also in the browser that the chat app has inside it.
- [ ] 2.10 · **On the phone, from the mail app:** ask for a new password, open the link, choose one, sign in. The laptop is signed out. The link opens in the browser and not in the installed app: see whether that is clear enough.
- [ ] 2.10 · **Another address:** change it to a second mailbox of yours. The link works only where you are signed in, the old mailbox hears of it, and "Forgot your password?" goes to the new one from then on.
- [ ] 1.18 · Export on the phone: the download starts and ends.
- [ ] 2.9 · **On the phone:** the four parts read well with your real data, the security log and its two filters too.
- [ ] 2.9b · **The trash on the phone:** each page says in how many days it goes. **Delete now** and **Empty the trash** ask first, with a number that is right for a notebook of hundreds of pages. The second person, an editor, has neither button.
- [ ] 2.9c · **A limit:** set one just above what someone uses, and add photos from the phone until it is reached: the message says what to do, and typing goes on.
- [ ] 2.10c · **To-dos in the list:** tick five in a row in the list without opening one, and open five without ticking one.

## Sitting 5: with a screen reader

TalkBack on the phone, and one on the laptop where the check asks for it.

- [ ] 1.19 · With TalkBack on the phone: open a page from the list and hear its title, go back with the arrow and go on in the list where you were; open search and hear the results. Go through a long page with swipes to its end, and on to the bar at the bottom.
- [ ] B.1a · Open a note with a broken link with a screen reader (TalkBack): the reason is read after the link.
- [ ] B.1b · With TalkBack (phone) or a screen reader (laptop): the menu of pages and the picker are announced, with the number of results and the option that is chosen.
- [ ] B.2 · With TalkBack (phone) or a screen reader (laptop): the tag row and the dialog of **Add tag** are announced, with the number of tags that match, which ones the page has, and what was added or removed.
- [ ] B.3 · With TalkBack (phone) or a screen reader (laptop): the star is announced as a toggle with its state, and the recent list with its heading.
- [ ] B.4 · With TalkBack on the phone and a screen reader on the laptop, hear the active scope, results, errors and shortcut help; move through the list and dismiss it back to the opener.
- [ ] B.5 · On the phone and with TalkBack or a laptop screen reader, open the history list, preview, confirmation and settings; check labels, focus, scrolling, both themes and returning to the editor.
- [ ] 2.7 · **A screen reader:** the button above the page reads "Also here:" with the names, and a caret in the text is not read out.

## Sitting 6: Safari on a Mac

There is no iPhone to test on. Safari on macOS, in a virtual machine, takes its place: read "iPhone" as Safari on the Mac, and "home screen" as the Dock. If the virtual machine gets no notifications at all, note that and leave those checks open. What only an iPhone can show stays untested, and the guide says so.

- [ ] B.6 · Repeat on an Android phone. On an iPhone, add the app to the Home Screen manually, then check offline reload and reconnect; do not expect the same install prompt as Chromium. (The Android half goes with sitting 4.)
- [ ] 2.6 · **Devices:** turn reminders on in Settings and send a test notification from Chrome on Android (the installed app), an iPhone (added to the home screen), and Firefox and Chrome on the laptop. Each arrives with every Inkpact tab closed. On the iPhone in Safari without the home-screen app, Settings says to add it. (The Android half goes with sitting 4.)
- [ ] 2.6 · **The bell (PR 4):** on the phone, the bell on a to-do's line is easy to tap and reads "Remind me" with its state to VoiceOver and TalkBack. On the iPhone in Safari, turning it on says this device shows no reminders and leads to Settings, which says to add Inkpact to the home screen. Turned off on the laptop, the phone's overview shows no bell on that to-do after a reload, and no notification arrives at its time. (The Android half goes with sitting 4.)
- [ ] 2.5 · **The due date dialog:** pick a date in the calendar and a time on the phone (iPhone and Android) and on the laptop; the same wall-clock time shows on both in the same zone. A to-do due a minute from now says it is overdue on its open page within a minute. (The Android half goes with sitting 4.)
- [ ] 2.4 · **The end date:** pick a day from the date field on the phone (iPhone and Android) and on the laptop; a date typed by hand that the browser cannot read is refused under the field, not made into a link without an end. (The Android half goes with sitting 4.)
- [ ] 2.8 · **The phone:** the button in the installed app on an iPhone and on Android: you come back in the app itself, signed in, and not in a browser next to it. (The Android half goes with sitting 4.)

## Sitting 7: with a second person

Someone in the household, on their own phone. Start with the gate, before explaining anything. The last checks delete things, so keep to this order, and use a workspace made for it where one is deleted.

- [ ] 2.1 · **The household gate:** invite a second person in the household on their phone. They open the link, make an account, find the shared workspace, and edit a page you see change on the laptop, without help.
- [ ]  · **Phase 2:** a second person in your household uses a shared workspace without help.
- [ ] 2.3 · **The household gate, with a share:** share one notebook (not the workspace) with the second person, in the dialog: "Share…" in the folder's row menu. On their phone they find it under "Shared with me", and see nothing else of the workspace: the tree, search, tags, favorites and recent pages hold only the notebook.
- [ ] 2.3 · **Viewer then editor:** share as viewer; they cannot type. Make them editor while the page is open on their phone: they can type without a reload, and add a page inside the notebook, but not move or trash the notebook itself.
- [ ] 2.10c · **What was shared before the update** is still there for the second person after it, with everything in it, and a link you made to a notebook still opens.
- [ ] 2.3 · **Two clicks, on the phone too:** "Share…" in a row's menu and "Share" in the page header both open the dialog, with the keyboard open over it and the list scrolling inside it. Only the owner and the editors of the workspace see either.
- [ ] 2.3 · **A role in the dialog while the other person has the page open:** viewer to editor and back: the other phone follows at once. Removing asks first, and the page closes on the other phone.
- [ ] 2.3 · **A share on a notebook, seen on a page inside it:** the dialog of the inner page lists the person "from <notebook>", with a link that opens the notebook, and no way to change it there.
- [ ] 2.3 · **Taking it away:** remove the share while it is open on their phone: the page closes and the section empties.
- [ ] 2.3 · **Leave:** as the second person, tap "Leave" on the row (and in the page header): they are asked, and the page goes from their sidebar.
- [ ] 2.3 · **Offline copy:** as the second person, edit the shared page offline, have the owner trash it meanwhile, and come back online: the copy is in the second person's own workspace and the notice says so.
- [ ] 2.3 · **A picture into a shared notebook:** on the laptop, copy a picture from a private note and paste it into the shared notebook (and drag one from another tab): on the second person's phone the picture shows, and keeps showing after the private note goes to the trash. Their phone cannot open the private note.
- [ ] 2.7 · **Two people:** on the laptop and the phone with two accounts, open one shared page. Each sees the other's initials and caret; the caret keeps its place while both type in the same paragraph. The name above the caret does not cover what you are typing on the phone, and the text does not move when a caret passes.
- [ ] 2.7 · **Coming and going:** lock the phone, and it goes from the laptop; unlock it, and it is back. Aeroplane mode: gone once the server gives up the connection.
- [ ] 2.7 · **A guest:** open an edit link in a private window. The member sees "Guest"; the guest sees "Someone" and no name anywhere.
- [ ] 2.7 · **Both themes:** the four colours are readable, on the caret's name and the initials, and a caret is easy to find on the page.
- [ ] 2.7b · **Two people:** one ticks a to-do, tags it and moves it to another notebook; the other opens its history and sees three lines with the right name. Someone who only has that page through a share sees that it was moved, but not from where or to where.
- [ ] 2.6 · **A shared notebook:** the second person in the household gets no reminder of your to-dos until they turn on their own bell (PR 4). When the share is taken away, their reminder does not arrive.
- [ ] 2.4 · **A link to someone without an account:** in the share dialog, make an edit link with a password to one notebook, copy it, send it to a phone that is not signed in. It asks for the password, shows the notebook and its pages, and lets them type; the laptop sees it live, and the phone sees the laptop's typing.
- [ ] 2.8 · **An invite:** someone new takes one with the button and sees the shared workspace.
- [ ] 2.1 · **A viewer:** invite someone as a viewer. On their phone, nothing can be changed: no editing, no new pages, no moving.
- [ ] 2.1 · **Changing a role:** make an editor a viewer while they have a page open. The page turns read-only without a reload; make them editor again and they can type, and what they typed meanwhile is not lost.
- [ ] 2.1 · **Removing:** remove the second person while they have a page open on their phone. The page says it cannot be found at once, without a reload, and the workspace leaves their switcher. Put the phone offline afterwards: the workspace's pages are no longer on it, except one with an edit that had not reached the server.
- [ ] 2.1 · **Leaving:** as the second person, leave the shared workspace from the settings. Their own workspace opens, and the owner's member list no longer has them.
- [ ] 2.1 · **Only the administrator brings in someone new:** as the second person, make a workspace and invite an address that has no account. The form says it needs the administrator.
- [ ] 2.9 · **Blocking:** block the second person while the installed app is open on their phone. It signs out by itself, signing in says that the account is blocked, and a link they made does not open. Unblock them: they are back in with everything, and the link opens again.
- [ ] 2.9b · **A real notebook:** delete a large imported notebook for good while someone else works in the same workspace: they notice nothing, except that a page of it they had open says that it is gone.
- [ ] 2.9c · **Delete a workspace** with a large imported notebook in it while the second person has a page of it open: they are told, and land in their own workspace.
- [ ] 2.9c · **The second person deletes their account** on the phone: the shared workspace is still there for you with what they wrote, and their own notes are gone. Invite them again: a new, empty account.
- [ ] 2.9c · **The installed app after deleting the account:** it shows the login page with "Your account is deleted", and with the connection off nothing of the notes is there.

## Sitting 8: things that take time

These run while you use Inkpact. Look at them now and then.

- [ ] 2.10 · **After the update everyone is still signed in,** on the phone and the laptop, and a reminder still arrives on the phone. (With the first update after the installation.)
- [ ] B.5 · After the upgrade that brings the capture (B.5b, PR 1), leave the real library alone for an afternoon and check that pages get their first version (`select count(distinct page_id) from page_versions` grows towards the number of pages), that typing stays smooth meanwhile, and that the app's log names no page as unreadable. (On a new installation: after the import.)
- [ ] 2.7 · **History:** two accounts type in one page. Wait three minutes and open its history: the version names both. Look again after a week, when the versions have been thinned: the version that stayed names both.
- [ ] 2.7 · **Show changes (PR 4):** turn it on in that version: what was typed since the version before is underlined, and what was deleted is struck through but still readable. Look at it on the phone, in both themes, and with a long page: the marks appear quickly, or the panel says the versions are too large to compare.
- [ ] 2.9b · **Every picture is still there:** after the update, a day after the first look, open some imported notes with many pictures, and an old version of one that had others: all of them show. Two months later once more. (The second look comes after the release, and does not hold it up.)
- [ ]  · **Phase 1A:** you use it daily on phone and laptop next to Joplin for two weeks, re-importing as needed, and no note is lost or broken. Then Joplin is retired.
- [ ]  · **Phase 1B:** nothing in daily use makes you miss Joplin.

## With run 2.11

- [ ] B.8 · At 2.11: switch `UNRAID_CA_SYNC` on, merge the first sync PR in the CA repository, and find Inkpact in Community Apps.
