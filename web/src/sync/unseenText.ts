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
 * - In an update from somebody else, the device that typed the text (`applyFromOthers`).
 * - In a Sync, the device whose own changes, made without a connection, deleted the block (`putBackAfterSync`). What it then
 *   sends lists the text as deleted, so for the one who typed it there is nothing left to put back.
 *
 * The caret goes the same way: it is in the old block too (`changeBeingApplied`, `editor/caretFollowsText.ts`).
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
/** The blocks with text in them. */
export const TEXT_BLOCKS = new Set(['paragraph', 'heading', 'codeBlock'])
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
  candidates: Y.Item[]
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
 * A change from somebody else while it is being applied, for the caret: `follow` says where the character before a position is
 * now, when its text went with its block.
 */
export class ChangeFromOthers {
  /** The selection from before the change, kept here by the editor for when text is put back after it. */
  selection: unknown = null
  /** What was put back: the characters it was, and where they are now. */
  readonly putBack: PutBack[] = []
  private readonly doc: Y.Doc
  private readonly moment: () => Moment | null
  private readonly found = new Map<Y.RelativePosition, Y.RelativePosition | null>()

  constructor(doc: Y.Doc, moment: () => Moment | null) {
    this.doc = doc
    this.moment = moment
  }

  /** The same position when its text is still there. Null when that went, and nothing took it over. */
  follow(position: Y.RelativePosition): Y.RelativePosition | null {
    const { item: id } = position
    for (const { client, start, end, text, at } of id ? this.putBack : [])
      if (id!.client === client && start <= id!.clock && id!.clock < end)
        return Y.createRelativePositionFromTypeIndex(text, at + id!.clock - start + 1, -1)
    if (!this.found.has(position))
      this.found.set(position, whereNow(position, this.doc, this.moment))
    return this.found.get(position)!
  }
}

const applying = new WeakMap<Y.Doc, ChangeFromOthers>()

/** The change from somebody else that is being applied to a document right now. */
export const changeBeingApplied = (doc: Y.Doc): ChangeFromOthers | null => applying.get(doc) ?? null

/**
 * Applies an update from somebody else (`apply`). With `mayPutBack`, what this device typed and its maker had not seen is put
 * back. What to put back is worked out within the update's transaction, as Yjs throws the content away at the end of it. It is
 * written in one of its own: new items of this device in a transaction from elsewhere look to Yjs like somebody with the same
 * client id, and it would give the document another one.
 */
export function applyFromOthers(
  doc: Y.Doc,
  update: Uint8Array,
  apply: () => void,
  remoteOrigin: unknown,
  mayPutBack: boolean,
) {
  let write: ((made: PutBack[]) => void) | null = null
  let moment: Moment | null | undefined
  let transaction: Y.Transaction
  const change = new ChangeFromOthers(doc, () => (moment ??= momentOf(doc, transaction, update)))
  applying.set(doc, change)
  try {
    Y.transact(
      doc,
      (current) => {
        transaction = current
        apply()
        if (!mayPutBack || !current.deleteSet.clients.has(doc.clientID)) return
        const all = momentOf(doc, current, update)
        if (!all) return
        const mine = all.candidates.filter((item) => item.id.client === doc.clientID)
        if (!mine.some((item) => holder(item)?.deleted)) return
        write = putBack({
          ...all,
          candidates: mine,
          unseen: (item) => (item.id.client === doc.clientID ? all.unseen(item) : []),
        })
      },
      remoteOrigin,
      false,
    )
    if (write) doc.transact(() => write!(change.putBack), putBackOrigin)
  } finally {
    applying.delete(doc)
  }
}

/** What an update that is being applied took away. Null when it took nothing, or cannot be read. */
function momentOf(doc: Y.Doc, transaction: Y.Transaction, update: Uint8Array): Moment | null {
  const went = new Set<Y.Item>()
  Y.iterateDeletedStructs(transaction, transaction.deleteSet, (struct) => {
    if (struct instanceof Y.Item) went.add(struct)
  })
  const seen = went.size > 0 ? deletedBy(update) : null
  if (!seen) return null
  return {
    doc,
    candidates: [...went],
    unseen: (item) =>
      went.has(item) ? without(rangeOf(item), seen.clients.get(item.id.client)) : [],
    wentWithBlock: (item) => (went.has(item) ? [rangeOf(item)] : []),
    madeSince: clockIn(transaction.beforeState),
  }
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
  if (write) doc.transact(() => write([]), putBackOrigin)
}

