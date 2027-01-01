import { fold } from '../editor/pageSearch'
import type { TagRef } from './types'

/**
 * The tags whose name contains what was typed, case and accents ignored: names that start with it first, then the others.
 * With nothing typed, all of them.
 */
export function findTags<Tag extends TagRef>(tags: readonly Tag[], query: string): Tag[] {
  const wanted = fold(query.trim())
  const starts: Tag[] = []
  const contains: Tag[] = []
  for (const tag of tags) {
    const folded = fold(tag.name)
    if (folded.startsWith(wanted)) starts.push(tag)
    else if (folded.includes(wanted)) contains.push(tag)
  }
  return [...starts, ...contains]
}

/**
 * A name as the server keeps it (`TagNames.Clean`): no control characters, tabs and line breaks as spaces, trimmed, the
 * inner spaces as they are.
 */
export function cleanTagName(name: string): string {
  return name
    .replace(/[\t\n]/g, ' ')
    .replace(/[\u0000-\u0008\u000b-\u001f\u007f-\u009f]/g, '')
    .trim()
}

/**
 * Whether a tag of the workspace already has this name by the server's rule: the same name in lower case. Accents count,
 * so "cafe" can be made next to "café", as the server allows; finding tags ignores them, matching does not.
 */
export function hasExactMatch(tags: readonly TagRef[], name: string): boolean {
  const wanted = cleanTagName(name).toLowerCase()
  return wanted !== '' && tags.some((tag) => tag.name.toLowerCase() === wanted)
}
