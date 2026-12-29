import * as Y from 'yjs'
import { buildDocument, replaceDocument } from './build.ts'
import { pageLinks } from './links.ts'
import { readDocument } from './read.ts'
import { plainText } from './text.ts'
import yjsPackage from 'yjs/package.json' with { type: 'json' }

/** Bumped when the frames or the operations change in a way an old server could not follow. */
export const PROTOCOL_VERSION = '4'

export const OP_PING = 0
export const OP_DIFF = 1
export const OP_COMPACT = 2
export const OP_FINGERPRINT = 3
export const OP_BUILD = 4
export const OP_REPLACE = 5
export const OP_READ = 6
export const OP_LINKS = 7
export const OP_EFFECTS = 8

/** What an update did to a document (the bytes of the effects answer). */
export const EFFECT_NOTHING = 0
export const EFFECT_ADDED = 1
export const EFFECT_ONLY_DELETED = 2
/** Its content, or only its deletions, still waits for an update that is not there. */
export const EFFECT_WAITING_CONTENT = 3
export const EFFECT_WAITING_DELETIONS = 4
/** Its content waited first, and showed when a later one of the updates came. */
export const EFFECT_ADDED_LATER = 5

/**
 * How many bytes of waiting content the effects operation goes through before it gives up. Yjs merges all that waits again for
 * each update that comes, so thousands of them would keep everyone else's requests waiting (about 2 seconds at this limit).
 */
const MAX_PENDING_WORK = 256 * 1024 * 1024

const utf8 = (value: string) => Buffer.from(value, 'utf8')

/**
 * Some of the updates to replay do not apply: bytes that are not a Yjs update. `indexes` are their places in the list that was
 * replayed (the snapshot first, if the request has one), all of them, in order. The sidecar answers it with its own status
 * (`STATUS_BAD_UPDATE`), so the server can set those updates aside in one go instead of failing the page for good (run 2.2b).
 */
export class BadUpdateError extends Error {
  readonly indexes: readonly number[]

  constructor(indexes: readonly number[], firstCause: unknown) {
    super(
      `updates ${indexes.join(', ')} do not apply: ${firstCause instanceof Error ? firstCause.message : String(firstCause)}`,
    )
    this.indexes = indexes
  }
}

/** What separates the page ids of the links parts. */
const LINE = String.fromCharCode(10)

/**
 * The state after replaying the updates in order. Every update gets its own `Y.applyUpdate`, exactly
 * as a browser applies them, and never one `Y.transact` around all of them: applying a snapshot and the
 * updates after it in one transaction can end without a deletion that every browser has (found in run
 * 0.5, docs/spike-findings.md). Nor `Y.mergeUpdates`, which cannot drop deleted content.
 */
function replay(updates: readonly Uint8Array[]): Y.Doc {
  const doc = new Y.Doc()
  const bad: number[] = []
  let firstCause: unknown
  updates.forEach((update, index) => {
    try {
      Y.applyUpdate(doc, update)
    } catch (error) {
      // Keep going: the server sets every bad one aside at once, not one for each replay. What the rest gives is not used (the
      // document is thrown away below), and what the server replays after setting these aside has none of them in it.
      if (bad.length === 0) firstCause = error
      bad.push(index)
    }
  })
  if (bad.length > 0) {
    doc.destroy()
    throw new BadUpdateError(bad, firstCause)
  }
  settle(doc)
  return doc
}

/**
 * Places what waits in the document and no longer has to. An edit waits when it refers to one that is not there yet, and Yjs
 * tries again once the update it noted has come. It notes one place for each person, for all that waits together: when an edit
 * needs the start of what someone typed, and the end of that waits too, it can note a later place than that edit needs. Then
 * the edit goes on waiting although all it needs is there, while a replay of the encoded state does place it: the two were not
 * the same document, so the page could not be compacted, kept as a version or restored.
 *
 * One more try is enough: what one try places can never be what another edit of the same try still lacked, as Yjs follows each
 * edit to what it needs first. This is what Yjs does itself when it tries again.
 */
function settle(doc: Y.Doc): void {
  const waiting = doc.store.pendingStructs
  if (waiting === null) return
  doc.store.pendingStructs = null
  Y.applyUpdateV2(doc, waiting.update)
}

