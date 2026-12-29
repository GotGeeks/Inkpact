import { readFileSync } from 'node:fs'
import { describe, expect, it } from 'vitest'
import * as Y from 'yjs'
import {
  BadUpdateError,
  EFFECT_NOTHING,
  OP_COMPACT,
  OP_DIFF,
  OP_EFFECTS,
  OP_FINGERPRINT,
  OP_LINKS,
  OP_PING,
  OP_READ,
  OP_REPLACE,
  PROTOCOL_VERSION,
  handle,
} from '../src/ops.ts'
import { bytes, fingerprintOf, replayed, text, typed } from './helpers.ts'

/** Three people's worth of typing on one document: a few updates that depend on each other. */
function sampleUpdates(): Uint8Array[] {
  return typed(
    (doc) => doc.getText('t').insert(0, 'hello'),
    (doc) => doc.getText('t').insert(5, ' world'),
    (doc) => doc.getText('t').delete(0, 1),
    (doc) => doc.getMap('m').set('k', 'v'),
  )
}

/** The updates that a client holding the first `count` of them lacks. */
const stateVectorAfter = (updates: Uint8Array[], count: number) =>
  Y.encodeStateVector(replayed(updates.slice(0, count)))

describe('ping', () => {
  it('answers with the protocol version and the Yjs version', () => {
    const [protocol, yjs] = handle(OP_PING, [])

    expect(text(protocol)).toBe(PROTOCOL_VERSION)
    expect(text(yjs)).toMatch(/^13\.\d+\.\d+$/)
  })
})

describe('diff', () => {
  it('gives the full state for an empty state vector', () => {
    const updates = sampleUpdates()
    const full = replayed(updates)

    const [update, stateVector] = handle(OP_DIFF, [bytes(), ...updates])

    expect(update).toEqual(Y.encodeStateAsUpdate(full))
    expect(stateVector).toEqual(Y.encodeStateVector(full))
  })

  it('treats a state vector with no clients like an empty one', () => {
    const updates = sampleUpdates()

    const [update] = handle(OP_DIFF, [bytes(0), ...updates])

    expect(update).toEqual(Y.encodeStateAsUpdate(replayed(updates)))
  })

  it('gives what a partly synced client lacks: its state plus the diff is the whole page', () => {
    const updates = sampleUpdates()
    const client = replayed(updates.slice(0, 2))

    const [update, stateVector] = handle(OP_DIFF, [stateVectorAfter(updates, 2), ...updates])
    Y.applyUpdate(client, update!)

    expect(fingerprintOf(client)).toEqual(fingerprintOf(replayed(updates)))
    expect(stateVector).toEqual(Y.encodeStateVector(replayed(updates)))
    expect(update!.length).toBeLessThan(Y.encodeStateAsUpdate(replayed(updates)).length)
  })

  it('gives an update with nothing in it for a client that is up to date', () => {
    const updates = sampleUpdates()
    const [update] = handle(OP_DIFF, [stateVectorAfter(updates, updates.length), ...updates])

    const client = replayed(updates)
    const before = fingerprintOf(client)
    Y.applyUpdate(client, update!)

    expect(fingerprintOf(client)).toEqual(before)
  })

  it('answers an empty log with the empty state', () => {
    const [update, stateVector] = handle(OP_DIFF, [bytes()])

    expect(update).toEqual(Y.encodeStateAsUpdate(new Y.Doc()))
    expect(stateVector).toEqual(Y.encodeStateVector(new Y.Doc()))
  })

  it('refuses a request without the state vector', () => {
    expect(() => handle(OP_DIFF, [])).toThrow()
  })

  it('refuses a broken state vector', () => {
    expect(() => handle(OP_DIFF, [bytes(255, 255, 255), ...sampleUpdates()])).toThrow()
  })

  it('refuses an update that does not decode', () => {
    expect(() => handle(OP_DIFF, [bytes(), bytes(255, 255, 255, 255)])).toThrow()
  })
})

