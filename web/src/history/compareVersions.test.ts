import { getSchema, type JSONContent } from '@tiptap/core'
import { Fragment, type Node as ProseMirrorNode } from '@tiptap/pm/model'
import { describe, expect, it, vi } from 'vitest'
import { createExtensions } from '../editor/extensions'
import { compareVersions, type Change, type Comparison } from './compareVersions'

const schema = getSchema(createExtensions({ placeholder: '', checkboxLabel: () => '' }))

const node = (
  type: string,
  content?: JSONContent[],
  attrs?: JSONContent['attrs'],
): JSONContent => ({
  type,
  ...(attrs ? { attrs } : {}),
  ...(content && content.length > 0 ? { content } : {}),
})
const words = (text: string, ...marks: string[]): JSONContent => ({
  type: 'text',
  text,
  ...(marks.length > 0 ? { marks: marks.map((type) => ({ type })) } : {}),
})
const p = (...content: (string | JSONContent)[]) =>
  node(
    'paragraph',
    content.map((part) => (typeof part === 'string' ? words(part) : part)),
  )
const item = (...content: JSONContent[]) => node('listItem', content)
const list = (...items: JSONContent[]) => node('bulletList', items)
const task = (checked: boolean, ...content: JSONContent[]) => node('taskItem', content, { checked })
const picture = (id: string) => node('image', undefined, { attachmentId: id, alt: 'A picture' })
const table = (...cells: string[]) =>
  node('table', [
    node(
      'tableRow',
      cells.map((text) => node('tableCell', [p(text)])),
    ),
  ])

function docOf(...content: JSONContent[]): ProseMirrorNode {
  const doc = schema.nodeFromJSON(node('doc', content))
  doc.check()
  return doc
}

function compare(older: JSONContent[], newer: JSONContent[]): Comparison {
  const result = compareVersions(docOf(...older), docOf(...newer))
  expect(result).not.toBeNull()
  result!.doc.check()
  return result!
}

/** The changes as the text they cover: `-` removed, `+` added, `~` formatting, `!` something else about the block; a whole block in brackets. */
function read({ doc, changes }: Comparison): string[] {
  return changes.map((change) => {
    const text = doc.textBetween(change.from, change.to, '|', (leaf) => `<${leaf.type.name}>`)
    switch (change.kind) {
      case 'added':
      case 'removed': {
        const sign = change.kind === 'added' ? '+' : '-'
        return sign + (change.block ? `[${text}]` : text)
      }
      case 'formatting':
        return `~[${text}]`
      case 'attributes':
        return `![${text}]`
    }
  })
}

/** The document as it was on one side: without what the other side alone has. */
function side({ doc, changes }: Comparison, which: 'older' | 'newer'): ProseMirrorNode {
  const hidden = which === 'older' ? 'added' : 'removed'
  const at = (kind: Change['kind'], from: number, to: number) =>
    changes.find((c) => c.kind === kind && c.from <= from && c.to >= to)
  const exactly = (kind: Change['kind'], from: number, to: number) =>
    changes.find((c) => c.kind === kind && c.from === from && c.to === to)

  function rebuild(parent: ProseMirrorNode, start: number): Fragment {
    const kept: ProseMirrorNode[] = []
    parent.forEach((child, offset) => {
      const from = start + offset
      if (child.isText) {
        // One text node can be partly changed: two words with the same formatting were joined.
        for (let i = 0; i < child.nodeSize; i++)
          if (!at(hidden, from + i, from + i + 1)) kept.push(child.cut(i, i + 1))
        return
      }
      const to = from + child.nodeSize
      if (at(hidden, from, to)) return
      const formatting = exactly('formatting', from, to)
      if (which === 'older' && formatting?.kind === 'formatting') {
        kept.push(formatting.before)
        return
      }
      const attributes = exactly('attributes', from, to)
      const shape =
        which === 'older' && attributes?.kind === 'attributes' ? attributes.before : child
      kept.push(shape.copy(rebuild(child, from + 1)))
    })
    return Fragment.fromArray(kept)
  }
  return doc.copy(rebuild(doc, 0))
}

