/**
 * Who else is on a page (run 2.7), read from the states the server relays: `{ who: { key, kind, name? }, cursor? }`
 * (docs/sync-protocol.md, "Who is on a page"). The server says who someone is; nothing a client claims gets here.
 */

export interface Peer {
  /** Joins the devices of one person: their user id, or a random value for a guest and in everything a guest is sent. */
  key: string
  kind: 'person' | 'guest'
  /** Null for a guest of a share link, and for everyone when this browser is the guest. */
  name: string | null
}

export type PresenceColour = 1 | 2 | 3 | 4

export interface Person extends Peer {
  colour: PresenceColour
}

/** The person behind a state, or null for a state that does not say (this client's own holds only its caret). */
export function peerOf(state: unknown): Peer | null {
  const who = (state as { who?: Partial<Record<keyof Peer, unknown>> } | null | undefined)?.who
  if (typeof who?.key !== 'string' || (who.kind !== 'person' && who.kind !== 'guest')) return null
  return {
    key: who.key,
    kind: who.kind,
    name: typeof who.name === 'string' && who.name.trim() !== '' ? who.name : null,
  }
}

const COLOURS: readonly PresenceColour[] = [1, 2, 3, 4]

/**
 * Gives everyone on a page one of the four colours: the one their key points to, so that a person mostly keeps theirs, or
 * the next that is free. From the fifth person on a colour is shared; the name always says who it is.
 */
export class PresenceColours {
  private readonly given = new Map<string, PresenceColour>()

  of(key: string): PresenceColour {
    const known = this.given.get(key)
    if (known) return known
    let hash = 0
    for (let i = 0; i < key.length; i++) hash = (hash * 31 + key.charCodeAt(i)) >>> 0
    const taken = new Set(this.given.values())
    const inOrder = COLOURS.map((_, i) => COLOURS[(hash + i) % COLOURS.length]!)
    const colour = inOrder.find((candidate) => !taken.has(candidate)) ?? inOrder[0]!
    this.given.set(key, colour)
    return colour
  }

  /** Frees the colours of whoever is no longer there. */
  keepOnly(keys: ReadonlySet<string>) {
    for (const key of [...this.given.keys()]) if (!keys.has(key)) this.given.delete(key)
  }
}

/** The first letters of the first and the last word of a name: "Maria de Vries" is MV. */
export function initials(name: string, locale: string): string {
  const words = name.trim().split(/\s+/)
  const letters = words.length > 1 ? [words[0]!, words.at(-1)!] : [words[0]!]
  // By character and not by code unit, so that an emoji or a letter outside the basic plane stays whole.
  return letters.map((word) => [...word][0]?.toLocaleUpperCase(locale) ?? '').join('')
}

/** How to call someone: by name, or "Guest" to a member and "Someone" to a guest, who is told no names (question 1). */
export function nameOf(
  peer: Peer,
  seenByGuest: boolean,
  t: (key: 'presence.guest' | 'presence.someone') => string,
): string {
  if (peer.name !== null) return peer.name
  return peer.kind === 'guest' && !seenByGuest ? t('presence.guest') : t('presence.someone')
}

/** Whole class names, so that Tailwind finds them. */
export const fillClass: Record<PresenceColour, string> = {
  1: 'bg-presence-cursor-1',
  2: 'bg-presence-cursor-2',
  3: 'bg-presence-cursor-3',
  4: 'bg-presence-cursor-4',
}
export const caretClass: Record<PresenceColour, string> = {
  1: 'border-presence-cursor-1',
  2: 'border-presence-cursor-2',
  3: 'border-presence-cursor-3',
  4: 'border-presence-cursor-4',
}
export const selectionClass: Record<PresenceColour, string> = {
  1: 'bg-presence-cursor-1/25',
  2: 'bg-presence-cursor-2/25',
  3: 'bg-presence-cursor-3/25',
  4: 'bg-presence-cursor-4/25',
}
