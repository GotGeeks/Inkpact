import { Buffer } from 'node:buffer'
import { createHash } from 'node:crypto'
import { tar } from '../e2e/jex'

/**
 * The notes in the screenshots: a household's notebooks, made up. They go in the way a person's own notes would, as an
 * export of Joplin (a JEX file), so one import makes the pages, tags, to-dos, files and links between them. Nothing in
 * them is about a real person: the addresses end in example.com.
 */

/** In the picture of the setup page. The server makes one of its own; this has the same form. */
export const SETUP_CODE = 'H7KQ2MXR'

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

interface Notebook {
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

/** The titles of the pages that get an icon after the import, with the icon. */
export const NOTE_ICONS = NOTEBOOKS.flatMap((notebook) => notebook.notes).filter(
  (note): note is Note & { icon: string } => note.icon !== undefined,
)

/** The sample as Joplin would export it. `files` are the pictures and documents the notes name (`file:<name>`). */
export function sampleJex(files: Record<string, Buffer>): Buffer {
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
  for (const notebook of NOTEBOOKS) {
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
  for (const [name, data] of Object.entries(files)) {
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

/** The photo of the trip: a drawing, so that nobody's photo is needed. The seed takes a picture of it in the browser. */
export const FJORD_SVG = `<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 1200 520" width="1200" height="520">
  <defs>
    <linearGradient id="sky" x1="0" y1="0" x2="0" y2="1">
      <stop offset="0" stop-color="#f7b267"/><stop offset=".45" stop-color="#f4845f"/><stop offset="1" stop-color="#f7cdb0"/>
    </linearGradient>
    <linearGradient id="water" x1="0" y1="0" x2="0" y2="1">
      <stop offset="0" stop-color="#e8987a"/><stop offset=".35" stop-color="#5b7c99"/><stop offset="1" stop-color="#24425c"/>
    </linearGradient>
  </defs>
  <rect width="1200" height="520" fill="url(#sky)"/>
  <circle cx="610" cy="205" r="46" fill="#ffe8c2"/>
  <path d="M0 250 130 150 240 215 380 120 520 240 640 190 780 250 900 130 1040 215 1200 110V360H0Z" fill="#c98b86"/>
  <path d="M0 210 110 120 260 250 360 200 500 330H0ZM1200 160 1060 90 930 230 840 205 700 330H1200Z" fill="#7d6b86"/>
  <path d="M0 150 90 70 210 210 330 330H0ZM1200 90 1120 40 1000 190 850 330H1200Z" fill="#43506d"/>
  <path d="m90 70 36 42-24-6-18 14-22-22ZM1120 40l-34 42 22-8 20 16 20-22Z" fill="#f6e9e4"/>
  <rect y="326" width="1200" height="194" fill="url(#water)"/>
  <path d="M560 326h100l60 194H500Z" fill="#ffd9ac" opacity=".28"/>
  <path d="M0 326h330l60 14H0ZM1200 326H850l-50 14h400Z" fill="#2c3a54"/>
  <path d="M0 452c160-40 300-30 420 24 60 26 90 34 130 44H0Z" fill="#1c2b34"/>
  <path d="M60 470 100 380 140 470ZM130 478 176 366 222 478ZM214 486 250 402 286 486Z" fill="#16232b"/>
  <g transform="translate(300 430)"><path d="M0 26 34 0 68 26V60H0Z" fill="#a4372c"/><path d="M-6 28 34-4 74 28 66 32 34 6 2 32Z" fill="#2a1a18"/><path d="M14 34h14v14H14ZM42 34h14v26H42Z" fill="#ffdf9e"/></g>
  <path d="M690 392h74l-10 18h-54Z" fill="#f6f1ea"/><path d="M712 378h28v14h-28Z" fill="#d9553f"/>
</svg>`

export const MANUAL_PDF = Buffer.from('%PDF-1.4\n% the manual of a boiler that does not exist\n')
