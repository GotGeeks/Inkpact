# Writing a page

Everything you can put in a page, and the quick ways to do it.

## The menu behind the slash

Type `/` at the start of a line or after a space. A menu opens with all blocks. Type on to find one: `/table`, `/check`, `/h2`. Choose with the arrow keys and Enter, or tap one.

The menu only opens for the person who types the `/`. Closed it with Escape? Type a new `/` to open it again.

![The slash menu under a line of text](../screenshots/desktop-slash-menu.webp)

| Block                      | For                                                                             |
| -------------------------- | ------------------------------------------------------------------------------- |
| Text, Heading 1, 2 and 3   | Paragraphs, and titles above them                                               |
| Bullet list, Numbered list | Lists. Press Tab to put a line one level deeper, and Shift+Tab to bring it back |
| Checklist                  | Lines that you can tick                                                         |
| Quote, Code block, Divider | A passage set apart, code in a fixed width, a line across                       |
| Table                      | Rows and columns                                                                |
| Image, File                | Something from your device                                                      |
| Link to page               | A link to another page                                                          |

## Markdown

If you know Markdown, just type it. Inkpact turns it into the real thing as you go:

| Type                                 | You get                    |
| ------------------------------------ | -------------------------- |
| `# `, `## `, `### `                  | A heading                  |
| `- `                                 | A bullet list              |
| `1. `                                | A numbered list            |
| `[ ] `                               | A checklist                |
| `> `                                 | A quote                    |
| ` ``` `                              | A code block               |
| `---`                                | A divider                  |
| `**bold**`, `*italic*`, `` `code` `` | **bold**, _italic_, `code` |

Text that you paste from a website or another program keeps its headings, lists, links and tables.

## Moving and changing blocks

Point at a paragraph with the mouse. A handle appears in front of it: drag it to move the block, or click it for the menu.

![The menu of a block: turn into, duplicate, move up, move down and delete](../screenshots/desktop-block-menu.webp)

**Turn into** makes a list of a paragraph, for example, or a heading of a line. Alt+↑ and Alt+↓ move the block you are typing in.

## On a phone

A bar above the keyboard has the buttons you need most: undo, headings, bold, italic, lists, pictures and links. The last one opens the same menu as `/`.

<img src="../screenshots/phone-slash-menu.webp" alt="Writing on a phone, with the slash menu open and the bar with buttons at the bottom" width="260">

## Pictures and files

Choose Image or File in the menu, paste a picture, or drop files from your computer onto the page. A picture shows in the text. Any other file becomes a line with its name and size, and opens when you choose it.

One file can be up to 50 MB, unless whoever runs the server chose another limit.

## Links

- **To another page:** type `[[` and a few letters of its title.
- **On a word:** select it and press Ctrl+K (⌘K on a Mac). Find a page, or type a web address.
- **An address that you paste** becomes a link by itself.

![Finding a page to link to, after selecting a word](../screenshots/desktop-link-picker.webp)

A link keeps working when that page gets another title or moves elsewhere. Its text stays as it was. When the page is in the trash, the link is struck through.

## Tables

Click in a table for the buttons to add and delete rows and columns. Tab goes to the next cell, and in the last cell it adds a row.

## Undo

Ctrl+Z takes back your own last change, never what someone else typed. To go back further, or to see what changed, open the [version history](history.md).

## Is it saved?

Always, without a button. The label at the top right says where your text is:

| Label                                           | What it means                                                                                         |
| ----------------------------------------------- | ----------------------------------------------------------------------------------------------------- |
| Live · saved on this device                     | The server has everything, and so does this device                                                    |
| Sending changes…                                | Your last words are on their way                                                                      |
| Offline · saved on this device · not yet synced | There is no connection. Your text is safe on this device and goes to the server later                 |
| Not saved on this device                        | The browser cannot keep a copy, for example in a private window. Keep the tab open until it says Live |
