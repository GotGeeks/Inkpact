import { Fragment, type Node as ProseMirrorNode } from '@tiptap/pm/model'

/**
 * What changed between two versions of a page (run 2.7): one document that holds the newer version with what was removed
 * still in its place, and where in it the changes are. Blocks are matched first, then the words within a changed text
 * block. Pure functions over the editor's nodes: showing them is VersionPreview's.
 */

export type Change =
  /** Added or removed: words inside a text block, or whole blocks. */
  | { kind: 'added' | 'removed'; from: number; to: number; block: boolean }
  /** The same words, with other formatting (bold, a heading's level, a link's address); `before` is the older block. */
  | { kind: 'formatting'; from: number; to: number; before: ProseMirrorNode }
  /** A list, quote or item that stayed with something else about it changed: a to-do ticked, a list's first number. */
  | { kind: 'attributes'; from: number; to: number; before: ProseMirrorNode }

export interface Comparison {
  doc: ProseMirrorNode
  changes: Change[]
}

/**
 * How much comparing one pair of versions may take, in steps (a cell of a table, a word looked up): well under a second. A
 * page of some 2,000 blocks that all changed still fits.
 */
export const MAX_STEPS = 4_000_000

/** What a character costs, in steps, to split into words and look at: taken before that is done, as it is most of the work. */
const READING = 8

/** Blocks of which at least this share of the words is the same are one block that changed, not two. */
const SIMILAR = 0.4

class TooLarge extends Error {}

/** What is left of the work this comparison may do. */
class Budget {
  private left: number
  constructor(steps: number) {
    this.left = steps
  }
  /** Whether this many steps still fit; they are taken off when they do. */
  take(steps: number): boolean {
    if (steps > this.left) return false
    this.left -= steps
    return true
  }
  /** Whether there is room to read the words of these blocks. */
  read(...blocks: readonly ProseMirrorNode[]): boolean {
    return this.take(READING * blocks.reduce((sum, block) => sum + block.nodeSize, 0))
  }
}

type Step = { kind: 'same' | 'removed' | 'added'; older: number; newer: number }

/**
 * The shortest way from one list to the other, as indexes: equal beginnings and ends set aside, then a longest common
 * subsequence over the rest, removed before added. Null when that takes more than the budget has.
 */
function align(older: readonly string[], newer: readonly string[], budget: Budget): Step[] | null {
  let start = 0
  while (start < older.length && start < newer.length && older[start] === newer[start]) start++
  let olderEnd = older.length
  let newerEnd = newer.length
  while (olderEnd > start && newerEnd > start && older[olderEnd - 1] === newer[newerEnd - 1]) {
    olderEnd--
    newerEnd--
  }

  const rows = olderEnd - start
  const columns = newerEnd - start
  const steps: Step[] = []
  for (let i = 0; i < start; i++) steps.push({ kind: 'same', older: i, newer: i })

  // Nothing to look for when one side has nothing left.
  if (rows > 0 && columns > 0 && !budget.take((rows + 1) * (columns + 1))) return null
  const width = columns + 1
  // The length of the longest common subsequence of what is left from each pair of places on.
  const table = rows > 0 && columns > 0 ? new Uint32Array((rows + 1) * width) : null
  if (table)
    for (let i = rows - 1; i >= 0; i--)
      for (let j = columns - 1; j >= 0; j--)
        table[i * width + j] =
          older[start + i] === newer[start + j]
            ? table[(i + 1) * width + j + 1]! + 1
            : Math.max(table[(i + 1) * width + j]!, table[i * width + j + 1]!)
  let i = 0
  let j = 0
  while (i < rows || j < columns) {
    if (table && i < rows && j < columns && older[start + i] === newer[start + j]) {
      steps.push({ kind: 'same', older: start + i++, newer: start + j++ })
    } else if (
      j >= columns ||
      (i < rows && (!table || table[(i + 1) * width + j]! >= table[i * width + j + 1]!))
    ) {
      steps.push({ kind: 'removed', older: start + i++, newer: start + j })
    } else {
      steps.push({ kind: 'added', older: start + i, newer: start + j++ })
    }
  }

  for (let k = 0; olderEnd + k < older.length; k++)
    steps.push({ kind: 'same', older: olderEnd + k, newer: newerEnd + k })
  return steps
}

const keyOf = (node: ProseMirrorNode) => JSON.stringify(node.toJSON())
const childrenOf = (node: ProseMirrorNode) =>
  Array.from({ length: node.childCount }, (_, index) => node.child(index))

const segmenter = new Intl.Segmenter(undefined, { granularity: 'word' })
const wordsIn = (text: string) => Array.from(segmenter.segment(text), (part) => part.segment)

