import type { Editor } from '@tiptap/core'
import { afterEach, describe, expect, it } from 'vitest'
import { pressKey, typeText } from '../testing/editor'
import { FakeSyncHub, type HubMode } from '../testing/fakeSyncHub'
import { at, changes, everybodyLeaves, html, person, settle, type } from '../testing/people'

afterEach(everybodyLeaves)

async function two(page: string, mode: HubMode = 'diff') {
  const hub = new FakeSyncHub()
  hub.mode = mode
  const typist = await person(hub)
  typist.editor.commands.setContent(page)
  await settle()
  return { hub, typist, changer: await person(hub) }
}

const selected = ({ state }: Editor) =>
  state.doc.textBetween(state.selection.from, state.selection.to, '|')

/** Every change that leaves the text of the block in the page. */
const kept = changes.filter(({ name }) => name !== 'is deleted')

describe('the caret, when somebody else changes the block it is in', () => {
  it.each(kept)('stays behind the same character when the block $name', async (c) => {
    const { typist, changer } = await two(c.page)
    typist.editor.commands.setTextSelection(at(typist.editor, 'one', 'end'))
    c.change(changer.editor)
    await settle()
    typeText(typist.editor, ' and more')
    await settle()
    for (const each of [typist, changer]) expect(html(each.editor)).toBe(c.result)
  })

  it.each(kept)('stays at the end of the line when the block $name', async (c) => {
    const { typist, changer } = await two(c.page)
    typist.editor.commands.setTextSelection(at(typist.editor, 'two', 'end'))
    c.change(changer.editor)
    await settle()
    typeText(typist.editor, '!')
    expect(html(typist.editor)).toBe(c.result.replace('one and more two', 'one two!'))
  })

  it.each(kept)('stays at the start of the line when the block $name', async (c) => {
    const { typist, changer } = await two(c.page)
    typist.editor.commands.setTextSelection(at(typist.editor, 'one'))
    c.change(changer.editor)
    await settle()
    typeText(typist.editor, '!')
    expect(html(typist.editor)).toBe(c.result.replace('one and more two', '!one two'))
  })

  it.each(kept)(
    'stays behind what was typed at the same moment when the block $name',
    async (c) => {
      const { typist, changer } = await two(c.page)
      type(typist.editor, at(typist.editor, 'one', 'end'), ' and')
      c.change(changer.editor)
      await settle()
      typeText(typist.editor, ' more')
      await settle()
      for (const each of [typist, changer]) expect(html(each.editor)).toBe(c.result)
    },
  )

  it.each(kept)('keeps a selection when the block $name', async (c) => {
    const { typist, changer } = await two(c.page)
    typist.editor.commands.setTextSelection({
      from: at(typist.editor, 'one') + 1,
      to: at(typist.editor, 'two') + 2,
    })
    c.change(changer.editor)
    await settle()
    expect(selected(typist.editor)).toBe('ne tw')
  })

  it.each(['diff', 'log'] as HubMode[])(
    'stays behind the same character when it was changed while this device had no connection (%s mode)',
    async (mode) => {
      for (const c of kept) {
        const { typist, changer } = await two(c.page, mode)
        typist.editor.commands.setTextSelection(at(typist.editor, 'one', 'end'))
        typist.leave()
        c.change(changer.editor)
        await settle()
        await typist.comeBack()
        typeText(typist.editor, ' and more')
        expect(html(typist.editor), c.name).toBe(c.result)
      }
    },
  )

  it('stays in an empty line', async () => {
    const { typist, changer } = await two('<p>before</p><p></p><p>after</p>')
    typist.editor.commands.setTextSelection(9)
    changer.editor.chain().setTextSelection(9).setHeading({ level: 2 }).run()
    await settle()
    typeText(typist.editor, 'new')
    expect(html(typist.editor)).toBe('<p>before</p><h2>new</h2><p>after</p>')
  })

  it('stays in an empty line that somebody else changes while the first letters are typed in it', async () => {
    const { typist, changer } = await two('<p>before</p><p></p><p>after</p>')
    type(typist.editor, 9, 'new')
    changer.editor.chain().setTextSelection(9).setHeading({ level: 2 }).run()
    await settle()
    typeText(typist.editor, ' text')
    await settle()
    for (const each of [typist, changer])
      expect(html(each.editor)).toBe('<p>before</p><h2>new text</h2><p>after</p>')
  })

  it('stays behind the same character when they typed on in the block as well', async () => {
    const { typist, changer } = await two('<p>one two</p><p>after</p>')
    typist.editor.commands.setTextSelection(at(typist.editor, 'two', 'end'))
    typist.leave()
    changer.editor.chain().setTextSelection(1).setHeading({ level: 1 }).run()
    type(changer.editor, at(changer.editor, 'two', 'end'), ' three')
    await settle()
    await typist.comeBack()
    typeText(typist.editor, '!')
    expect(html(typist.editor)).toBe('<h1>one two! three</h1><p>after</p>')
  })

  it('goes along with text that is put back in a paragraph of its own', async () => {
    const { typist, changer } = await two('<p>zero</p><p>one two</p><p>after</p>')
    type(typist.editor, at(typist.editor, 'two', 'end'), ' three')
    const start = at(changer.editor, 'one') - 1
    changer.editor.commands.deleteRange({ from: start, to: start + 9 })
    await settle()
    typeText(typist.editor, ' four')
    await settle()
    for (const each of [typist, changer])
      expect(html(each.editor)).toBe('<p>zero</p><p> three four</p><p>after</p>')
  })

  it('stays in the same item when a list with two the same is made another kind of list', async () => {
    const { typist, changer } = await two(
      '<ul><li><p>milk</p></li><li><p>eggs</p></li><li><p>milk</p></li><li><p></p></li></ul><p>after</p>',
    )
    const last = at(typist.editor, 'milk', 'end')
    typist.editor.commands.setTextSelection(last)
    changer.editor.chain().setTextSelection(at(changer.editor, 'eggs')).toggleOrderedList().run()
    await settle()
    typeText(typist.editor, '!')
    expect(html(typist.editor)).toBe(
      '<ol><li><p>milk</p></li><li><p>eggs</p></li><li><p>milk!</p></li><li><p></p></li></ol><p>after</p>',
    )
  })

  it('keeps a selection that goes on in a block that did not change', async () => {
    const { typist, changer } = await two('<p>one two</p><p>after</p>')
    typist.editor.commands.setTextSelection({
      from: at(typist.editor, 'two'),
      to: at(typist.editor, 'after') + 2,
    })
    changer.editor.chain().setTextSelection(1).setHeading({ level: 1 }).run()
    await settle()
    expect(selected(typist.editor)).toBe('two|af')
  })

  it('goes to the next line with the text behind an Enter', async () => {
    const { typist, changer } = await two('<p>one two</p><p>after</p>')
    typist.editor.commands.setTextSelection(at(typist.editor, 'two', 'end') - 1)
    changer.editor.chain().setTextSelection(at(changer.editor, ' two')).splitBlock().run()
    await settle()
    typeText(typist.editor, '!')
    expect(html(typist.editor)).toBe('<p>one</p><p> tw!o</p><p>after</p>')
  })

  it.each([
    ['one', '<p>zero</p><h1>!one two</h1>'],
    ['two', '<p>zero</p><h1>one !two</h1>'],
  ])('stays in the last line of the page, before "%s"', async (word, result) => {
    const { typist, changer } = await two('<p>zero</p><p>one two</p>')
    typist.editor.commands.setTextSelection(at(typist.editor, word))
    changer.editor
      .chain()
      .setTextSelection(at(changer.editor, 'one'))
      .setHeading({ level: 1 })
      .run()
    await settle()
    typeText(typist.editor, '!')
    expect(html(typist.editor)).toBe(result)
  })

  it('stays behind the same character when somebody types before it', async () => {
    // Two headings alike: the binding took the caret for lost then, and put it back by its number.
    const { typist, changer } = await two(
      '<h2>one two</h2><blockquote><h2>three</h2></blockquote><p>after</p>',
    )
    typist.editor.commands.setTextSelection(at(typist.editor, 'two'))
    type(changer.editor, at(changer.editor, 'one'), '12')
    await settle()
    typeText(typist.editor, '!')
    expect(html(typist.editor)).toBe(
      '<h2>12one !two</h2><blockquote><h2>three</h2></blockquote><p>after</p>',
    )
  })

  it('does not move when something changes elsewhere', async () => {
    const { typist, changer } = await two('<p>one</p><p>one</p><p>after</p>')
    typist.editor.commands.setTextSelection(at(typist.editor, 'one', 'end'))
    changer.editor.chain().setTextSelection(1).setHeading({ level: 1 }).run()
    await settle()
    typeText(typist.editor, '!')
    expect(html(typist.editor)).toBe('<h1>one</h1><p>one!</p><p>after</p>')
  })
})

