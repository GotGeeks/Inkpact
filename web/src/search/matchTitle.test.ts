import { describe, expect, it } from 'vitest'
import { hasWords, markTitle, searchWords, startAtMatch } from './matchTitle'

/** The title with its marks between brackets. */
const marked = (title: string, query: string) =>
  markTitle(title, searchWords(query))
    .map(({ text, match }) => (match ? `[${text}]` : text))
    .join('')

describe('the words of a title', () => {
  it('are found whatever the case, the accents and the order', () => {
    expect(searchWords('  Tomato  CAFÉ ')).toEqual(['tomato', 'cafe'])
    expect(hasWords('Café with tomatoes', searchWords('tomato cafe'))).toBe(true)
    expect(hasWords('Café with tomatoes', searchWords('tomato tea'))).toBe(false)
  })

  it('are marked where they are, as they are written', () => {
    expect(marked('Norway by train', 'train')).toBe('Norway by [train]')
    expect(marked('Café with Tomatoes', 'tomato cafe')).toBe('[Café] with [Tomato]es')
    expect(marked('Banana', 'an')).toBe('B[anan]a')
    expect(marked('Banana', 'ana na')).toBe('B[anana]')
    expect(marked('Banana', 'x')).toBe('Banana')
  })

  it('are marked in the right place after an emoji, and with an accent that stands by itself', () => {
    expect(marked('🚂🇳🇴 Train', 'train')).toBe('🚂🇳🇴 [Train]')
    expect(marked('Cafe\u0301 noir', 'cafe')).toBe('[Cafe\u0301] noir')
    expect(marked('Cafe\u0301 noir', 'noir')).toBe('Cafe\u0301 [noir]')
  })

  it('leave nothing of the title out', () => {
    for (const title of ['İstanbul', 'Straße', 'ﬁle', '', '  two  spaces '])
      expect(
        markTitle(title, ['s', 'i'])
          .map((piece) => piece.text)
          .join(''),
      ).toBe(title)
  })
})

describe('the text around a match', () => {
  const plain = (text: string) => ({ text, match: false })
  const match = { text: 'train', match: true }

  it('starts a few words before the match, so that the match is on the screen', () => {
    const [lead, ...rest] = startAtMatch([
      plain('A long way from here, over the mountains and then on with the '),
      match,
      plain(' to Bergen'),
    ])
    expect(lead).toEqual(plain('…mountains and then on with the '))
    expect(rest).toEqual([match, plain(' to Bergen')])
  })

  it('is left as it is when the match is near its start, or there is none', () => {
    expect(startAtMatch([plain('By '), match])).toEqual([plain('By '), match])
    expect(startAtMatch([match])).toEqual([match])
    expect(startAtMatch([plain('x'.repeat(90))])).toEqual([plain('x'.repeat(90))])
  })

  it('keeps some of a long word without a space in it', () => {
    expect(startAtMatch([plain('x'.repeat(90)), match])[0]!.text).toBe(`…${'x'.repeat(32)}`)
  })
})