/**
 * A replay of something the sidecar made itself (the state it just encoded, or an update it just built), not of the server's
 * inputs. A failure there is a bug, not a bad update: its index would point at the wrong one of the server's inputs, so it is
 * a plain error.
 */
function ownReplay<T>(run: () => T): T {
  try {
    return run()
  } catch (error) {
    if (error instanceof BadUpdateError)
      throw new Error(`the sidecar's own output does not apply: ${error.message}`)
    throw error
  }
}

/** The state vector plus the delete set, both in sorted order: equal for equal CRDT documents, whatever they hold. */
function fingerprint(doc: Y.Doc): Uint8Array {
  return Y.encodeSnapshot(Y.snapshot(doc))
}

/** Runs `use` on the replayed document and always releases it. */
function withReplay<T>(updates: readonly Uint8Array[], use: (doc: Y.Doc) => T): T {
  const doc = replay(updates)
  try {
    return use(doc)
  } finally {
    doc.destroy()
  }
}

function ping(): Uint8Array[] {
  return [utf8(PROTOCOL_VERSION), utf8(yjsPackage.version)]
}

/** [client state vector, ...updates] -> [what the client is missing, the server's state vector] */
function diff([clientStateVector, ...updates]: Uint8Array[]): Uint8Array[] {
  if (clientStateVector === undefined) throw new Error('diff needs the client state vector')
  return withReplay(updates, (doc) => [
    // An empty state vector means "I have nothing", which Yjs spells as no state vector at all.
    Y.encodeStateAsUpdate(doc, clientStateVector.length === 0 ? undefined : clientStateVector),
    Y.encodeStateVector(doc),
  ])
}

/**
 * The inputs (snapshot first, if any, then the updates) -> [state, its state vector, both fingerprints, text, the pages it
 * links to: their ids, one on each line]. The links are protocol 2 (run B.1).
 */
function compact(inputs: Uint8Array[]): Uint8Array[] {
  return withReplay(inputs, (doc) => {
    const state = Y.encodeStateAsUpdate(doc)
    const stateVector = Y.encodeStateVector(doc)
    const replayFingerprint = fingerprint(doc)
    // The state read back on its own fresh document: catches an encoding that does not round-trip.
    const stateFingerprint = ownReplay(() => withReplay([state], fingerprint))
    const links = utf8(pageLinks(doc).join(LINE))
    return [state, stateVector, replayFingerprint, stateFingerprint, utf8(plainText(doc)), links]
  })
}

function fingerprintOf(updates: Uint8Array[]): Uint8Array[] {
  return [withReplay(updates, fingerprint)]
}

/** [the content as ProseMirror JSON, in UTF-8] -> [the page's first update, with that content in it] */
function build([json, ...rest]: Uint8Array[]): Uint8Array[] {
  if (json === undefined || rest.length > 0)
    throw new Error('build needs the content, and only that')
  return [buildDocument(JSON.parse(Buffer.from(json).toString('utf8')))]
}

/**
 * [the new content as ProseMirror JSON, in UTF-8, then the page's snapshot and updates] ->
 * [the update that replaces the content, the page's state vector after it, its fingerprint after it, its text after it,
 * its fingerprint before it]. The fingerprint before is what the server compares to tell whether the page was edited, so
 * one replay of the page answers that too.
 * The update is checked by replaying the inputs and it on a fresh document, as a browser would: the answer is only given
 * when that is the document the update was made on.
 */
function replace([json, ...inputs]: Uint8Array[]): Uint8Array[] {
  if (json === undefined) throw new Error('replace needs the new content and the page')
  const content = JSON.parse(Buffer.from(json).toString('utf8'))
  return withReplay(inputs, (doc) => {
    const before = fingerprint(doc)
    const update = replaceDocument(doc, content)
    const after = fingerprint(doc)
    if (!Buffer.from(ownReplay(() => withReplay([...inputs, update], fingerprint))).equals(after))
      throw new Error('the replacement does not read back as the page it was made on')
    return [update, Y.encodeStateVector(doc), after, utf8(plainText(doc)), before]
  })
}

/**
 * The inputs (snapshot first, if any, then the updates) -> [the page as ProseMirror JSON in UTF-8, how many things the editor's
 * schema does not have were left out, as decimal text]. Nothing is changed or stored: the inverse of `build`, for exporting.
 */
function read(inputs: Uint8Array[]): Uint8Array[] {
  return withReplay(inputs, (doc) => {
    const { document, skipped } = readDocument(doc)
    return [utf8(JSON.stringify(document)), utf8(String(skipped))]
  })
}