/** The words, spaces, marks of punctuation and inline things (a line break, a file) of a text block, each a node of its own. */
function piecesOf(block: ProseMirrorNode): ProseMirrorNode[] {
  return childrenOf(block).flatMap((node) => {
    if (!node.isText) return [node]
    let at = 0
    return wordsIn(node.text!).map((word) => node.cut(at, (at += word.length)))
  })
}

/** What a block says, for telling whether two are the same one: words, and the things that are not text. */
function contentsOf(node: ProseMirrorNode): string[] {
  const found: string[] = []
  node.descendants((child) => {
    if (child.isText) found.push(...wordsIn(child.text!).filter((word) => word.trim() !== ''))
    else if (child.isLeaf) found.push(keyOf(child))
  })
  return found
}

/** The share of the contents that two blocks have in common, from 0 to 1. */
function likeness(older: readonly string[], newer: readonly string[]): number {
  // An empty block that was written in is that block.
  if (older.length === 0 || newer.length === 0) return SIMILAR
  const counts = new Map<string, number>()
  for (const word of older) counts.set(word, (counts.get(word) ?? 0) + 1)
  let common = 0
  for (const word of newer) {
    const left = counts.get(word) ?? 0
    if (left > 0) {
      common++
      counts.set(word, left - 1)
    }
  }
  return (2 * common) / (older.length + newer.length)
}

/** Blocks that can be one block that changed: a table or a picture never is, and changes as a whole. */
function canPair(older: ProseMirrorNode, newer: ProseMirrorNode): boolean {
  if (older.isTextblock && newer.isTextblock)
    return older.sameMarkup(newer) || older.textContent === newer.textContent
  return (
    older.type === newer.type &&
    !older.isTextblock &&
    !older.isLeaf &&
    older.type.spec.tableRole === undefined
  )
}

/**
 * Which of the removed blocks and which of the added ones are the same block, changed: the pairs, in order, that have the
 * most in common together.
 */
function pair(
  older: readonly ProseMirrorNode[],
  newer: readonly ProseMirrorNode[],
  budget: Budget,
): [number, number][] {
  if (older.length === 0 || newer.length === 0) return []
  // Without room to read them, or to look at every pair, they are shown as removed and added.
  if (!budget.read(...older, ...newer)) return []
  const olderContents = older.map(contentsOf)
  const newerContents = newer.map(contentsOf)
  const words = (contents: string[][]) => contents.reduce((sum, block) => sum + block.length + 1, 0)
  if (!budget.take(words(olderContents) * newer.length + words(newerContents) * older.length))
    return []
  const width = newer.length + 1
  const best = new Float64Array((older.length + 1) * width)
  const scores = new Float64Array((older.length + 1) * width)
  for (let i = older.length - 1; i >= 0; i--)
    for (let j = newer.length - 1; j >= 0; j--) {
      const score = canPair(older[i]!, newer[j]!)
        ? likeness(olderContents[i]!, newerContents[j]!)
        : 0
      scores[i * width + j] = score
      best[i * width + j] = Math.max(
        best[(i + 1) * width + j]!,
        best[i * width + j + 1]!,
        score >= SIMILAR ? score + best[(i + 1) * width + j + 1]! : 0,
      )
    }
  const pairs: [number, number][] = []
  let i = 0
  let j = 0
  while (i < older.length && j < newer.length) {
    const score = scores[i * width + j]!
    const here = best[i * width + j]!
    if (score >= SIMILAR && here === score + best[(i + 1) * width + j + 1]!) pairs.push([i++, j++])
    else if (here === best[(i + 1) * width + j]!) i++
    else j++
  }
  return pairs
}

/** The marked nodes as they are put together, and where the changes are, from the start of their parent's content. */
class Output {
  readonly nodes: ProseMirrorNode[] = []
  readonly changes: Change[] = []
  private size = 0

  same(node: ProseMirrorNode) {
    this.nodes.push(node)
    this.size += node.nodeSize
  }

  changed(kind: 'added' | 'removed', node: ProseMirrorNode, block: boolean) {
    const from = this.size
    this.same(node)
    const last = this.changes.at(-1)
    // Words that follow each other are one change; each block is one of its own.
    if (!block && last?.kind === kind && !last.block && last.to === from) last.to = this.size
    else this.changes.push({ kind, from, to: this.size, block })
  }

  /** A block that stayed, with changes of its own: `inside` counts from the start of its content. */
  nested(node: ProseMirrorNode, inside: readonly Change[]) {
    const start = this.size + 1
    for (const change of inside)
      this.changes.push({ ...change, from: change.from + start, to: change.to + start })
    this.same(node)
  }

