# Screenshots

Inkpact in pictures, on a computer and on a phone. The notes in them are made up.

## Pages

![A page about a trip, with tags, a photo and a table, and the page list beside it](desktop-page.webp)

<img src="phone-page.webp" alt="The same page on a phone, with its buttons in the bar at the top" width="260"> <img src="phone-sidebar.webp" alt="The home screen on a phone: the button for the search, the pages opened last, favorites and folders, and a bar with pages, to-dos, a new page, tags and the account" width="260">

![Two people in one page: the other one's cursor has their name on it](desktop-together.webp)

## Writing

![The slash menu, with text, headings and lists](desktop-slash-menu.webp)

![The menu of a block: turn into, duplicate, move and delete](desktop-block-menu.webp)

![Finding a page to link to from a word in the text](desktop-link-picker.webp)

![Choosing an emoji as the icon of a page](desktop-icon.webp)

<img src="phone-slash-menu.webp" alt="Writing on a phone, with the slash menu and the bar with buttons" width="260">

## Finding things

![Searching for “train” in the sidebar: the pages with it in their title, and below them the ones with it in their text](desktop-search.webp)

![The commands in the sidebar, in the place of the list of pages](desktop-commands.webp)

![All tags, each with the number of pages that have it](desktop-tags.webp)

<img src="phone-search.webp" alt="The same search on a phone" width="260">

## To-dos

![The overview of to-dos: overdue, today, upcoming and without a date](desktop-todos.webp)

![A to-do with a due date, and the button for a reminder](desktop-todo-page.webp)

<img src="phone-todos.webp" alt="The overview of to-dos on a phone" width="260">

## Going back

![The history of a page, with what was added marked](desktop-history.webp)

![The trash, with buttons to restore a page or delete it for good](desktop-trash.webp)

<img src="phone-history.webp" alt="A version of a page on a phone, with its changes marked" width="260"> <img src="phone-offline.webp" alt="A page on a phone without a connection, saved on the device" width="260">

## Sharing

![Sharing a page with someone, or with a link](desktop-share.webp)

![The members of a workspace, and the form for inviting someone](desktop-invite.webp)

<img src="phone-share.webp" alt="Sharing a page on a phone" width="260"> <img src="phone-share-guest.webp" alt="A shared page as someone without an account sees it" width="260"> <img src="phone-invite-open.webp" alt="What someone sees who opens an invite" width="260">

## Moving in

![The page for importing from Joplin, with the steps to take there](desktop-import.webp)

![The report of an import, with the number of notes, tags and files](desktop-import-report.webp)

<img src="phone-import-report.webp" alt="The report of an import on a phone" width="260">

## Your account

![The page for the first account on a new server](desktop-setup.webp)

![Signing in with an address and a password](desktop-login.webp)

![The settings of an account: name, address and password](desktop-account.webp)

<img src="phone-login.webp" alt="Signing in on a phone" width="260">

## Running a server

![The people on a server, and what the administrator can do for them](desktop-admin-people.webp)

![The size of the database, the files and the backups, and of each person](desktop-admin-storage.webp)

![The backups on the server, with a button to make one now](desktop-admin-backups.webp)

![The security log: who signed in, invited or shared](desktop-admin-log.webp)

## Taking new ones

A script takes every picture, so nobody has to remember what was on the screen. It starts a server of its own with an empty database, fills it with the sample notes, and brings the app into the state that each picture shows.

### When

After a change that shows in one of them. The pictures are part of the same pull request, so the guides and the app always fit together.

### How

You need what the end-to-end tests need: PostgreSQL for development, and once Playwright's browser. From the root of the repository:

```bash
docker compose -f deploy/docker-compose.dev.yml up -d --wait
pnpm --filter web e2e:install   # once
pnpm screenshots                # all of them, about two minutes
pnpm screenshots page todos     # or only these
```

The pictures go into this folder. Look at each one before you commit it: a script does not see that a menu covers half of the text. `git restore docs/screenshots/<file>` puts back the ones that only differ in a date or a time.

### Adding one

1. Add a line to [`shots.ts`](../../web/screenshots/shots.ts): its name, for which devices, and whether it is taken in the light theme too.
2. Under the same name in [`steps.ts`](../../web/screenshots/steps.ts), say what to open and click, and what has to be visible.
3. Need something in the notes for it? Add that to [`sample.ts`](../../web/demo/sample.ts). Everything in there is made up, with addresses at example.com. Never use notes of a real person.
4. Run `pnpm screenshots <name>`, and put the picture on this page and in the guide it belongs to, with a description of what it shows.

`pnpm docs:check` fails on a picture that is missing, is left over, has no description or is not on this page.

### When a run goes wrong

A step finds a control by its name or test id, like the end-to-end tests. When that is gone, the run stops and says which one. Playwright leaves a picture of that moment in `web/test-results/`.

To follow along in a browser, run this in `web/`:

```bash
pnpm exec playwright test --config playwright.screenshots.config.ts --headed --workers 1
```