/** Characters that were put back: the clocks they had, and the text they are in now, from `at` on. */
interface PutBack {
  client: number
  start: number
  end: number
  text: Y.XmlText
  at: number
}

/** What is to be written to put everything back that went unseen, or null when there is nothing. It notes what came where. */
function putBack(moment: Moment): ((made: PutBack[]) => void) | null {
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

  const writes: Write[] = []
  for (const block of itemsOf(fragment)) {
    for (const place of inOrder(block, places)) {
      const type = typeOf(place)
      const inNewBlock = type instanceof Y.XmlText && putInNewBlock(type, moment)
      if (inNewBlock) {
        writes.push(...inNewBlock)
        continue
      }
      const copied: PutBack[] = []
      const blocks =
        unseen(place).length === 0
          ? [looseText(type as Y.XmlText, moment, copied)]
          : blocksOf(place, moment, copied)
      const found = blocks.filter((made) => made !== null)
      const after = block.id
      if (found.length > 0)
        writes.push((made) => {
          fragment.insert(indexAfter(fragment, after), found)
          made.push(...copied)
        })
    }
  }
  if (writes.length === 0) return null
  return (made) => writes.forEach((write) => write(made))
}

type Write = (made: PutBack[]) => void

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

/** Characters next to each other in a deleted text, all from one client. */
interface Stretch {
  client: number
  start: number
  end: number
  characters: string
  unseen: boolean
}

/** The characters of a deleted text that were there until its block went, in order. */
function* stretches(text: Y.XmlText, { unseen, wentWithBlock }: Moment): Generator<Stretch> {
  for (const item of itemsOf(text)) {
    if (!(item.content instanceof Y.ContentString)) continue
    const { str } = item.content
    const { client, clock } = item.id
    const stretch = (start: number, end: number, isUnseen: boolean): Stretch[] => {
      const characters = str.slice(start - clock, end - clock)
      return characters === '' ? [] : [{ client, start, end, characters, unseen: isUnseen }]
    }
    const never = unseen(item)
    for (const [start, end] of wentWithBlock(item)) {
      let from = start
      for (const [first, last] of never) {
        if (last <= from || first >= end) continue
        yield* stretch(from, first, false)
        yield* stretch(first, last, true)
        from = last
      }
      yield* stretch(from, end, false)
    }
  }
}

interface Piece {
  characters: string
  unseen: boolean
  parts: Stretch[]
}

/** The same in pieces that were seen and not, by turns. */
function pieces(text: Y.XmlText, moment: Moment): Piece[] {
  const found: Piece[] = []
  for (const part of stretches(text, moment)) {
    const last = found.at(-1)
    if (last?.unseen === part.unseen) {
      last.characters += part.characters
      last.parts.push(part)
    } else found.push({ characters: part.characters, unseen: part.unseen, parts: [part] })
  }
  return found
}

/** The characters of a deleted text that whoever changed its block had. */
const seenIn = (text: Y.XmlText, moment: Moment) =>
  pieces(text, moment)
    .filter(({ unseen }) => !unseen)
    .map(({ characters }) => characters)
    .join('')

/** Notes that the characters of a piece are in `text` now, from `at` on. */
function note(made: PutBack[], { parts }: Piece, text: Y.XmlText, at: number) {
  for (const { client, start, end } of parts) {
    made.push({ client, start, end, text, at })
    at += end - start
  }
}