describe('the caret, while two others change the page at random', () => {
  /** A small seeded generator, so a failing run can be made again from its number. */
  function mulberry32(seed: number) {
    let a = seed
    return () => {
      a = (a + 0x6d2b79f5) | 0
      let t = Math.imul(a ^ (a >>> 15), 1 | a)
      t = (t + Math.imul(t ^ (t >>> 7), 61 | t)) ^ t
      return ((t ^ (t >>> 14)) >>> 0) / 4294967296
    }
  }
  /** The character before the caret, or null at the start of a line. */
  const before = ({ state }: Editor) => {
    const { from, $from } = state.selection
    return $from.parentOffset > 0 ? state.doc.textBetween(from - 1, from) : null
  }

  it.each(Array.from({ length: 12 }, (_, i) => i + 1))(
    'stays behind its character, and what is typed comes there (seed %i)',
    async (seed) => {
      const random = mulberry32(seed)
      const pick = (n: number) => Math.floor(random() * n)
      let made = 0
      // Every character is another one, so each can be looked for.
      const next = () => String.fromCharCode(0x4e00 + made++)
      const { hub, typist, changer } = await two(
        `<p>${next()}${next()}</p><h2>${next()}${next()}</h2><p>${next()}${next()}</p>`,
      )
      const { editor } = typist
      const others = [changer.editor, (await person(hub)).editor]

      for (let step = 0; step < 20; step++) {
        // All of them at once: nobody has the change of another when they make their own.
        const all = editor.state.doc.textContent
        const caret = all[pick(all.length)]!
        editor.commands.setTextSelection(at(editor, caret, 'end'))
        let last = caret
        if (pick(2)) typeText(editor, (last = next()))
        const other = others[pick(2)]!
        const text = other.state.doc.textContent
        other.commands.setTextSelection(at(other, text[pick(text.length)]!, 'end'))
        const action = pick(6)
        if (action === 0) other.commands.toggleHeading({ level: 1 })
        else if (action === 1) other.commands.toggleBulletList()
        else if (action === 2) other.commands.splitBlock()
        else if (action === 3) {
          const { $from } = other.state.selection
          other.commands.setTextSelection($from.start())
          pressKey(other, 'Backspace')
        } else if (action === 4) typeText(other, next())
        else other.commands.toggleBlockquote()
        await settle()

        expect(before(editor), `step ${step}`).toBe(last)
        const typed = next()
        typeText(editor, typed)
        await settle()
        for (const each of [editor, ...others])
          expect(each.state.doc.textContent, `step ${step}`).toContain(last + typed)
      }
    },
  )
})