describe('compact', () => {
  it('gives the state, its state vector, equal fingerprints and the text', () => {
    const updates = sampleUpdates()
    const full = replayed(updates)

    const [state, stateVector, replayFingerprint, stateFingerprint, plain] = handle(
      OP_COMPACT,
      updates,
    )

    expect(state).toEqual(Y.encodeStateAsUpdate(full))
    expect(stateVector).toEqual(Y.encodeStateVector(full))
    expect(replayFingerprint).toEqual(fingerprintOf(full))
    expect(stateFingerprint).toEqual(replayFingerprint)
    expect(text(plain)).toBe('')
  })

  it('takes a snapshot first and updates that overlap it', () => {
    const updates = sampleUpdates()
    const [snapshot] = handle(OP_COMPACT, updates.slice(0, 3))

    const [state, , replayFingerprint] = handle(OP_COMPACT, [snapshot!, ...updates.slice(1)])

    expect(replayFingerprint).toEqual(fingerprintOf(replayed(updates)))
    expect(state).toEqual(Y.encodeStateAsUpdate(replayed(updates)))
  })

  it('changes nothing when it compacts its own output', () => {
    const [state, stateVector, replayFingerprint] = handle(OP_COMPACT, sampleUpdates())

    const [again, againVector, againFingerprint] = handle(OP_COMPACT, [state!])

    expect(again).toEqual(state)
    expect(againVector).toEqual(stateVector)
    expect(againFingerprint).toEqual(replayFingerprint)
  })

  it('compacts nothing into the empty document', () => {
    const [state, stateVector, replayFingerprint, stateFingerprint, plain] = handle(OP_COMPACT, [])

    expect(state).toEqual(Y.encodeStateAsUpdate(new Y.Doc()))
    expect(stateVector).toEqual(Y.encodeStateVector(new Y.Doc()))
    expect(replayFingerprint).toEqual(stateFingerprint)
    expect(text(plain)).toBe('')
  })

  it('extracts the text of an editor document', () => {
    const updates = typed((doc) => {
      const paragraph = new Y.XmlElement('paragraph')
      doc.getXmlFragment('default').insert(0, [paragraph])
      const content = new Y.XmlText()
      paragraph.insert(0, [content])
      content.insert(0, 'search me')
    })

    const parts = handle(OP_COMPACT, updates)

    expect(text(parts[4])).toBe('search me')
  })

  it('applies updates whose dependencies arrive later', () => {
    const updates = sampleUpdates()

    const [, , shuffledFingerprint] = handle(OP_COMPACT, [...updates].reverse())

    expect(shuffledFingerprint).toEqual(fingerprintOf(replayed(updates)))
  })

  it('refuses an update that does not decode', () => {
    expect(() => handle(OP_COMPACT, [...sampleUpdates(), bytes(255, 255, 255, 255)])).toThrow()
  })
})

describe('fingerprint', () => {
  it('is the fingerprint of the replay', () => {
    const updates = sampleUpdates()

    expect(handle(OP_FINGERPRINT, updates)).toEqual([fingerprintOf(replayed(updates))])
  })

  it('changes when an update is missing', () => {
    const updates = sampleUpdates()

    expect(handle(OP_FINGERPRINT, updates.slice(0, -1))).not.toEqual(
      handle(OP_FINGERPRINT, updates),
    )
  })

  it('sees a deletion that the text does not show', () => {
    const updates = typed(
      (doc) => doc.getText('t').insert(0, 'ab'),
      (doc) => doc.getText('t').delete(1, 1),
    )

    expect(handle(OP_FINGERPRINT, updates)).not.toEqual(handle(OP_FINGERPRINT, updates.slice(0, 1)))
  })
})

/** What `handle` throws, so a test can look at it. */
function thrown(run: () => unknown): unknown {
  try {
    run()
  } catch (error) {
    return error
  }
  throw new Error('it did not throw')
}