/** Puts the unseen characters of a text into the one place that took over the rest of it. Null when there is none. */
function putInNewBlock(text: Y.XmlText, moment: Moment): Write[] | null {
  const successor = successorOf(text, moment)
  if (!successor) return null
  const { into } = successor
  if (into instanceof Y.XmlElement) {
    const copied: PutBack[] = []
    const copy = copyText(text, moment, copied)
    return [
      (made) => {
        into.insert(0, [copy])
        made.push(...copied)
      },
    ]
  }
  const writes: Write[] = []
  let passed = 0
  for (const piece of pieces(text, moment)) {
    if (!piece.unseen) {
      passed += piece.characters.length
      continue
    }
    // Right behind the character it came after, wherever that is by then.
    const place = Y.createRelativePositionFromTypeIndex(into, successor.index(passed), -1)
    writes.push((all) => {
      const found = Y.createAbsolutePositionFromRelativePosition(place, moment.doc)
      if (!found) return
      // Without attributes the characters take the formatting of the place they come in.
      into.insert(found.index, piece.characters)
      note(all, piece, into, found.index)
    })
  }
  return writes
}

/** What took a deleted text over. */
interface Successor {
  /** The text, or the block without one yet when there was nothing in it that was seen. */
  into: Y.XmlText | Y.XmlElement
  /** The place in it behind a number of the characters that were seen. */
  index: (seen: number) => number
}

/**
 * Where the text of a block that went is now: the one piece of new text that is the same, or the same but for what was typed
 * to change the block. Of several that are the same (two items "milk" in a list) the one at the same turn, when none of them
 * went or came. Otherwise the one that came in its place and has all of it, with something more typed in it. Null when there
 * is none.
 *
 * Of a text that is still there it is about the characters that left it: Enter takes the rest of a line to the next one, and
 * the last block of a page stays, empty, when it is made something else. Only what came beside it counts then, as the same
 * characters anywhere else may have been typed there.
 */
function successorOf(text: Y.XmlText, moment: Moment): Successor | null {
  const seen = seenIn(text, moment)
  if (seen === '') return emptySuccessorOf(text, moment)
  const changed = new Set(changedWith(holder(text._item!)!, moment))
  const beside = (run: Run) => changed.has(topOf(run.text._item!))
  const runs = newRuns(moment).filter((run) => text._item!.deleted || beside(run))
  const at = (run: Run, index: Successor['index']) => ({
    into: run.text,
    index: (count: number) => run.at + index(count),
  })

  const same = runs.filter(({ characters }) => characters === seen)
  if (same.length === 1) return at(same[0]!, (count) => count)
  if (same.length > 1) {
    const order = [...allTexts(itemsOf(moment.doc.getXmlFragment(FIELD)))]
    const twins = order.filter((each) => seenIn(each, moment) === seen)
    if (twins.length !== same.length) return null
    same.sort((a, b) => order.indexOf(a.text) - order.indexOf(b.text) || a.at - b.at)
    return at(same[twins.indexOf(text)]!, (count) => count)
  }

  const shorter = runs.flatMap((run) => {
    const gone = goneFrom(seen, run.characters)
    return gone ? [{ run, gone }] : []
  })
  if (shorter.length > 1) return null
  if (shorter[0]) {
    const [start, end] = shorter[0].gone
    return at(shorter[0].run, (count) =>
      count <= start ? count : Math.max(start, count - (end - start)),
    )
  }

  const longer = runs.flatMap((run) => {
    const before = startOfMore(seen, run.characters)
    return before !== null && beside(run) ? [{ run, before }] : []
  })
  if (longer.length !== 1) return null
  const [{ run, before }] = longer as [(typeof longer)[number]]
  const more = run.characters.length - seen.length
  return at(run, (count) => (count <= before ? count : count + more))
}

/** Where the one addition starts that makes a text the longer one, or null when more is different. */
function startOfMore(text: string, longer: string): number | null {
  if (longer.length <= text.length) return null
  let start = 0
  while (start < text.length && text[start] === longer[start]) start++
  return longer.endsWith(text.slice(start)) ? start : null
}

/** The block at the top of the page that an item is in, or the item itself. */
function topOf(item: Y.Item): Y.Item {
  for (let up = holder(item); up !== null; up = holder(item)) item = up
  return item
}

const isNew = ({ id }: Y.Item, moment: Moment) => id.clock >= moment.madeSince(id.client)

/**
 * What changed together with a block: what went and came around it at the top of the page, with the blocks that stayed on both
 * sides, which may have taken its text.
 */