  about(kind: 'formatting' | 'attributes', node: ProseMirrorNode, before: ProseMirrorNode) {
    this.changes.push({ kind, from: this.size, to: this.size + node.nodeSize, before })
  }
}

/** Changes with only a space between them are one change: "old words" for "new words", not word by word. */
function joinAcrossSpaces(steps: readonly Step[], pieces: readonly ProseMirrorNode[]): Step[] {
  const joined: Step[] = []
  let run: Step[] = []
  const flush = () => {
    joined.push(...run.filter((step) => step.kind === 'removed'))
    joined.push(...run.filter((step) => step.kind === 'added'))
    run = []
  }
  steps.forEach((step, index) => {
    if (step.kind !== 'same') {
      run.push(step)
      return
    }
    const piece = pieces[step.older]!
    const next = steps[index + 1]
    if (run.length > 0 && next && next.kind !== 'same' && piece.isText && !piece.text!.trim()) {
      run.push({ ...step, kind: 'removed' }, { ...step, kind: 'added' })
      return
    }
    flush()
    joined.push(step)
  })
  flush()
  return joined
}

/** The words of a text block that changed, in the block; false when there are too many to compare. */
function compareWords(
  older: ProseMirrorNode,
  newer: ProseMirrorNode,
  output: Output,
  budget: Budget,
): boolean {
  if (!budget.read(older, newer)) return false
  const olderPieces = piecesOf(older)
  const newerPieces = piecesOf(newer)
  const steps = align(olderPieces.map(keyOf), newerPieces.map(keyOf), budget)
  if (!steps) return false
  const inside = new Output()
  for (const step of joinAcrossSpaces(steps, olderPieces)) {
    if (step.kind === 'same') inside.same(newerPieces[step.newer]!)
    else if (step.kind === 'removed') inside.changed('removed', olderPieces[step.older]!, false)
    else inside.changed('added', newerPieces[step.newer]!, false)
  }
  output.nested(newer.copy(Fragment.fromArray(inside.nodes)), inside.changes)
  return true
}

/** A block that changed. */
function compareBlock(
  older: ProseMirrorNode,
  newer: ProseMirrorNode,
  output: Output,
  budget: Budget,
) {
  if (!newer.isTextblock) {
    const inside = new Output()
    compareChildren(older, newer, inside, budget)
    const block = newer.copy(Fragment.fromArray(inside.nodes))
    if (!older.sameMarkup(newer)) output.about('attributes', block, older)
    output.nested(block, inside.changes)
    return
  }

  const words = (block: ProseMirrorNode) =>
    block.textBetween(0, block.content.size, undefined, keyOf)
  if (words(older) === words(newer)) {
    output.about('formatting', newer, older)
    output.same(newer)
  } else if (!older.sameMarkup(newer) || !compareWords(older, newer, output, budget)) {
    output.changed('removed', older, true)
    output.changed('added', newer, true)
  }
}

function compareChildren(
  older: ProseMirrorNode,
  newer: ProseMirrorNode,
  output: Output,
  budget: Budget,
) {
  const olderBlocks = childrenOf(older)
  const newerBlocks = childrenOf(newer)
  const steps = align(olderBlocks.map(keyOf), newerBlocks.map(keyOf), budget)
  if (!steps) throw new TooLarge()

  let removed: ProseMirrorNode[] = []
  let added: ProseMirrorNode[] = []
  const flush = () => {
    let i = 0
    let j = 0
    const upTo = (olderEnd: number, newerEnd: number) => {
      while (i < olderEnd) output.changed('removed', removed[i++]!, true)
      while (j < newerEnd) output.changed('added', added[j++]!, true)
    }
    for (const [olderIndex, newerIndex] of pair(removed, added, budget)) {
      upTo(olderIndex, newerIndex)
      compareBlock(removed[i++]!, added[j++]!, output, budget)
    }
    upTo(removed.length, added.length)
    removed = []
    added = []
  }
  for (const step of steps) {
    if (step.kind === 'removed') removed.push(olderBlocks[step.older]!)
    else if (step.kind === 'added') added.push(newerBlocks[step.newer]!)
    else {
      flush()
      output.same(newerBlocks[step.newer]!)
    }
  }
  flush()
}

/** Compares two versions of a page, both in the same schema; null when they are too large to compare. */
export function compareVersions(
  older: ProseMirrorNode,
  newer: ProseMirrorNode,
  maxSteps = MAX_STEPS,
): Comparison | null {
  const output = new Output()
  try {
    compareChildren(older, newer, output, new Budget(maxSteps))
  } catch (error) {
    if (error instanceof TooLarge) return null
    throw error
  }
  return { doc: newer.copy(Fragment.fromArray(output.nodes)), changes: output.changes }
}