describe('a bad update (run 2.2b)', () => {
  const garbage = () => bytes(255, 255, 255, 255)
  // Cut short: a valid update that ends before its structs do.
  const cutShort = () => sampleUpdates()[1]!.slice(0, 4)

  it.each([
    ['at the start', (good: Uint8Array[]) => [garbage(), ...good], 0],
    ['in the middle', (good: Uint8Array[]) => [good[0]!, garbage(), ...good.slice(1)], 1],
    ['at the end', (good: Uint8Array[]) => [...good, garbage()], 4],
    ['cut short', (good: Uint8Array[]) => [good[0]!, cutShort(), ...good.slice(2)], 1],
  ])('compact names it %s', (_where, inputs, index) => {
    const error = thrown(() => handle(OP_COMPACT, inputs(sampleUpdates())))

    expect(error).toBeInstanceOf(BadUpdateError)
    expect((error as BadUpdateError).indexes).toEqual([index])
  })

  it('counts the position among the updates, after the state vector or the content', () => {
    const good = sampleUpdates()
    const empty = new Uint8Array()

    const diff = thrown(() => handle(OP_DIFF, [empty, good[0]!, garbage()]))
    const replace = thrown(() =>
      handle(OP_REPLACE, [Buffer.from('{"type":"doc"}'), good[0]!, garbage()]),
    )

    expect((diff as BadUpdateError).indexes).toEqual([1])
    expect((replace as BadUpdateError).indexes).toEqual([1])
  })

  it.each([
    ['fingerprint', OP_FINGERPRINT],
    ['read', OP_READ],
    ['links', OP_LINKS],
  ])('%s names it too', (_name, op) => {
    const error = thrown(() => handle(op, [...sampleUpdates(), garbage()]))

    expect(error).toBeInstanceOf(BadUpdateError)
    expect((error as BadUpdateError).indexes).toEqual([4])
  })

  it('names every one of several, in order, in one pass', () => {
    const good = sampleUpdates()

    const error = thrown(() =>
      handle(OP_COMPACT, [garbage(), good[0]!, garbage(), good[1]!, garbage()]),
    )

    expect((error as BadUpdateError).indexes).toEqual([0, 2, 4])
  })

  it('is not what a broken state vector is: that stays a plain error', () => {
    const error = thrown(() => handle(OP_DIFF, [bytes(255, 255, 255), ...sampleUpdates()]))

    expect(error).not.toBeInstanceOf(BadUpdateError)
  })
})

describe('an unknown operation', () => {
  it('is refused', () => {
    expect(() => handle(42, [])).toThrow(/Unknown operation 42/)
  })
})

// Shared with the server's contract tests, which check the same fingerprint through the real process.
const repro = JSON.parse(
  readFileSync(
    new URL(
      '../../tests/Inkpact.Api.Tests/Fixtures/yjs/yjs-one-transaction-repro.json',
      import.meta.url,
    ),
    'utf8',
  ),
) as { snapshot: string; updates: string[]; fingerprint: string; oneTransactionFingerprint: string }

describe('the one-transaction finding of run 0.5', () => {
  const inputs = [repro.snapshot, ...repro.updates].map(
    (value) => new Uint8Array(Buffer.from(value, 'base64')),
  )
  const base64 = (bytes: Uint8Array | undefined) => Buffer.from(bytes ?? []).toString('base64')

  it('keeps the deletion that every browser has, by applying one update at a time', () => {
    const [, , replayFingerprint, stateFingerprint] = handle(OP_COMPACT, inputs)

    expect(base64(replayFingerprint)).toBe(repro.fingerprint)
    expect(base64(stateFingerprint)).toBe(repro.fingerprint)
  })

  it('pins the Yjs behaviour that makes this necessary: one transaction ends up with another delete set', () => {
    const doc = new Y.Doc()
    Y.transact(doc, () => inputs.forEach((update) => Y.applyUpdate(doc, update)))

    expect(base64(fingerprintOf(doc))).toBe(repro.oneTransactionFingerprint)
    expect(repro.oneTransactionFingerprint).not.toBe(repro.fingerprint)
  })
})

/**
 * An edit that waited, and could be placed once what it needs was there. Yjs notes for all that waits together which update to
 * wait for. When an edit waits for the start of what someone typed, and the end of that waits too, it only notes the part
 * between them, and does not try again when the start arrives. It took a page of the history's property test to find this.
 */
