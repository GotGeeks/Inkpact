import { describe, expect, it } from 'vitest'
import { isOneEmoji, SUGGESTED_ICONS } from './pageIcon'

describe('isOneEmoji', () => {
  it.each([
    ['a picture', '📁'],
    ['a sign that is text without its variation', '⭐'],
    ['the same with it', '❤️'],
    ['a skin tone', '👍🏽'],
    ['a flag', '🇳🇱'],
    ['a flag of a region', '🏴\u{E0067}\u{E0062}\u{E0073}\u{E0063}\u{E0074}\u{E007F}'],
    ['a keycap', '1️⃣'],
    ['several joined into one', '👩🏽‍💻'],
    ['a family', '👨‍👩‍👧‍👦'],
  ])('takes %s', (_, text) => expect(isOneEmoji(text)).toBe(true))

  it.each([
    ['nothing', ''],
    ['a letter', 'a'],
    ['a digit', '1'],
    ['two emoji', '📁📁'],
    ['an emoji with text', '📁a'],
    ['an emoji with a space', ' 📁'],
    ['half a flag', '🇳'],
    ['a joiner at the end', '👩\u200D'],
    ['a skin tone alone', '🏽'],
    ['markup', '<b>'],
    ['more than an icon may hold', Array(12).fill('👩').join('\u200D')],
  ])('refuses %s', (_, text) => expect(isOneEmoji(text)).toBe(false))

  it('takes everything the dialog offers, each once', () => {
    expect(SUGGESTED_ICONS.filter((icon) => !isOneEmoji(icon))).toEqual([])
    expect(new Set(SUGGESTED_ICONS).size).toBe(SUGGESTED_ICONS.length)
  })
})
