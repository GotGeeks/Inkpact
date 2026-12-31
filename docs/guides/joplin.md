# Moving from Joplin

Inkpact reads an export of Joplin, with its notebooks, notes, pictures, files, tags, to-dos and dates. You can go on using both for a while, and import again.

## 1. Export from Joplin

In Joplin on your computer, choose File → Export all → JEX - Joplin Export File. You get one `.jex` file.

If you use encryption in Joplin, wait until it has decrypted everything. A note that is still encrypted in the file is skipped.

## 2. Import into Inkpact

1. Open the account menu (your name, at the bottom of the sidebar) and go to **Settings → Workspace → Import from Joplin**.
2. Choose the `.jex` file.
3. Wait. You can leave the page: the import goes on, and the same address shows how it went.

![The import page, with the steps in Joplin and the button for choosing the file](../screenshots/desktop-import.webp)

Everything goes into the workspace that is open. To keep it apart, [make a workspace](sharing.md#a-workspace-together) for it first.

## 3. Read the report

At the end you see how many notebooks, notes and files came over. **What to look at** lists every note that is not exactly as it was, with the reason, such as a formula that became plain text.

![The report of an import, with the number of notebooks, notes, to-dos, tags, images and files](../screenshots/desktop-import-report.webp)

## What becomes what

| In Joplin | In Inkpact |
| --- | --- |
| Notebook | A [folder](pages.md), with its notes and notebooks in it |
| Note | A page |
| To-do, with its due date and whether it is done | A [to-do](todos.md). You get a reminder at a due date that is still to come |
| Tag | A tag |
| Picture, file | The same, in the page |
| Link to another note | A link to that page |
| Icon of a notebook | The icon, when it is an emoji |
| Formula, footnote, highlighted or raised text | Plain text |
| Mermaid diagram | A code block |
| Older versions of a note | Not imported: Joplin does not export them |

## Import again

While you use both, export from Joplin again now and then and import the new file. Nothing comes in twice.

- **Changed in Joplin only:** brought up to date in Inkpact.
- **Changed in Inkpact only:** left as it is.
- **Changed in both:** your text in Inkpact stays. The version of Joplin becomes a page beside it, with "(Joplin)" after its title.
- **In the trash in Joplin:** goes to the trash in Inkpact too, unless you changed it here.
- **Deleted for good in Inkpact:** stays away. Tick **Also bring back notes that were deleted here** to get them back.

A note that is missing from the file is never deleted in Inkpact, so you can also export and import a single notebook.

## Before you stop using Joplin

1. Compare the numbers in the report with what you have in Joplin.
2. Open some notes with pictures and tables, and search for a word you know.
3. Keep the last `.jex` file somewhere safe.
4. Check that [the backup](backup.md) of your server works.

## When it does not work

| What you see | What to do |
| --- | --- |
| The file is too large | The limit is 2 GB. Whoever runs the server raises it with `Import__MaxFileSize`. Or export one notebook at a time |
| The upload stops halfway | A proxy in front of Inkpact cuts it off: see [HTTPS](https.md) |
| The import stopped | Choose the same file again. It goes on where it was |
| A very long note became a file | It is too long to edit as a page. You can download it, and search finds it |