function changedWith(block: Y.Item, moment: Moment): Y.Item[] {
  const top = topOf(block)
  const stayed = (item: Y.Item) => !item.deleted && !isNew(item, moment)
  const changed = [top]
  for (let item = top.left; item; item = item.left) {
    changed.unshift(item)
    if (stayed(item)) break
  }
  for (let item = top.right; item; item = item.right) {
    changed.push(item)
    if (stayed(item)) break
  }
  return changed
}

/** For a block without text that was seen: the empty one that came in its place, at the same turn among what changed there. */
function emptySuccessorOf(text: Y.XmlText | Y.XmlElement, moment: Moment): Successor | null {
  const block = text instanceof Y.XmlText ? holder(text._item!) : text._item
  if (!block) return null
  const old: Y.Item[] = []
  const made: Y.XmlElement[] = []
  for (const item of allTextBlocks(changedWith(block, moment))) {
    const element = typeOf(item) as Y.XmlElement
    if (wentNow(element, moment)) {
      if ([...allTexts(itemsOf(element))].every((each) => seenIn(each, moment) === ''))
        old.push(item)
    } else if (!item.deleted && isNew(item, moment) && element.length === 0) made.push(element)
  }
  const into = old.length === made.length ? made[old.indexOf(block)] : undefined
  return into ? { into, index: () => 0 } : null
}

/** Whether a block or text went with the change, and not before it. */
const wentNow = (type: Y.XmlElement | Y.XmlText, moment: Moment) =>
  type._item!.deleted && moment.wentWithBlock(type._item!).length > 0

/** The texts inside some items, in order, also those that are deleted. */
function* allTexts(items: Iterable<Y.Item>): Generator<Y.XmlText> {
  for (const item of items) {
    const type = typeOf(item)
    if (type instanceof Y.XmlText) yield type
    else if (type) yield* allTexts(itemsOf(type))
  }
}

/** The same for the blocks that text is in. */
function* allTextBlocks(items: Iterable<Y.Item>): Generator<Y.Item> {
  for (const item of items) {
    const type = typeOf(item)
    if (!(type instanceof Y.XmlElement)) continue
    if (TEXT_BLOCKS.has(type.nodeName)) yield item
    else yield* allTextBlocks(itemsOf(type))
  }
}

/**
 * Where a position is after a change: behind the same character, also when that is in another text now. What the change took is
 * only looked up when it matters: that reads the whole update, and a page can come as one of many MB.
 */
function whereNow(
  position: Y.RelativePosition,
  doc: Y.Doc,
  taken: () => Moment | null,
): Y.RelativePosition | null {
  const id = position.item ?? position.type
  if (!id) return null
  const item = Y.getItem(doc.store, id)
  if (!(item instanceof Y.Item)) return null
  const type = position.item ? item.parent : typeOf(item)
  const stayed = type instanceof Y.AbstractType && !type._item?.deleted ? position : null
  if (type instanceof Y.XmlElement && TEXT_BLOCKS.has(type.nodeName) && item.deleted) {
    const moment = position.item ? null : taken()
    const into = moment && emptySuccessorOf(type, moment)?.into
    return into ? inEmpty(into) : stayed
  }
  if (!(type instanceof Y.XmlText)) return stayed
  // At the start of a line there is no character before the caret: then it goes with the first one.
  const first = position.item ? item : [...itemsOf(type)].find((each) => each.countable)
  const moment = (first ?? type._item!).deleted ? taken() : null
  if (!moment) return stayed
  const went = (each: Y.Item) => each.deleted && moment.wentWithBlock(each).length > 0
  const character = position.item
    ? item
    : [...itemsOf(type)].find((each) => each.countable && (!each.deleted || went(each)))
  const successor = went(character ?? type._item!) ? successorOf(type, moment) : null
  if (!successor) return stayed
  if (!(successor.into instanceof Y.XmlText)) return inEmpty(successor.into)
  let seen = 0
  for (const { client, start, end, unseen } of position.item ? stretches(type, moment) : []) {
    const last = id.client === client && start <= id.clock && id.clock < end
    if (!unseen) seen += (last ? id.clock + 1 : end) - start
    if (last) break
  }
  return Y.createRelativePositionFromTypeIndex(successor.into, successor.index(seen), -1)
}

