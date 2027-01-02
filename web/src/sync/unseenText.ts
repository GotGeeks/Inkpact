import * as Y from 'yjs'
import { FIELD } from '../editor/firstParagraph'

/**
 * Keeps text that somebody typed into a block while somebody else, who had not seen it yet, changed that block.
 *
 * Yjs cannot turn a paragraph into a heading, or move it into a list: the editor's binding deletes the block and makes a new
 * one with the text it knows. What others typed into the old block meanwhile goes with it, without a word. But a delete set
 * lists what its maker had: what disappears with a block and is not on that list is what they never saw. That is put back, at
 * the same place in the new block when there is one with the same text, and otherwise as a block of its own after it.
 *
 * One device does it, so that nothing comes back twice:
 * - In an update from somebody else, the device that typed the text (`applyAndPutBack`).
 * - In a Sync, the device whose own changes, made without a connection, deleted the block (`putBackAfterSync`). What it then
 *   sends lists the text as deleted, so for the one who typed it there is nothing left to put back.
 *
 * Text typed without a connection into a block that is gone by the time it arrives is not handled here: that is kept in a
 * copy of the page (`onEditsLost` in the sync client).
 */

/** The origin of the changes that put text back. They are this device's own, and are sent as such; undo leaves them alone. */
export const putBackOrigin = Symbol('text put back')

type DeleteSet = ReturnType<typeof Y.createDeleteSet>
type Type = Y.AbstractType<Y.YEvent<Y.Text>>
/** Clocks of one client: from `start` up to, and not including, `end`. */
type Range = readonly [start: number, end: number]

