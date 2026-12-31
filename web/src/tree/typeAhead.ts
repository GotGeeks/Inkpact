import { fold } from '../editor/pageSearch'

/** Letters typed within this time of each other are one word. */
const PAUSE_MS = 700

/**
 * Going to a row by typing the start of its title. Each key adds to what was typed just before it; the same letter again
 * goes on to the next row that starts with it. Case and accents do not matter.
 */
export function createTypeAhead(now: () => number = Date.now) {
  let typed = ''
  let last = 0

  /** The index of the row to go to from `current`, or -1 when no title starts with what was typed. */
  return function next(key: string, titles: readonly string[], current: number): number {
    const time = now()
    typed = time - last > PAUSE_MS ? key : typed + key
    last = time

    const word = fold(typed)
    const letters = [...word]
    const repeated = letters.every((letter) => letter === letters[0])
    const wanted = repeated ? letters[0]! : word
    // A longer word may still be the row that its first letters led to; a letter by itself goes on from there.
    const start = repeated ? current + 1 : current
    for (let step = 0; step < titles.length; step++) {
      const index = (start + step) % titles.length
      if (fold(titles[index]!).startsWith(wanted)) return index
    }
    return -1
  }
}

/** A key that types a character, without a modifier that makes it a shortcut. The space bar has its own work in a list. */
export const typesLetter = (event: KeyboardEvent): boolean =>
  [...event.key].length === 1 &&
  event.key !== ' ' &&
  !event.ctrlKey &&
  !event.metaKey &&
  !event.altKey &&
  !event.isComposing