/** The position in a block without text, as the editor's binding gives it. */
const inEmpty = (block: Y.XmlText | Y.XmlElement) =>
  new Y.RelativePosition(block._item!.id, null, null, -1)

/** The part of a text that is gone from the new one: what somebody typed to change the block. Null for any other difference. */
function goneFrom(text: string, left: string): Range | null {
  const length = text.length - left.length
  if (length <= 0) return null
  for (let start = 0; start <= left.length; start++) {
    const end = start + length
    if (text.startsWith(left.slice(start), end) && TRIGGER.test(text.slice(start, end)))
      return [start, end]
    if (text[start] !== left[start]) break
  }
  return null
}

interface Run {
  text: Y.XmlText
  at: number
  characters: string
}

/** The characters that were put into the page since the block went, by stretch, with where each starts in its text. */
function newRuns({ doc, madeSince }: Moment): Run[] {
  const texts = new Set<Y.XmlText>()
  for (const item of itemsSince(doc, madeSince))
    if (
      !item.deleted &&
      item.content instanceof Y.ContentString &&
      item.parent instanceof Y.XmlText
    )
      texts.add(item.parent)

  const runs: Run[] = []
  for (const text of texts) {
    let at = 0
    let run: Run | null = null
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
function looseText(text: Y.XmlText, moment: Moment, copied: PutBack[]): Y.XmlElement | null {
  const copy = new Y.XmlText()
  let characters = ''
  for (const piece of pieces(text, moment).filter(({ unseen }) => unseen)) {
    if (characters && !/\s$/.test(characters) && !/^\s/.test(piece.characters)) characters += ' '
    note(copied, piece, copy, characters.length)
    characters += piece.characters
  }
  if (characters.trim() === '') return null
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
function blocksOf(item: Y.Item, moment: Moment, copied: PutBack[]): Y.XmlElement[] {
  const type = typeOf(item)
  if (!type || !holdsSomething(item, moment)) return []
  if (type instanceof Y.XmlText) return [element('paragraph', [copyText(type, moment, copied)])]
  if (!(type instanceof Y.XmlElement)) return []
  if (BLOCKS.has(type.nodeName)) return [copyElement(type, moment, copied)]
  if (INLINE.has(type.nodeName)) return [element('paragraph', [copyElement(type, moment, copied)])]
  return [...itemsOf(type)].flatMap((child) => blocksOf(child, moment, copied))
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
function copyElement(type: Y.XmlElement, moment: Moment, copied: PutBack[]): Y.XmlElement {
  const children: (Y.XmlElement | Y.XmlText)[] = []
  for (const item of itemsOf(type)) {
    const child = typeOf(item)
    if (!child || moment.unseen(item).length === 0) continue
    if (child instanceof Y.XmlText) children.push(copyText(child, moment, copied))
    else if (child instanceof Y.XmlElement) children.push(copyElement(child, moment, copied))
  }
  const copy = element(type.nodeName, children)
  for (const [name, item] of type._map)
    if (item.content instanceof Y.ContentAny)
      copy.setAttribute(name, item.content.arr.at(-1) as string)
  return copy
}

function copyText(type: Y.XmlText, moment: Moment, copied: PutBack[]): Y.XmlText {
  const copy = new Y.XmlText()
  const attributes: Record<string, unknown> = {}
  let length = 0
  const delta: { insert: string; attributes: Record<string, unknown> }[] = []
  for (const item of itemsOf(type)) {
    const ranges = moment.unseen(item)
    if (ranges.length === 0) continue
    if (item.content instanceof Y.ContentFormat) {
      const { key, value } = item.content as unknown as { key: string; value: unknown }
      if (value === null) delete attributes[key]
      else attributes[key] = value
    } else if (item.content instanceof Y.ContentString) {
      for (const [start, end] of ranges) {
        copied.push({ client: item.id.client, start, end, text: copy, at: length })
        length += end - start
        delta.push({
          insert: item.content.str.slice(start - item.id.clock, end - item.id.clock),
          attributes: { ...attributes },
        })
      }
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
