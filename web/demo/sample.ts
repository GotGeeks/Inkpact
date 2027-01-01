import { Buffer } from 'node:buffer'
import { createHash } from 'node:crypto'
import { readFileSync } from 'node:fs'
import { resolve } from 'node:path'
import { tar } from './tar.ts'

/**
 * The notes in the screenshots and in the demo (seed.ts): a household's notebooks, made up. They go in the way a person's own notes would, as an
 * export of Joplin (a JEX file), so one import makes the pages, tags, to-dos, files and links between them. Nothing in
 * them is about a real person: the addresses end in example.com.
 */

export const PASSWORD = 'a long passphrase for the pictures'

export const OWNER = { name: 'Noor Visser', email: 'noor@example.com', password: PASSWORD } as const
export const EDITOR = { name: 'Sam de Wit', email: 'sam@example.com', password: PASSWORD } as const
/** Has an account, and only the page that is shared with them. */
export const FRIEND = {
  name: 'Mila Bakker',
  email: 'mila@example.com',
  password: PASSWORD,
} as const

export const WORKSPACE = 'Home'

interface Note {
  title: string
  /** Set through the API after the import: a note has no icon in Joplin. */
  icon?: string
  body: string
  tags?: string[]
  /** A to-do, due at `due` (none when left out), ticked when `done`. */
  todo?: { due?: Date; done?: boolean }
}

export interface Notebook {
  title: string
  icon: string
  notes: Note[]
}

/** A day from now, at an hour of that day, in the time zone the pictures are taken in (see the config). */
function at(days: number, hour: number, minute = 0): Date {
  const time = new Date()
  time.setDate(time.getDate() + days)
  time.setHours(hour, minute, 0, 0)
  return time
}

export const TRIP = 'Norway by train'
export const PACKING = 'Packing list'
/** The page with a link for guests: one that no other shot opens, as a guest shows up beside the others on a page. */
export const RECIPE = 'Sourdough bread'

export const NOTEBOOKS: Notebook[] = [
  {
    title: 'Trips',
    icon: '🧭',
    notes: [
      {
        title: TRIP,
        icon: '🚆',
        tags: ['travel', 'summer'],
        body: `Two weeks in June, from Oslo over the mountains to Bergen, and on along the fjords. What to take is in the [${PACKING}](note:${PACKING}).

![The fjord below Flåm](file:fjord.png)

## The route

| Day | From | To | By |
| --- | --- | --- | --- |
| 1 | Home | Oslo | Night train |
| 3 | Oslo | Myrdal | Bergen Line |
| 4 | Myrdal | Flåm | Flåm Railway |
| 6 | Flåm | Bergen | Ferry |

## Before we leave

- [x] Book the cabin in Flåm
- [x] Ask Mila to water the plants
- [ ] Reserve seats on the Bergen Line
- [ ] Download the maps for offline

> Sit on the left side of the train from Myrdal: that is where the waterfall is.`,
      },
      {
        title: PACKING,
        icon: '🎒',
        tags: ['travel'],
        body: `For two weeks, with one bag each.

## Clothes

- [x] Rain jackets
- [x] Walking boots
- [ ] Warm jumpers

## In the day bag

- [ ] Water bottles
- [ ] Binoculars
- [ ] Power bank

Back to [${TRIP}](note:${TRIP}).`,
      },
      {
        title: 'Weekend in Ghent',
        icon: '🚲',
        tags: ['travel'],
        body: `The bikes can go on the train outside rush hour. Coffee first, then along the Leie to Sint-Martens-Latem.`,
      },
      {
        title: 'Book the night train',
        tags: ['travel'],
        todo: { due: at(3, 12) },
        body: `Tickets open three months ahead. A cabin for two, see [${TRIP}](note:${TRIP}).`,
      },
    ],
  },
  {
    title: 'House',
    icon: '🏡',
    notes: [
      {
        title: 'Kitchen',
        icon: '🔨',
        tags: ['renovation'],
        body: `The plan: new worktop, keep the cabinets, move the sockets.

| What | Who | Cost |
| --- | --- | --- |
| Worktop, oak | Carpenter | € 640 |
| Three sockets | Electrician | € 210 |
| Paint | Ourselves | € 85 |

1. Empty the cabinets
2. Take out the old worktop
3. Sockets, then the new worktop
4. Paint`,
      },
      {
        title: 'Boiler',
        icon: '🔥',
        tags: ['manuals'],
        body: `Serviced every year in October. Pressure between 1.5 and 2 bar; the tap to fill it is under the sink.

[boiler-manual.pdf](file:boiler-manual.pdf)`,
      },
      {
        title: 'Paint colours',
        icon: '🎨',
        tags: ['renovation'],
        body: `Living room: chalk white. Hall: sage green. Doors: the same white, in satin.`,
      },
      {
        title: 'Pay the water bill',
        todo: { due: at(-2, 17) },
        body: `The invoice came by post.`,
      },
      {
        title: 'Put the bins out',
        todo: { due: at(0, 23) },
        body: `Paper this week.`,
      },
      {
        title: 'Call the electrician',
        tags: ['renovation'],
        todo: { due: at(6, 10) },
        body: `About the three sockets, see [Kitchen](note:Kitchen).`,
      },
      {
        title: 'Clean the gutters',
        todo: {},
        body: `Before the leaves come down again.`,
      },
      {
        title: 'Renew the home insurance',
        todo: { due: at(-6, 12), done: true },
        body: `Done online.`,
      },
    ],
  },
  {
    title: 'Recipes',
    icon: '🍲',
    notes: [
      {
        title: RECIPE,
        icon: '🍞',
        tags: ['baking'],
        body: `500 g flour, 350 g water, 100 g starter, 10 g salt.

1. Mix, and rest for an hour
2. Fold four times, half an hour apart
3. A night in the fridge
4. 45 minutes at 240 °C, the first half with the lid on`,
      },
      {
        title: 'Thai green curry',
        icon: '🍛',
        tags: ['weeknight'],
        body: `Fry the paste in a little coconut cream first. Aubergine and beans go in before the rest.`,
      },
      {
        title: 'Apple pie',
        icon: '🥧',
        tags: ['baking'],
        body: `Grandmother's, with cinnamon and raisins. Bake it on the lowest shelf.`,
      },
    ],
  },
  {
    title: 'Garden',
    icon: '🌱',
    notes: [
      {
        title: 'What to sow when',
        icon: '📅',
        body: `| Month | Inside | Outside |
| --- | --- | --- |
| March | Tomatoes, peppers | Broad beans |
| April | Courgettes | Carrots, spinach |
| May | | Beans, sweetcorn |`,
      },
      {
        title: 'Compost',
        icon: '🍂',
        body: `Green and brown in turns. Turn it every month, and keep it as damp as a wrung-out cloth.`,
      },
    ],
  },
]