/** The blocks that can stand on their own in a page. Of anything else (a list item, a cell) the blocks inside are kept. */
export const BLOCKS = new Set([
  'paragraph',
  'heading',
  'blockquote',
  'codeBlock',
  'bulletList',
  'orderedList',
  'taskList',
  'table',
  'horizontalRule',
  'image',
])
/** What stands in a line of text. */
export const INLINE = new Set(['hardBreak', 'attachment'])
/** What is worth keeping without any text in it. */
const WITHOUT_TEXT = new Set(['image', 'attachment', 'horizontalRule'])
/** What people type to change a block, which goes as the block changes: "# ", "- ", "1. ", "[ ] ", "> ", or "/" and a query. */
const TRIGGER = /^(\s*(#{1,6}|[-+*>]|\d+\.|\[[ x]?\]|```\w*)\s?|\/\S*)$/

/** The item that holds this one: the block of a text, the list of a list item. Null at the top of the page. */
const holder = (item: Y.Item): Y.Item | null => (item.parent as Type)._item

/** The block or text that an item is, or null for characters, formatting and attributes. */
function typeOf(item: Y.Item): Y.XmlElement | Y.XmlText | null {
  const type: unknown = item.content instanceof Y.ContentType ? item.content.type : null
  return type instanceof Y.XmlElement || type instanceof Y.XmlText ? type : null
}

/** Whether a deleted item is a block (or a text), or was deleted together with the one it is in. */
export const deletedAsBlock = (item: Y.Item): boolean =>
  item.content instanceof Y.ContentType || holder(item)?.deleted === true

/** Everything that is or was in a block, a text or the page, in order. */
function* itemsOf(type: { _start: Y.Item | null }): Generator<Y.Item> {
  for (let item = type._start; item !== null; item = item.right) yield item
}

/** Stretches of clocks, lowest first, as a delete set lists them. */
type Stretches = readonly { clock: number; len: number }[]

const rangeOf = ({ id, length }: Y.Item): Range => [id.clock, id.clock + length]

/** What is left of a range when some stretches are taken out of it. */
function without([start, end]: Range, taken: Stretches = []): Range[] {
  const left: Range[] = []
  let from = start
  for (const { clock, len } of taken) {
    if (clock + len <= from) continue
    if (clock >= end) break
    if (clock > from) left.push([from, clock])
    from = clock + len
  }
  if (from < end) left.push([from, end])
  return left
}

/** One moment at which text may have gone unseen: what went, what of it nobody saw, and what was made in its place. */
interface Moment {
  doc: Y.Doc
  /** Items that went, among which may be some that nobody saw. */
  candidates: Iterable<Y.Item>
  /** The part of an item that went without having been seen. */
  unseen: (item: Y.Item) => Range[]
  /** The part of a deleted item that was there until its block went, and was not deleted by itself before. */
  wentWithBlock: (item: Y.Item) => Range[]
  /** The state before the change that took the block: what was made since is where its text may be now. */
  madeSince: (client: number) => number
}

const clockIn = (vector: Map<number, number>) => (client: number) => vector.get(client) ?? 0

/** The structs of every client from a clock on, the newest first. */
function* itemsSince(doc: Y.Doc, since: (client: number) => number): Generator<Y.Item> {
  for (const [client, structs] of doc.store.clients) {
    const clock = since(client)
    for (let i = structs.length - 1; i >= 0; i--) {
      const struct = structs[i]!
      if (struct.id.clock + struct.length <= clock) break
      if (struct instanceof Y.Item) yield struct
    }
  }
}

/** What an update lists as deleted. Null for one that breaks off halfway, of which the part before that was applied. */
function deletedBy(update: Uint8Array): DeleteSet | null {
  try {
    return Y.decodeUpdate(update).ds
  } catch {
    return null
  }
}

/**
 * Applies an update from somebody else (`apply`), and puts back what this device typed and its maker had not seen. What to put
 * back is worked out within the update's transaction, as Yjs throws the content away at the end of it. It is written in one of
 * its own: new items of this device in a transaction from elsewhere look to Yjs like somebody with the same client id, and it
 * would give the document another one.
 */
export function applyAndPutBack(
  doc: Y.Doc,
  update: Uint8Array,
  apply: () => void,
  remoteOrigin: unknown,
) {
  let write: (() => void) | null = null
  doc.transact((transaction) => {
    apply()
    const own = transaction.deleteSet.clients.get(doc.clientID)
    if (!own) return
    const went = new Set<Y.Item>()
    Y.iterateDeletedStructs(transaction, transaction.deleteSet, (struct) => {
      if (struct instanceof Y.Item) went.add(struct)
    })
    const mine = [...went].filter((item) => item.id.client === doc.clientID)
    if (!mine.some((item) => holder(item)?.deleted)) return
    const seen = deletedBy(update)
    if (!seen) return
    write = putBack({
      doc,
      candidates: mine,
      unseen: (item) =>
        item.id.client === doc.clientID && went.has(item)
          ? without(rangeOf(item), seen.clients.get(item.id.client))
          : [],
      wentWithBlock: (item) => (went.has(item) ? [rangeOf(item)] : []),
      madeSince: clockIn(transaction.beforeState),
    })
  }, remoteOrigin)
  if (write) doc.transact(write, putBackOrigin)
}

/**
 * Puts back what a Sync brought for blocks that this device deleted while the server did not know. `before` is this
 * device's state vector before the Sync, `serverVector` and `deletedOnServer` are what the server had.
 */
export function putBackAfterSync(
  doc: Y.Doc,
  blocks: DeletedBlocks,
  before: Map<number, number>,
  serverVector: Map<number, number>,
  deletedOnServer: () => DeleteSet,
) {
  const arrived = clockIn(before)
  const candidates = [...itemsSince(doc, arrived)].filter(
    (item) => item.deleted && item.id.client !== doc.clientID && holder(item)?.deleted,
  )
  if (candidates.length === 0) return
  const deleted = deletedOnServer()
  const write = putBack({
    doc,
    candidates,
    unseen: ({ id, length }) => {
      const start = Math.max(id.clock, arrived(id.client))
      const end = Math.min(id.clock + length, clockIn(serverVector)(id.client))
      return start < end ? without([start, end], deleted.clients.get(id.client)) : []
    },
    wentWithBlock: (item) =>
      item.deleted ? without(rangeOf(item), blocks.erased(item.id.client)) : [],
    madeSince: clockIn(serverVector),
  })
  if (write) doc.transact(write, putBackOrigin)
}

/** What is to be written to put everything back that went unseen, or null when there is nothing. */
function putBack(moment: Moment): (() => void) | null {
  const { doc, unseen } = moment
  const fragment = doc.getXmlFragment(FIELD)
  // A text that was seen and has something unseen in it, or the outermost thing that was not seen at all.
  const places = new Set<Y.Item>()
  for (const item of moment.candidates) {
    if (item.parentSub !== null || item.content instanceof Y.ContentFormat) continue
    if (!holder(item)?.deleted || unseen(item).length === 0) continue
    let outermost = item
    for (let up = holder(item); up !== null && unseen(up).length > 0; up = holder(up))
      outermost = up
    places.add(typeOf(outermost) ? outermost : holder(outermost)!)
  }
  if (places.size === 0) return null

  const writes: (() => void)[] = []
  for (const block of itemsOf(fragment)) {
    for (const place of inOrder(block, places)) {
      const text = unseen(place).length === 0 ? (typeOf(place) as Y.XmlText) : null
      const inNewBlock = text && putInNewBlock(text, moment)
      if (inNewBlock) {
        writes.push(...inNewBlock)
        continue
      }
      const blocks = text ? [looseText(text, moment)] : blocksOf(place, moment)
      const found = blocks.filter((made) => made !== null)
      const after = block.id
      if (found.length > 0) writes.push(() => fragment.insert(indexAfter(fragment, after), found))
    }
  }
  if (writes.length === 0) return null
  return () => writes.forEach((write) => write())
}

/** The places inside a block (or the block itself), from the top of the page down. */
function* inOrder(item: Y.Item, places: Set<Y.Item>): Generator<Y.Item> {
  if (places.has(item)) {
    yield item
    return
  }
  const type = typeOf(item)
  if (type) for (const child of itemsOf(type)) yield* inOrder(child, places)
}

/**
 * Where a block goes that comes right after this one, also when this one is deleted: then it is after what replaced it. By its
 * id, as Yjs may have joined it with a deleted neighbour.
 */
function indexAfter(fragment: Y.XmlFragment, { client, clock }: Y.ID): number {
  let index = 0
  for (const { id, length, deleted, countable } of itemsOf(fragment)) {
    if (!deleted && countable) index += length
    if (id.client === client && id.clock <= clock && clock < id.clock + length) break
  }
  return index
}

/** The characters of a deleted text that were there until its block went, in pieces that were seen and not, by turns. */
function pieces(text: Y.XmlText, { unseen, wentWithBlock }: Moment) {
  const found: { characters: string; unseen: boolean }[] = []
  for (const item of itemsOf(text)) {
    if (!(item.content instanceof Y.ContentString)) continue
    const { str } = item.content
    const add = (from: number, to: number, isUnseen: boolean) => {
      const characters = str.slice(from - item.id.clock, to - item.id.clock)
      const last = found.at(-1)
      if (characters === '') return
      if (last?.unseen === isUnseen) last.characters += characters
      else found.push({ characters, unseen: isUnseen })
    }
    const never = unseen(item)
    for (const [start, end] of wentWithBlock(item)) {
      let from = start
      for (const [first, last] of never) {
        if (last <= from || first >= end) continue
        add(from, first, false)
        add(first, last, true)
        from = last
      }
      add(from, end, false)
    }
  }
  return found
}

/** Puts the unseen characters of a text into the one place that took over the rest of it. Null when there is none. */
function putInNewBlock(text: Y.XmlText, moment: Moment): (() => void)[] | null {
  const all = pieces(text, moment)
  const seen = all
    .filter((piece) => !piece.unseen)
    .map((piece) => piece.characters)
    .join('')
  if (seen === '') return null
  const runs = newRuns(moment).map((run) => ({ ...run, gone: goneFrom(seen, run.characters) }))
  const same = runs.filter(({ characters }) => characters === seen)
  const found = same.length > 0 ? same : runs.filter(({ gone }) => gone !== null)
  const [run] = found
  if (!run?.gone || found.length !== 1) return null
  const { text: into, at } = run
  const [start, end] = run.gone
  const writes: (() => void)[] = []
  let passed = 0
  for (const piece of all) {
    if (!piece.unseen) {
      passed += piece.characters.length
      continue
    }
    const offset = passed <= start ? passed : Math.max(start, passed - (end - start))
    // Right behind the character it came after, wherever that is by then.
    const place = Y.createRelativePositionFromTypeIndex(into, at + offset, -1)
    writes.push(() => {
      const found = Y.createAbsolutePositionFromRelativePosition(place, moment.doc)
      // Without attributes the characters take the formatting of the place they come in.
      if (found) into.insert(found.index, piece.characters)
    })
  }
  return writes
}

/**
 * The part of a text that is gone from the new one: nothing (an empty part) when they are the same, or what somebody typed to
 * change the block. Null when they differ in any other way.
 */
function goneFrom(text: string, left: string): Range | null {
  const length = text.length - left.length
  if (length <= 0) return text === left ? [0, 0] : null
  for (let start = 0; start <= left.length; start++) {
    const end = start + length
    if (text.startsWith(left.slice(start), end) && TRIGGER.test(text.slice(start, end)))
      return [start, end]
    if (text[start] !== left[start]) break
  }
  return null
}

/** The characters that were put into the page since the block went, by stretch, with where each starts in its text. */
function newRuns({ doc, madeSince }: Moment) {
  const texts = new Set<Y.XmlText>()
  for (const item of itemsSince(doc, madeSince))
    if (
      !item.deleted &&
      item.content instanceof Y.ContentString &&
      item.parent instanceof Y.XmlText
    )
      texts.add(item.parent)

  const runs: { text: Y.XmlText; at: number; characters: string }[] = []
  for (const text of texts) {
    let at = 0
    let run: (typeof runs)[number] | null = null
    for (const item of itemsOf(text)) {
      if (item.deleted || !item.countable) continue
      const old = Math.min(Math.max(madeSince(item.id.client) - item.id.clock, 0), item.length)
      if (old > 0 || !(item.content instanceof Y.ContentString)) run = null
      if (item.content instanceof Y.ContentString && old < item.length) {
        if (!run) runs.push((run = { text, at: at + old, characters: '' }))
        run.characters += item.content.str.slice(old)
      }
      at += item.length
    }
  }
  return runs
}

/** The unseen characters of a text whose block has no successor, as a block of their own. */
function looseText(text: Y.XmlText, moment: Moment): Y.XmlElement | null {
  const characters = pieces(text, moment)
    .filter((piece) => piece.unseen)
    .map((piece) => piece.characters)
    .reduce((all, next) => all + (/\s$/.test(all) || /^\s/.test(next) ? '' : ' ') + next)
  if (characters.trim() === '') return null
  const copy = new Y.XmlText()
  copy.insert(0, characters)
  const block = holder(text._item!)
  const name = block && (typeOf(block) as Y.XmlElement).nodeName
  return element(name === 'codeBlock' ? name : 'paragraph', [copy])
}

function element(name: string, children: (Y.XmlElement | Y.XmlText)[]): Y.XmlElement {
  const made = new Y.XmlElement(name)
  made.insert(0, children)
  return made
}

/** Something nobody saw, as blocks that can stand in the page by themselves. */
function blocksOf(item: Y.Item, moment: Moment): Y.XmlElement[] {
  const type = typeOf(item)
  if (!type || !holdsSomething(item, moment)) return []
  if (type instanceof Y.XmlText) return [element('paragraph', [copyText(type, moment)])]
  if (!(type instanceof Y.XmlElement)) return []
  if (BLOCKS.has(type.nodeName)) return [copyElement(type, moment)]
  if (INLINE.has(type.nodeName)) return [element('paragraph', [copyElement(type, moment)])]
  return [...itemsOf(type)].flatMap((child) => blocksOf(child, moment))
}

function holdsSomething(item: Y.Item, moment: Moment): boolean {
  if (moment.unseen(item).length === 0) return false
  if (item.content instanceof Y.ContentString) return true
  const type = typeOf(item)
  if (!type) return false
  if (type instanceof Y.XmlElement && WITHOUT_TEXT.has(type.nodeName)) return true
  return [...itemsOf(type)].some((child) => holdsSomething(child, moment))
}

// Yjs' own `clone` leaves out what is deleted, which all of this is.
function copyElement(type: Y.XmlElement, moment: Moment): Y.XmlElement {
  const children: (Y.XmlElement | Y.XmlText)[] = []
  for (const item of itemsOf(type)) {
    const child = typeOf(item)
    if (!child || moment.unseen(item).length === 0) continue
    if (child instanceof Y.XmlText) children.push(copyText(child, moment))
    else if (child instanceof Y.XmlElement) children.push(copyElement(child, moment))
  }
  const copy = element(type.nodeName, children)
  for (const [name, item] of type._map)
    if (item.content instanceof Y.ContentAny)
      copy.setAttribute(name, item.content.arr.at(-1) as string)
  return copy
}

function copyText(type: Y.XmlText, moment: Moment): Y.XmlText {
  const copy = new Y.XmlText()
  const attributes: Record<string, unknown> = {}
  const delta: { insert: string; attributes: Record<string, unknown> }[] = []
  for (const item of itemsOf(type)) {
    const ranges = moment.unseen(item)
    if (ranges.length === 0) continue
    if (item.content instanceof Y.ContentFormat) {
      const { key, value } = item.content as unknown as { key: string; value: unknown }
      if (value === null) delete attributes[key]
      else attributes[key] = value
    } else if (item.content instanceof Y.ContentString) {
      for (const [start, end] of ranges)
        delta.push({
          insert: item.content.str.slice(start - item.id.clock, end - item.id.clock),
          attributes: { ...attributes },
        })
    }
  }
  copy.applyDelta(delta)
  return copy
}

function addTo(stretches: Map<number, { clock: number; len: number }[]>, { id, length }: Y.Item) {
  const ofClient = stretches.get(id.client) ?? []
  ofClient.push({ clock: id.clock, len: length })
  stretches.set(id.client, ofClient)
}

const inOrderOfClock = (stretches: Stretches) => [...stretches].sort((a, b) => a.clock - b.clock)

/**
 * Keeps the blocks this device deletes until the server has the deletion. Yjs throws the content of what is deleted away at
 * once, and with it the place where text belongs that others typed there: text that arrives for a block that was thrown away
 * is dropped before anything can look at it.
 */
export class DeletedBlocks {
  private readonly doc: Y.Doc
  /** What was kept, by client. Null when that is not known: the document came with deleted blocks. */
  private kept: Map<number, { clock: number; len: number }[]> | null
  private remote = false
  /** What was deleted by itself before its block was: undo keeps its content too, but it was no longer in the text. */
  private readonly erasures = new Map<number, { clock: number; len: number }[]>()

  /** `kept`: the document may hold deleted blocks already, kept by an earlier tab (`deletedAsBlock`). */
  constructor(doc: Y.Doc, kept: boolean) {
    this.doc = doc
    this.kept = kept ? null : new Map()
    doc.gcFilter = (item) => {
      if (this.remote || !deletedAsBlock(item)) return true
      if (this.kept) addTo(this.kept, item)
      return false
    }
    doc.on('afterTransaction', this.note)
  }

  /** Applies what others did: nothing of this device depends on what that deletes. */
  whileRemote(apply: () => void) {
    this.remote = true
    try {
      apply()
    } finally {
      this.remote = false
    }
  }

  /** What of one client's was deleted by itself before its block was. */
  erased(client: number): Stretches {
    return inOrderOfClock(this.erasures.get(client) ?? [])
  }

  /** The server has every deletion of this device: the blocks can go. */
  release() {
    this.erasures.clear()
    const { store } = this.doc
    const { kept } = this
    this.kept = new Map()
    if (kept?.size === 0) return
    let blocks = Y.createDeleteSet()
    // Only what was kept: a large page would otherwise be gone through for every block that somebody deletes.
    if (kept)
      for (const [client, stretches] of kept) blocks.clients.set(client, inOrderOfClock(stretches))
    else blocks = Y.createDeleteSetFromStructStore(store)
    Y.tryGc(blocks, store, () => true)
  }

  detach() {
    this.doc.off('afterTransaction', this.note)
  }

  private readonly note = (transaction: Y.Transaction) => {
    if (this.remote || transaction.deleteSet.clients.size === 0) return
    Y.iterateDeletedStructs(transaction, transaction.deleteSet, (struct) => {
      if (!(struct instanceof Y.Item) || deletedAsBlock(struct)) return
      addTo(this.erasures, struct)
    })
  }
}