/**
 * The inputs -> [the pages the document links to, one id on each line]. Only the links: no state is encoded and nothing is
 * read back, which is what indexing a page that is not being compacted needs (run B.1).
 */
function linksOf(inputs: Uint8Array[]): Uint8Array[] {
  return withReplay(inputs, (doc) => [utf8(pageLinks(doc).join(LINE))])
}

/** What a document still waits with: content and deletions that refer to an update it does not have. Empty when nothing does. */
function pendingOf(doc: Y.Doc): Buffer {
  const { pendingStructs, pendingDs } = doc.store
  if (pendingStructs === null && pendingDs === null) return Buffer.alloc(0)
  return Buffer.concat([
    Buffer.from([1]),
    pendingStructs?.update ?? Buffer.alloc(0),
    pendingDs ?? Buffer.alloc(0),
  ])
}

function sameState(a: Map<number, number>, b: Map<number, number>): boolean {
  return a.size === b.size && [...a].every(([client, clock]) => b.get(client) === clock)
}

/**
 * [how many inputs make the page before the updates, as decimal text, those inputs, ...the updates] -> [one byte for each update:
 * what it did (`EFFECT_…`), whether the page waited for something before the updates and whether it does after them ('1' or '0'
 * each)] (protocol 4, run 2.7). An update is not an edit by itself: a client that opens a page sends the whole delete set again,
 * and what waits too, and one that lost its connection can send an edit twice.
 */
function effects([count, ...inputs]: Uint8Array[]): Uint8Array[] {
  const known = count === undefined ? NaN : Number(Buffer.from(count).toString('utf8'))
  if (!Number.isInteger(known) || known < 0 || known > inputs.length)
    throw new Error('effects needs how many inputs come before the updates')
  const updates = inputs.slice(known)
  return withReplay(inputs.slice(0, known), (doc) => {
    let added = false
    let deleted = false
    doc.on('afterTransaction', (transaction: Y.Transaction) => {
      added ||= !sameState(transaction.beforeState, transaction.afterState)
      deleted ||= transaction.deleteSet.clients.size > 0
    })
    const answer = new Uint8Array(updates.length)
    let pending = pendingOf(doc)
    const waited = pending.length > 0
    let work = 0
    updates.forEach((update, index) => {
      added = deleted = false
      Y.applyUpdate(doc, update)
      // Only something new in the document can end the waiting of something else.
      if (added) settle(doc)
      const before = pending
      pending = pendingOf(doc)
      work += pending.length
      if (work > MAX_PENDING_WORK) throw new Error('too much waits for an update that is not there')
      if (added) answer[index] = EFFECT_ADDED
      else if (deleted) answer[index] = EFFECT_ONLY_DELETED
      else if (pending.length > 0 && !pending.equals(before))
        answer[index] = Y.decodeUpdate(update).structs.some((s) => !(s instanceof Y.Skip))
          ? EFFECT_WAITING_CONTENT
          : EFFECT_WAITING_DELETIONS
      if (pending.length > 0 || before.length === 0) return
      // Nothing waits any more: what waited until now is in the document.
      for (let earlier = 0; earlier < index; earlier++) {
        if (answer[earlier] === EFFECT_WAITING_CONTENT) answer[earlier] = EFFECT_ADDED_LATER
        else if (answer[earlier] === EFFECT_WAITING_DELETIONS) answer[earlier] = EFFECT_ONLY_DELETED
      }
    })
    return [answer, utf8((waited ? '1' : '0') + (pending.length > 0 ? '1' : '0'))]
  })
}

/** Answers one request. Anything it throws becomes an error response; the sidecar keeps serving. */
export function handle(op: number, parts: Uint8Array[]): Uint8Array[] {
  switch (op) {
    case OP_PING:
      return ping()
    case OP_DIFF:
      return diff(parts)
    case OP_COMPACT:
      return compact(parts)
    case OP_FINGERPRINT:
      return fingerprintOf(parts)
    case OP_BUILD:
      return build(parts)
    case OP_REPLACE:
      return replace(parts)
    case OP_READ:
      return read(parts)
    case OP_LINKS:
      return linksOf(parts)
    case OP_EFFECTS:
      return effects(parts)
    default:
      throw new Error(`Unknown operation ${op}`)
  }
}