export const WELCOME_PAGE = 'What to try'

/** Only in the demo, above the other notebooks: where someone who opens it begins. */
export const WELCOME: Notebook = {
  title: 'Welcome',
  icon: '👋',
  notes: [
    {
      title: WELCOME_PAGE,
      icon: '✨',
      body: `This is a demo of Inkpact, with the notes of a household that does not exist. Change whatever you like: all of it is gone when the demo stops.

## On your own

- [ ] Tick this box
- [ ] Type a slash on an empty line, and pick a block
- [ ] Drag a block to another place by the handle beside it
- [ ] Search for “train”
- [ ] Open To-dos in the sidebar, and see what is due
- [ ] Put a page in the trash, and take it out again

## With two

Sign in as Sam in a private window or in another browser, and put the two windows side by side.

- [ ] Write in this page together
- [ ] See where the other one is in the text

## With the rest of the world

- [ ] Share [${RECIPE}](note:${RECIPE}) with a link, and open it where you are not signed in
- [ ] Import your own notes from Joplin

Or have a look at the trip first: [${TRIP}](note:${TRIP}).`,
    },
  ],
}

/** The titles of the pages that get an icon after the import, with the icon. */
export const noteIcons = (notebooks: Notebook[] = NOTEBOOKS) =>
  notebooks
    .flatMap((notebook) => notebook.notes)
    .filter((note): note is Note & { icon: string } => note.icon !== undefined)

/** The pictures and documents that the notes name (`file:<name>`). The photo is a drawing, so that nobody's photo is needed. */
const FILES: Record<string, Buffer> = {
  // Made from fjord.svg by `pnpm icons`.
  'fjord.png': readFileSync(resolve(import.meta.dirname, 'fjord.png')),
  'boiler-manual.pdf': Buffer.from('%PDF-1.4\n% the manual of a boiler that does not exist\n'),
}

/** The sample as Joplin would export it. */
export function sampleJex(notebooks: Notebook[] = NOTEBOOKS): Buffer {
  const id = (name: string) =>
    createHash('sha256').update(`sample:${name}`).digest('hex').slice(0, 32)
  const entries: { name: string; data: Buffer }[] = []
  const item = (name: string, title: string, body: string, type: number, fields: object) => {
    const lines = Object.entries({ id: id(name), ...fields, type_: type }).map(
      ([key, value]) => `${key}: ${String(value)}`,
    )
    const text = [title, ...(body ? [body] : []), lines.join('\n')].join('\n\n')
    entries.push({ name: `${id(name)}.md`, data: Buffer.from(text, 'utf8') })
  }

  // Made some weeks ago and changed since, each a little after the one before it.
  let made = Date.now() - 40 * 86_400_000
  const tags = new Set<string>()
  for (const notebook of notebooks) {
    item(`notebook:${notebook.title}`, notebook.title, '', 2, {
      parent_id: '',
      icon: JSON.stringify({ emoji: notebook.icon, name: '', type: 1 }),
    })
    for (const note of notebook.notes) {
      made += 86_400_000
      const body = note.body
        .replace(/\(note:([^)]+)\)/g, (_, title: string) => `(:/${id(`note:${title}`)})`)
        .replace(/\(file:([^)]+)\)/g, (_, name: string) => `(:/${id(`file:${name}`)})`)
      item(`note:${note.title}`, note.title, body, 1, {
        parent_id: id(`notebook:${notebook.title}`),
        user_created_time: new Date(made).toISOString(),
        user_updated_time: new Date(made + 7_200_000).toISOString(),
        is_conflict: 0,
        is_todo: note.todo ? 1 : 0,
        todo_due: note.todo?.due?.getTime() ?? 0,
        todo_completed: note.todo?.done ? made + 7_200_000 : 0,
        markup_language: 1,
        encryption_applied: 0,
        deleted_time: 0,
      })
      for (const tag of note.tags ?? []) {
        tags.add(tag)
        item(`${note.title}:${tag}`, '', '', 6, {
          note_id: id(`note:${note.title}`),
          tag_id: id(`tag:${tag}`),
        })
      }
    }
  }
  for (const tag of tags) item(`tag:${tag}`, tag, '', 5, {})
  for (const [name, data] of Object.entries(FILES)) {
    const extension = name.slice(name.lastIndexOf('.') + 1)
    item(`file:${name}`, name, '', 4, {
      mime: extension === 'pdf' ? 'application/pdf' : `image/${extension}`,
      filename: '',
      file_extension: extension,
      size: data.length,
    })
    entries.push({ name: `resources/${id(`file:${name}`)}.${extension}`, data })
  }
  return tar(entries)
}