describe('an edit that no longer has to wait', () => {
  /** What Ann and Ben type in the text of a page. Ben's second edit is inside Ann's first. */
  function annAndBen() {
    const page = client(1)
    page.getText('t').insert(0, 'page')
    const start = Y.encodeStateAsUpdate(page)
    const ann = client(10, start)
    const ben = client(20, start)
    const [anns, bens] = [recorded(ann), recorded(ben)]
    ben.getText('t').insert(4, '!')
    ann.getText('t').insert(0, 'abc')
    Y.applyUpdate(ben, anns[0]!, 'remote')
    ben.getText('t').insert(1, 'BEN')
    ann.getText('t').insert(3, 'def')
    ann.getText('t').insert(6, 'ghi')
    return { start, ann: anns, ben: bens }
  }

  function client(id: number, start?: Uint8Array): Y.Doc {
    const doc = new Y.Doc()
    doc.clientID = id
    if (start !== undefined) Y.applyUpdate(doc, start, 'remote')
    return doc
  }

  function recorded(doc: Y.Doc): Uint8Array[] {
    const updates: Uint8Array[] = []
    doc.on('update', (update: Uint8Array, origin: unknown) => {
      if (origin !== 'remote') updates.push(update)
    })
    return updates
  }

  /** The same numbers for the same seed on every machine (mulberry32, as in `scripts/edit-stream.ts`). */
  function randomOf(seed: number): () => number {
    let state = seed
    return () => {
      state = (state + 0x6d2b79f5) >>> 0
      let t = state
      t = Math.imul(t ^ (t >>> 15), t | 1)
      t ^= t + Math.imul(t ^ (t >>> 7), t | 61)
      return ((t ^ (t >>> 14)) >>> 0) / 4294967296
    }
  }

  const { start, ann, ben } = annAndBen()
  /** Ann's second edit never comes, so her third goes on waiting. Ben's second needs only her first, which comes last. */
  const inputs = [ben[0]!, ben[1]!, ann[2]!, start, ann[0]!]

  it('pins the Yjs behaviour that makes this necessary: it goes on waiting', () => {
    expect(replayed(inputs).getText('t').toString()).toBe('abcpage!')
    expect(
      replayed([Y.encodeStateAsUpdate(replayed(inputs))])
        .getText('t')
        .toString(),
    ).toBe('aBENbcpage!')
  })

  it('is in the state and in both fingerprints of a compaction', () => {
    const [state, stateVector, replayFingerprint, stateFingerprint] = handle(OP_COMPACT, inputs)

    expect(replayFingerprint).toEqual(stateFingerprint)
    expect(handle(OP_FINGERPRINT, inputs)[0]).toEqual(stateFingerprint)
    expect(stateVector).toEqual(Y.encodeStateVector(replayed([state!])))
    expect(replayed([state!]).getText('t').toString()).toBe('aBENbcpage!')
  })

  it('goes to a client that has everything but that edit', () => {
    const browser = replayed(inputs)

    const [update] = handle(OP_DIFF, [Y.encodeStateVector(browser), ...inputs])
    Y.applyUpdate(browser, update!)

    expect(browser.getText('t').toString()).toBe('aBENbcpage!')
  })

  it('leaves what still waits waiting, until the missing edit comes', () => {
    const [state] = handle(OP_COMPACT, inputs)

    expect(replayed([state!]).store.pendingStructs).not.toBeNull()
    expect(replayed([state!, ann[1]!]).getText('t').toString()).toBe('aBENbcdefghipage!')
  })

  it('is no news when it is sent again', () => {
    const [each, waiting] = handle(OP_EFFECTS, [Buffer.from('0'), ...inputs, ben[1]!])

    expect([...each!].at(-1)).toBe(EFFECT_NOTHING)
    expect(text(waiting)).toBe('01')
  })

  it('makes the order no matter: any order, with any edits missing, compacts to one that reads back', () => {
    for (let seed = 1; seed <= 400; seed++) {
      const random = randomOf(seed)
      const people = [0, 1, 2].map((i) => client(100 + i, start))
      const outboxes = people.map(recorded)
      const all: Uint8Array[] = [start]
      for (let step = 0; step < 24; step++) {
        const at = Math.floor(random() * people.length)
        const typing = people[at]!.getText('t')
        const where = Math.floor(random() * (typing.length + 1))
        if (random() < 0.25 && typing.length - where > 2) typing.delete(where, 2)
        else typing.insert(where, 'abcdef'.slice(0, 1 + Math.floor(random() * 5)))
        for (const update of outboxes[at]!.splice(0)) {
          all.push(update)
          for (const other of people)
            if (other !== people[at] && random() < 0.6) Y.applyUpdate(other, update, 'remote')
        }
      }
      const kept = all.filter(() => random() < 0.85)
      const shuffled = (items: Uint8Array[]) =>
        items
          .map((item) => ({ item, key: random() }))
          .sort((a, b) => a.key - b.key)
          .map(({ item }) => item)

      const [state, , replayFingerprint, stateFingerprint] = handle(OP_COMPACT, shuffled(kept))
      expect(replayFingerprint, `seed ${seed}`).toEqual(stateFingerprint)
      expect(handle(OP_FINGERPRINT, shuffled(kept))[0], `seed ${seed}`).toEqual(stateFingerprint)
      // Compacted in the middle, as a page is, it ends the same.
      const [first] = handle(OP_COMPACT, kept.slice(0, 10))
      expect(handle(OP_FINGERPRINT, [first!, ...kept.slice(10)])[0], `seed ${seed}`).toEqual(
        stateFingerprint,
      )
      expect(handle(OP_FINGERPRINT, [state!, ...shuffled(all)])[0], `seed ${seed}`).toEqual(
        handle(OP_FINGERPRINT, all)[0],
      )
    }
  })
})

