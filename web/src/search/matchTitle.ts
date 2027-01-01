import { fold } from '../editor/pageSearch'
import type { SearchSegment } from './types'

/** What is searched for, word by word: "tomato can" also finds "Can of tomatoes". Case and accents are ignored. */
export const searchWords = (text: string): string[] => fold(text).split(/\s+/).filter(Boolean)

/** Whether a title has every one of these words in it. */
export function hasWords(title: string, words: readonly string[]): boolean {
  const folded = fold(title)
  return words.every((word) => folded.includes(word))
}

/** A title in pieces, with the places where one of the words is marked. Together the pieces are the title, as it is written. */
export function markTitle(title: string, words: readonly string[]): SearchSegment[] {
  // Folding can change the length of a text, so each folded character knows which one of the title it is from.
  const characters = [...title]
  let folded = ''
  const from: number[] = []
  characters.forEach((character, index) => {
    for (const unit of fold(character).split('')) {
      folded += unit
      from.push(index)
    }
  })

  const marked = new Set<number>()
  for (const word of words) {
    if (!word) continue
    for (let at = folded.indexOf(word); at >= 0; at = folded.indexOf(word, at + word.length))
      for (let unit = at; unit < at + word.length; unit++) marked.add(from[unit]!)
  }

  const segments: SearchSegment[] = []
  characters.forEach((character, index) => {
    // An accent that stands by itself goes with the letter before it.
    const match = marked.has(index) || (fold(character) === '' && marked.has(index - 1))
    if (match) marked.add(index)
    const last = segments.at(-1)
    if (last && last.match === match) last.text += character
    else segments.push({ text: character, match })
  })
  return segments
}

/** How much of the text stays before the first match. */
const LEAD = 32

/**
 * The server sends about 400 characters around the match, and the list shows two or three narrow lines of it: what comes long
 * before the match is left out, so that the match is on the screen.
 */
export function startAtMatch(snippet: readonly SearchSegment[]): SearchSegment[] {
  const first = snippet.findIndex((segment) => segment.match)
  if (first < 0) return [...snippet]
  const before = snippet
    .slice(0, first)
    .map((segment) => segment.text)
    .join('')
  const rest = snippet.slice(first)
  if (before.length <= LEAD) return before ? [{ text: before, match: false }, ...rest] : [...rest]
  const tail = before.slice(-LEAD)
  const space = tail.indexOf(' ')
  return [{ text: `…${tail.slice(space + 1)}`, match: false }, ...rest]
}