describe('compareVersions', () => {
  it('finds nothing in two versions that are the same', () => {
    const content = [p('One'), list(item(p('Two')))]
    const result = compare(content, content)

    expect(result.changes).toEqual([])
    expect(result.doc.eq(docOf(...content))).toBe(true)
  })

  it('marks blocks that came and went, a removed one in its old place', () => {
    const before = [p('One'), p('Gone for good'), p('Three')]
    const after = [p('One'), p('Three'), p('Brand new')]
    const result = compare(before, after)

    expect(read(result)).toEqual(['-[Gone for good]', '+[Brand new]'])
    expect(result.doc.textBetween(0, result.doc.content.size, '|')).toBe(
      'One|Gone for good|Three|Brand new',
    )
  })

  it('marks the words that changed in a paragraph, and leaves the rest alone', () => {
    const result = compare(
      [p('Buy milk and bread at the market')],
      [p('Buy oat milk and cheese at the market')],
    )

    expect(read(result)).toEqual(['+oat ', '-bread', '+cheese'])
  })

  it('takes words that follow each other as one change, with the spaces between them', () => {
    const result = compare(
      [p('We meet on Monday morning early in the big hall')],
      [p('We meet on Friday evening late in the big hall')],
    )

    expect(read(result)).toEqual(['-Monday morning early', '+Friday evening late'])
  })

  it('keeps whole characters: an emoji of several parts, letters with marks, words without spaces between them', () => {
    const result = compare([p('Fijn 👩‍💻 één weekend samen')], [p('Fijn 👨‍👩‍👧 één weekend samen')])

    expect(read(result)).toEqual(['-👩‍💻', '+👨‍👩‍👧'])
  })

  it('takes a paragraph with nothing in common as another one', () => {
    expect(read(compare([p('Call the plumber')], [p('Notes from holiday')]))).toEqual([
      '-[Call the plumber]',
      '+[Notes from holiday]',
    ])
  })

  it('marks only the words when an empty paragraph was written in', () => {
    expect(read(compare([p()], [p('Hello')]))).toEqual(['+Hello'])
  })

  it('says that only the formatting changed: bold, a heading, a link', () => {
    const link = (href: string) => ({
      ...words('here'),
      marks: [{ type: 'link', attrs: { href } }],
    })
    const result = compare(
      [p('Very important'), p('A title'), p(link('https://a.example'))],
      [
        p('Very ', words('important', 'bold')),
        node('heading', [words('A title')], { level: 2 }),
        p(link('https://b.example')),
      ],
    )

    expect(read(result)).toEqual(['~[Very important]', '~[A title]', '~[here]'])
  })

  it('marks a word that also got other formatting, when other words changed', () => {
    const result = compare(
      [p('Please bring the blue folder today')],
      [p('Please bring the ', words('blue', 'bold'), ' folder tomorrow')],
    )

    expect(read(result)).toEqual(['-blue', '+blue', '-today', '+tomorrow'])
  })

  it('looks into lists, quotes and lists in lists', () => {
    const before = [
      list(item(p('Fruit'), list(item(p('Apples')), item(p('Pears')))), item(p('Bread'))),
      node('blockquote', [p('A quote of some length')]),
    ]
    const after = [
      list(item(p('Fruit'), list(item(p('Apples')), item(p('Plums')))), item(p('Bread'))),
      node('blockquote', [p('A quote of great length')]),
    ]

    expect(read(compare(before, after))).toEqual(['-[Pears]', '+[Plums]', '-some', '+great'])
  })

  it('shows a paragraph that moved as removed in one place and added in the other', () => {
    expect(
      read(
        compare(
          [p('One here'), p('Two there'), p('Three')],
          [p('Two there'), p('Three'), p('One here')],
        ),
      ),
    ).toEqual(['-[One here]', '+[One here]'])
  })

  it('tells that a to-do was ticked, apart from its words', () => {
    const before = [node('taskList', [task(false, p('Water the plants')), task(false, p('Sleep'))])]
    const after = [
      node('taskList', [task(true, p('Water all the plants')), task(false, p('Sleep'))]),
    ]
    const result = compare(before, after)

    expect(read(result)).toEqual(['![Water all the plants]', '+all '])
    const change = result.changes[0]!
    expect(change.kind === 'attributes' && change.before.attrs.checked).toBe(false)
    expect(result.doc.nodeAt(change.from)!.attrs.checked).toBe(true)
  })

  it('takes a picture, a file in the text, and a table as changed as a whole', () => {
    const file = (id: string) =>
      node('attachment', undefined, { attachmentId: id, fileName: 'plan.pdf' })
    const result = compare(
      [picture('a'), p('See this ', file('a'), ' for all the details'), table('One', 'Two')],
      [picture('b'), p('See this ', file('b'), ' for all the details'), table('One', 'Three')],
    )

    expect(read(result)).toEqual([
      '-[<image>]',
      '+[<image>]',
      '-<attachment>',
      '+<attachment>',
      '-[One|Two]',
      '+[One|Three]',
    ])
  })

  it('marks words inside a block of code, which takes no formatting', () => {
    const code = (text: string) => node('codeBlock', [words(text)])

    expect(read(compare([code('let a = 1\nlet b = 2')], [code('let a = 1\nlet b = 3')]))).toEqual([
      '-2',
      '+3',
    ])
  })

  it('gives up on versions that are too large, but not on a large page with a small change', () => {
    const many = (prefix: string) => Array.from({ length: 3000 }, (_, i) => p(`${prefix} ${i}`))
    expect(compareVersions(docOf(...many('a')), docOf(...many('b')))).toBeNull()

    const page = many('line')
    const changed = [...page.slice(0, 1500), p('Something new'), ...page.slice(1500)]
    expect(read(compare(page, changed))).toEqual(['+[Something new]'])
  })

  it('shows a very long paragraph as replaced when its words are too many to compare', () => {
    const long = (word: string) =>
      p(Array.from({ length: 60 }, (_, i) => `${word}${i} same`).join(' '))
    const result = compareVersions(docOf(long('a')), docOf(long('b')), 20_000)

    expect(result!.changes.map((change) => change.kind)).toEqual(['removed', 'added'])
    expect(result!.changes.every((change) => 'block' in change && change.block)).toBe(true)
  })

  it('does not split a text that is too long into words, which would hold up the page', () => {
    const log = 'a line of a log that someone pasted; '.repeat(10_000)
    const segment = vi.spyOn(Intl.Segmenter.prototype, 'segment')
    const result = compareVersions(docOf(p(`first ${log}`)), docOf(p(`other ${log}`)))

    expect(result!.changes.map((change) => change.kind)).toEqual(['removed', 'added'])
    expect(segment).not.toHaveBeenCalled()
    segment.mockRestore()
  })

  describe('over random documents', () => {
    /** mulberry32: the same documents for the same seed. */
    function random(seed: number) {
      let state = seed >>> 0
      const next = () => {
        state = (state + 0x6d2b79f5) >>> 0
        let t = state
        t = Math.imul(t ^ (t >>> 15), t | 1)
        t ^= t + Math.imul(t ^ (t >>> 7), t | 61)
        return ((t ^ (t >>> 14)) >>> 0) / 4294967296
      }
      return {
        chance: (share: number) => next() < share,
        below: (n: number) => Math.floor(next() * n),
        pick: <T>(from: readonly T[]) => from[Math.floor(next() * from.length)]!,
      }
    }
    type Random = ReturnType<typeof random>

    const VOCABULARY = [
      'kaas',
      'appel',
      'thee',
      'één',
      '日本語',
      '👩‍💻',
      '-',
      'and',
      'the',
      'plan',
      'x',
    ]
    const some = <T>(r: Random, most: number, make: () => T, least = 0) =>
      Array.from({ length: least + r.below(most - least + 1) }, make)

    const inline = (r: Random): JSONContent[] =>
      some(r, 5, () => {
        if (r.chance(0.08)) return node('hardBreak')
        if (r.chance(0.08))
          return node('attachment', undefined, { attachmentId: r.pick(['a', 'b']) })
        const text = some(r, 4, () => r.pick(VOCABULARY), 1).join(r.pick([' ', ' ', ', ', '']))
        const marks = ['bold', 'italic', 'strike'].filter(() => r.chance(0.12))
        return words(`${text}${r.pick([' ', ''])}`, ...(r.chance(0.05) ? ['code'] : marks))
      })
    function block(r: Random, depth = 0): JSONContent {
      const inner = () => [
        node('paragraph', inline(r)),
        ...(depth < 2 && r.chance(0.3) ? [block(r, depth + 1)] : []),
      ]
      const roll = r.below(depth < 2 ? 12 : 6)
      if (roll < 4) return node('paragraph', inline(r))
      if (roll === 4) return node('heading', inline(r), { level: 1 + r.below(3) })
      if (roll === 5) return r.pick([node('horizontalRule'), picture(r.pick(['a', 'b']))])
      if (roll === 6)
        return node('codeBlock', [words(some(r, 5, () => r.pick(VOCABULARY), 1).join(' '))])
      if (roll === 7) return table(r.pick(VOCABULARY), r.pick(VOCABULARY))
      if (roll === 8)
        return node(
          'blockquote',
          some(r, 2, () => block(r, depth + 1), 1),
        )
      if (roll === 9)
        return node(
          'taskList',
          some(r, 3, () => task(r.chance(0.5), ...inner()), 1),
        )
      const items = some(r, 3, () => item(...inner()), 1)
      return roll === 10 ? list(...items) : node('orderedList', items, { start: 1 + r.below(2) })
    }

    /** An edited copy: blocks and words go, come, change, move and change their formatting. */
    function edit(r: Random, content: JSONContent[]): JSONContent[] {
      const edited: JSONContent[] = []
      for (const child of content) {
        if (r.chance(0.08)) continue
        if (r.chance(0.08)) edited.push(block(r, 1))
        const inner = child.content
        const isText = ['paragraph', 'heading', 'codeBlock'].includes(child.type!)
        if (child.type === 'table' || !inner || r.chance(0.5)) edited.push(child)
        else if (child.type === 'codeBlock')
          edited.push({ ...child, content: [words(`${inner[0]!.text} ${r.pick(VOCABULARY)}`)] })
        else if (isText)
          edited.push({
            ...child,
            content: inner.flatMap((part) => {
              if (r.chance(0.1)) return []
              if (r.chance(0.1)) return [part, words(` ${r.pick(VOCABULARY)}`)]
              return r.chance(0.1) && part.type === 'text' ? [words(part.text!, 'bold')] : [part]
            }),
          })
        else if (['listItem', 'taskItem'].includes(child.type!))
          edited.push({
            ...child,
            ...(child.attrs ? { attrs: { ...child.attrs, checked: r.chance(0.5) } } : {}),
            // An item starts with a paragraph, and stays one.
            content: [inner[0]!, ...edit(r, inner.slice(1))],
          })
        else if (child.type === 'blockquote') {
          const quoted = edit(r, inner)
          if (quoted.length > 0) edited.push({ ...child, content: quoted })
        } else edited.push({ ...child, content: inner.map((one) => editItem(r, one)) })
      }
      if (edited.length > 1 && r.chance(0.1))
        edited.push(edited.splice(r.below(edited.length), 1)[0]!)
      return edited
    }
    const editItem = (r: Random, one: JSONContent): JSONContent => ({
      ...one,
      ...(one.type === 'taskItem' && r.chance(0.3) ? { attrs: { checked: r.chance(0.5) } } : {}),
      content: [
        edit(r, [one.content![0]!]).find((part) => part.type === 'paragraph') ?? p(),
        ...one.content!.slice(1),
      ],
    })

    it('gives the newer version without the removed parts, and the older one without the added parts', () => {
      const seen = new Map<string, number>()
      for (let seed = 1; seed <= 4000; seed++) {
        const r = random(seed)
        const before = some(r, 6, () => block(r), 1)
        const after = r.chance(0.15) ? some(r, 6, () => block(r), 1) : edit(r, before)
        const older = docOf(...before)
        const newer = docOf(...(after.length > 0 ? after : [p()]))
        const result = compareVersions(older, newer)!

        result.doc.check()
        expect(side(result, 'newer').toJSON(), `newer, seed ${seed}`).toEqual(newer.toJSON())
        expect(side(result, 'older').toJSON(), `older, seed ${seed}`).toEqual(older.toJSON())
        expect(result.changes.length === 0, `changes, seed ${seed}`).toBe(older.eq(newer))
        for (const change of result.changes) {
          const kind = 'block' in change && change.block ? `${change.kind} block` : change.kind
          seen.set(kind, (seen.get(kind) ?? 0) + 1)
        }
      }
      // Each kind really happened, or this proves nothing about it.
      for (const kind of [
        'added',
        'removed',
        'added block',
        'removed block',
        'formatting',
        'attributes',
      ])
        expect(seen.get(kind) ?? 0, kind).toBeGreaterThan(100)
    })
  })
})