describe('effects', () => {
  const NOTHING = 0
  const ADDED = 1
  const ONLY_DELETED = 2
  const WAITING_CONTENT = 3
  const WAITING_DELETIONS = 4
  const ADDED_LATER = 5
  const effects = (state: Uint8Array, ...updates: Uint8Array[]) => {
    const [each, waiting] = handle(OP_EFFECTS, [Buffer.from('1'), state, ...updates])
    return { each: [...each!], waiting: text(waiting) }
  }
  const empty = Y.encodeStateAsUpdate(new Y.Doc())

  it('tells content from deletions', () => {
    const [hello, world, deletion, map] = sampleUpdates()

    expect(effects(empty, hello!, world!, deletion!, map!)).toEqual({
      each: [ADDED, ADDED, ONLY_DELETED, ADDED],
      waiting: '00',
    })
  })

  it('sees nothing in an update sent twice, or in the deletions a client sends when it opens a page', () => {
    const updates = sampleUpdates()
    const page = replayed(updates)
    const opened = Y.encodeStateAsUpdate(page, Y.encodeStateVector(page))
    expect(opened.length).toBeGreaterThan(2)

    expect(effects(Y.encodeStateAsUpdate(page), opened, updates[1]!)).toEqual({
      each: [NOTHING, NOTHING],
      waiting: '00',
    })
    // Also when the deletion itself is one of the updates before it.
    expect(effects(empty, ...updates, opened).each.at(-1)).toBe(NOTHING)
  })

  it('counts what waited once the update it needed is there, and says so while it is not', () => {
    const [hello, world, deletion] = sampleUpdates()

    expect(effects(empty, world!, deletion!)).toEqual({
      each: [WAITING_CONTENT, WAITING_DELETIONS],
      waiting: '01',
    })
    expect(effects(empty, world!, deletion!, hello!)).toEqual({
      each: [ADDED_LATER, ONLY_DELETED, ADDED],
      waiting: '00',
    })
  })

  it('knows that the state it starts from waits already', () => {
    const [hello, world] = sampleUpdates()
    const waiting = Y.encodeStateAsUpdate(replayed([world!]))

    expect(effects(waiting)).toEqual({ each: [], waiting: '11' })
    expect(effects(waiting, world!)).toEqual({ each: [NOTHING], waiting: '11' })
    expect(effects(waiting, hello!)).toEqual({ each: [ADDED], waiting: '10' })
  })

  it('takes several inputs as the page before the updates, or none', () => {
    const [hello, world, deletion] = sampleUpdates()

    expect([...handle(OP_EFFECTS, [Buffer.from('2'), hello!, world!, deletion!])[0]!]).toEqual([
      ONLY_DELETED,
    ])
    expect([...handle(OP_EFFECTS, [Buffer.from('0'), hello!])[0]!]).toEqual([ADDED])
  })

  it('gives up when a great many updates wait', () => {
    const [, ...waiting] = typed(
      ...Array.from({ length: 1200 }, () => (doc: Y.Doc) => {
        doc.getText('t').insert(0, 'x'.repeat(1000))
      }),
    )

    expect(() => effects(empty, ...waiting)).toThrow('too much waits')
  })

  it('refuses a count that does not fit', () => {
    for (const parts of [[], [Buffer.from('2'), empty], [Buffer.from('x'), empty]])
      expect(() => handle(OP_EFFECTS, parts)).toThrow('effects needs how many')
  })
})
