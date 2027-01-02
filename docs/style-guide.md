# Style guide

How Inkpact looks and reads: the logo, the colours and sizes, the parts to build a screen from, and how its text is written. It is for people and for coding assistants. The [brand page](https://gotgeeks.github.io/Inkpact/brand.html) of the website shows the logo and has its files; this page has the rules.

The code has the values: the tokens are in [`web/src/style.css`](../web/src/style.css), and [`DESIGN.md`](design/inkpact_slate/DESIGN.md) says why each is what it is. This guide says which one to use when. A change to a token, a shared component or a rule changes this page in the same pull request.

## Rules at a glance

1. The name is **Inkpact**: one word, one capital.
2. The logo comes from [`mark.ts`](../web/src/brand/mark.ts): `BrandLogo` in the app, the files made from it elsewhere. Never draw it again, recolour it or decorate it.
3. Styling is Tailwind with the theme's tokens. No hex values, no one-off CSS, no inline `style`.
4. A colour works in both themes. The browser picks, so a component never asks which theme is on.
5. Look in [Building blocks](#building-blocks) before you write a new button, field or dialog.
6. Write for the phone first. Every screen works from 320 pixels wide, and what a finger presses is at least 44 pixels high.
7. Everything works with the keyboard, and the focus always shows.
8. Every text is a key in both `en.json` and `nl.json`. Dates, numbers and sizes go through `Intl`.
9. Write short, plain sentences that say what happens. No em dashes.

## Brand

### The name

| Where | Write |
| --- | --- |
| Text, titles, the app | Inkpact |
| The image, the repository's address, files and settings | `inkpact`, `INKPACT_PORT` |
| Never | InkPact, Ink Pact, INKPACT in a sentence, IP |

### The mark

The nib of a pen. Its two halves, one in each tone, meet in one point: the ink, and the pact between everyone who writes in the same page.

- **Smallest size:** 16 pixels, on its tile. Under 20 pixels, take the tile and not the mark alone.
- **Room around it:** at least half the width of the nib.
- **Do not** change its colours, tilt it, stretch it, or give it a shadow, a gradient or an outline. The lighter half stays on the right.
- **Do not** put the old page icon, a drop or an emoji in its place.

| Colour | On light | On dark | Where |
| --- | --- | --- | --- |
| `brand-ink` | `#4338ca` | `#8b84ff` | The left half, without a tile |
| `brand-pact` | `#857dff` | `#c3c0ff` | The right half, without a tile |
| The tile | `#4f46e5` | `#4f46e5` | `primary-container`, with the halves in `#ffffff` and `#b0abff` |

The two `brand-` tokens are for the logo only. For anything else that should stand out there is `primary`.

### The name beside it

Bold, with "Ink" in the colour of the text and "pact" in `primary`. In the app that is [`BrandLogo`](../web/src/components/BrandLogo.vue):

| Where | Use |
| --- | --- |
| The sidebar, the phone's home screen, a page behind a share link | `<BrandLogo />`: the mark and the name, on one line |
| Signing in, an invite, a link that ended | `<BrandLogo tile />`: larger, with the mark on its tile |
| The website's bar and footer | The tile and the name (`site/layout.mjs`) |
| Alone, such as in a list of apps | The tile, without the name |

The two tones are for the logo. In a sentence, a title or a button the name is plain text.

### In the browser's tab

There the tile also says how it goes with the notes, and only there it has other colours:

| Tile | When |
| --- | --- |
| Indigo | All is saved |
| Amber | Something is on its way: connecting, sending, uploading, importing |
| Grey | There is no connection |

- [`useFavicon`](../web/src/composables/useFavicon.ts) decides which, and the colours are in `mark.ts`. They are drawn in the app and not files, as a browser cannot fetch an icon without a connection.
- What is over within half a second is not shown, and what is shown stays long enough to see. An icon that blinks with every letter says nothing.
- Work that takes long and that people leave behind another tab counts itself with `useActivity`.
- It is an extra: whatever the icon says is on the page in words too.

### The files

`pnpm icons` makes all of them from `mark.ts`. Commit what it writes: a test fails when the drawing and the files differ.

| File | What it is | Where it shows |
| --- | --- | --- |
| `web/public/icons/logo.svg` | The tile | The browser's tab, signing in, the website, the README |
| `web/public/favicon.ico` | The tile at 16, 32 and 48 pixels | Browsers and shortcuts that want an `.ico` |
| `web/public/icons/icon-192.png`, `icon-512.png` | The tile without round corners | The installed app, notifications, Unraid |
| `web/public/icons/apple-touch-icon.png` | The same, for iPhone and iPad | The home screen |
| `web/public/icons/badge-96.png` | The mark in white | Android's status bar, which takes only the shape |
| `site/assets/social-preview.png` | The mark, the name and what it is | Beside a link to the website |

## Colour

Every colour is a token with a light and a dark value. Use the token's name as a Tailwind class: `bg-surface-panel`, `text-on-surface`, `border-border-subtle`.

| For | Use |
| --- | --- |
| The page | `surface-canvas` |
| The sidebar, a dialog, a bar | `surface-panel` |
| A menu that floats over the text | `surface-subtle` or `surface-elevated` |
| A row under the mouse | `surface-elevated` |
| The chosen row, a chip, a count, the empty part of a bar | `surface-container-high` |
| Text | `on-surface` |
| Text that matters less: labels, hints, dates | `on-surface-variant` |
| A done to-do, a button that waits to be used | `outline` |
| The one main action | `primary-container`, with `on-primary-container` on it |
| A link to somewhere else in the app, what is chosen, the focus | `primary` |
| A link in a page's text | `secondary` |
| A line that only divides | `border-subtle` |
| The lines from an open folder to what is in it | `outline` at half strength, so that they also show on a selected row |
| The edge of a button | `border-strong` |
| The edge of a field | `outline` |
| Something went wrong | `error`; as a block `error-container`, with `on-error-container` on it |
| Saved and connected, or not | `sync-active`, `sync-offline` |
| The other people on a page | `presence-cursor-1` to `4`, with `presence-text` on it |

Colour is never the only sign. An error has words, a done to-do is crossed out, and the phone's dot for saving is filled or open.

[`contrast.test.ts`](../web/src/contrast.test.ts) measures the pairs in both themes: 4.5:1 for text, 3:1 for the logo. A new colour needs both values, a row in `DESIGN.md` and a pair in that test.

## Type

`Inter` for everything and `JetBrains Mono` for code and shortcuts, if the device has them. They are not sent along, so most people see their system's font: look at a screen in that one.

| Class | Use |
| --- | --- |
| `text-headline-xl`, on a phone `text-headline-xl-mobile` | The title of a page or a screen |
| `text-headline-lg` | A large heading in a page |
| `text-headline-sm` | A part of a screen, the title of a dialog |
| `text-body-lg` | The text of a page, and what someone types in a field |
| `text-body-sm` | The text of the app around it, rows in a list |
| `text-label-md` | Buttons, labels of fields, tabs |
| `text-label-xs` | Counts, small headings above a list |

A class sets the size, the line height and the weight together. Do not add another size or weight to it.

## Layout

| What | Value |
| --- | --- |
| Phone or wide | One border: `md:`, 768 pixels. Below it the menu fills the screen; from it on the sidebar is there |
| The narrowest phones | `min-[360px]:` gives a bar back its padding. Under 360 pixels the buttons go to the edges |
| Finger or mouse | `pointer-coarse:`, apart from the width: a tablet is wide and has no mouse |
| Distance | `space-xs` 4, `space-sm` 8, `space-md` 12, `space-lg` 16, `space-xl` 24 pixels |
| Around a page | `p-margin`, from `md:` on `p-margin-desktop` |
| Corners | `rounded` for buttons, fields and rows. A box around them: `rounded-md`. A dialog: `rounded-lg`. A chip: `rounded-full` |
| Height of a button or field | `min-h-11` (44 pixels), from `md:` on `md:min-h-9` (36) |
| What floats | A `border-subtle` edge and `shadow-lg` |

What lies on top of what:

| Class | For |
| --- | --- |
| `z-10` | Inside a page or a list |
| `z-20` | The list under the search field |
| `z-30` | The bar at the bottom of a narrow screen |
| `z-40` | The bars of the editor |
| `z-50` | Dialogs and menus |
| `z-60` | A menu inside a dialog |

Write `start`, `end`, `ps-` and `me-`, not left and right.

## Building blocks

| You need | Use |
| --- | --- |
| A button | [`AppButton`](../web/src/components/AppButton.vue): `primary` for the one main action, `outline` for others, `text` for a quiet one, `contained` inside a coloured notice |
| The button that sends a form | [`SubmitButton`](../web/src/components/SubmitButton.vue), with `busy` while it works |
| A quiet button under a page's title | [`DetailButton`](../web/src/components/DetailButton.vue) |
| A field with its label, hint and error | [`TextField`](../web/src/components/TextField.vue) |
| An icon | [`AppIcon`](../web/src/components/AppIcon.vue) |
| The icon of a page or a folder | [`PageIcon`](../web/src/components/PageIcon.vue) |
| The logo | [`BrandLogo`](../web/src/components/BrandLogo.vue) |
| A screen for someone who is not signed in | [`AuthLayout`](../web/src/components/AuthLayout.vue) |
| A message across the top of a screen | [`AppNotice`](../web/src/components/AppNotice.vue), `info` or `error` |
| A message about what just happened | The notifications store, shown by [`NoticeToaster`](../web/src/layout/NoticeToaster.vue) |
| A dialog | [`AppDialog`](../web/src/components/AppDialog.vue), see [Dialogs](#dialogs) |
| A question before something happens | [`ConfirmDialog`](../web/src/components/ConfirmDialog.vue), as in [`TrashPageDialog`](../web/src/tree/TrashPageDialog.vue) |
| Choosing in a dialog, by typing or from a list | [`SearchList`](../web/src/components/SearchList.vue), as in [`PageTagsDialog`](../web/src/tags/PageTagsDialog.vue) |
| A menu, a choice from a list | Reka UI's `DropdownMenu` with [`AppMenu`](../web/src/components/AppMenu.vue), as in [`UserMenu`](../web/src/layout/UserMenu.vue). A list that opens under a field is no menu, and looks like one: `menuFrame`, `menuLink` and the arrow |
| A screen in parts | [`PartTabs`](../web/src/components/PartTabs.vue): each part has an address of its own |
| How far something is | [`ProgressBar`](../web/src/components/ProgressBar.vue) |
| A list to walk through with the arrow keys | The [`v-row-keys`](../web/src/components/rowKeys.ts) directive |
| A button that is off while it works | The [`v-keep-focus`](../web/src/components/keepFocus.ts) directive gives it the focus back |
| A box to tick a to-do | [`TodoCheckbox`](../web/src/todos/TodoCheckbox.vue) |
| Size of a file, how long ago | [`formatFileSize`](../web/src/fileSize.ts), [`formatAgo`](../web/src/relativeTime.ts) |

A part that a second screen needs moves to `web/src/components`, with a comment that says what it is for, and gets a row here.

## Dialogs

Every dialog is an [`AppDialog`](../web/src/components/AppDialog.vue), on a phone and on a wide screen. It has the title at the top, what goes in it below that, and the buttons at the bottom right. What is in it scrolls when it does not fit, and it stays above a phone's keyboard.

- **Ask in a dialog, not in the page.** A field that opens between other things pushes them aside, and on a phone that is right where the finger goes.
- **The buttons, in this order:** another thing to do here (**Remove icon**), the one that closes it, and what the dialog is for (**Save**). The frame has the one that closes it: **Cancel** while something is still to be confirmed, **Close** when every change is done at once.
- **Nothing moves while it is open.** A list that gets shorter while you type keeps its height, and a month always has six weeks.
- **Width:** `small`, unless what is in it needs more.

One thing fills the screen and is not an `AppDialog`: the history of a page.

## On a narrow screen

- **The list of pages is the home screen,** and not a menu over something else. A page takes its place.
- **The bar at the bottom is on every screen,** with the places people go to all day. Anything else goes at the end of the list or in the account menu. What floats at the bottom stays above it (`bottom-17`).
- **The bar makes room for what is read.** It slides away on the way down, and comes back on the way up, at the end, on the next screen and for the Tab key. It lies over the page, which has room for it at its end, so nothing moves with it. In the list of pages it stays: people go somewhere from there.
- **The search is at the same place on every screen:** a magnifying glass at the end of the top bar. In the list its field takes that whole bar, and the arrow before it gives the bar back.
- **A screen that the bar does not go to has a back arrow,** which does the same as the phone's own back gesture.
- **Coming back changes nothing:** the list has its place, its open folders and its search. The page that was left lights up where it stands (`animate-landed`), and the list does not scroll to it.
- **What is beside each other is a shortcut:** the pages opened last are one row that can be swiped, so that the list itself starts high on the screen.

## Icons

- Drawn in `AppIcon.vue`: lines of 2 on a grid of 24, round ends, in the colour of the text beside them. A new one is a path there. No icon font and no package.
- `size-4` beside text, `size-5` on a button with only an icon, `size-6` in the phone's bars.
- An icon is decoration, and a screen reader skips it. A button with only an icon gets an `aria-label`.
- An emoji is something people choose for their own pages. The app itself uses none.

## Motion

- Little and short. Most things just appear.
- Anything that moves across the screen goes behind `motion-safe:`.
- Nothing fades in with text on it: half-visible text fails the contrast.

## Writing

### In the app

- Say what happens, and what to do if it goes wrong: "Signing in did not work. Try again."
- Short sentences, one thing each. Write "you", and in Dutch "je".
- Sentence case, for titles and buttons too: "Delete for good", not "Delete For Good".
- A button says what it does: "Move to trash", not "OK".
- Use the word that is there already: page, folder, workspace, tag, to-do, trash. Someone "signs in", and deletes something "for good".
- No exclamation marks, no jokes when something is wrong, and nobody gets the blame.
- No em dashes: a colon, a comma, brackets or a new sentence.
- No words from the inside, such as sync hub, CRDT, snapshot or 403.

### In both languages

- A new text goes into [`en.json`](../web/src/locales/en.json) and [`nl.json`](../web/src/locales/nl.json), and lint fails when one is missing. The server sends a code, and the client has the words for it.
- Give Dutch room: its words are longer. A label wraps or ends in "…", and never pushes a button off the screen.
- Numbers go through `n()`, and dates, lists and sizes through `Intl`, in the language of the app.
- Names stay as they are: Inkpact, Joplin, Markdown.

### In the guides

- Write for someone who sees Inkpact for the first time: what to do, and what they then see. [How to write one](../.github/CONTRIBUTING.md#guides-screenshots-and-the-website) has the details.
- Something is explained in one guide, and the others link to it. The [README](../README.md) is the front page: one line for each feature.
- British spelling ("colour", "licence"), except for what the app calls it ("Favorites").

## For everyone

The [accessibility statement](../.github/ACCESSIBILITY.md) says what people can count on. For a new screen that means:

- **Keyboard:** every control can be reached, in an order that makes sense. The focus is `focus-visible:outline-2` with `outline-primary`, and never goes away with `outline-none`.
- **Where the focus goes:** into a dialog and back to where it was, and to the next row when the one that had it is gone.
- **Names:** every field has a label. A button that is on many rows says which one it is for: "Delete now: Packing list".
- **Said aloud:** what changes without a click is in a `role="status"`, and what goes wrong in a `role="alert"`.
- **Real elements:** a `<button>`, a link with an address, a `<label>`.
- **Dragging** always has another way, with the keyboard or from a menu.

[`a11y.spec.ts`](../web/e2e/a11y.spec.ts) opens every screen on a computer, two phones and one of 320 pixels wide. It fails on what axe finds, on scrolling sideways and on a control that is too small for a finger. Add a new screen to it, and walk through it with the Tab key yourself: a test does not notice everything.

## Changing the design

- **A colour or a size:** the token in `style.css`, for both themes, its row in `DESIGN.md`, and here if people have to choose between it and another.
- **The logo:** `mark.ts`, then `pnpm icons`. Look at the tab of your browser: 16 pixels is where it goes wrong first.
- **Something people see:** take its pictures again with `pnpm screenshots <name>` ([how](screenshots/README.md#taking-new-ones)).
- The pictures in `docs/design/` are where Inkpact started. They show things that it does not have; this guide and the app come first.
