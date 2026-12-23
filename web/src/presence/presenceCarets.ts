import { Extension } from '@tiptap/core'
import { Plugin } from '@tiptap/pm/state'
import { DecorationSet } from '@tiptap/pm/view'
import { setMeta, yCursorPlugin, yCursorPluginKey } from '@tiptap/y-tiptap'
import type { Awareness } from 'y-protocols/awareness'
import { caretClass, fillClass, selectionClass, type PresenceColour } from './people'

/** How long a name stays above a caret after it last moved. */
export const NAME_SHOWN_MS = 3000

export interface PresenceCaretsOptions {
  awareness: Awareness | null
  /** Whose caret it is, as shown; null leaves it out (this person's own other devices). */
  look: (clientId: number) => { name: string; colour: PresenceColour } | null
}

const caret =
  // Zero wide, so that the text does not move when a caret passes. The invisible strip around it makes it possible to hover.
  "group/caret relative -mx-[0.75px] border-s-[1.5px] select-none before:absolute before:inset-y-0 before:-inset-x-1 before:content-['']"
// Not shown is `hidden` and not transparent: a name near the edge would otherwise make a phone scroll sideways, unseen.
const pill =
  'pointer-events-none absolute start-[-1.5px] bottom-full z-10 hidden max-w-32 truncate rounded-full px-space-sm text-label-xs whitespace-nowrap text-presence-text group-hover/caret:block group-data-moving/caret:block group-data-flipped/caret:start-auto group-data-flipped/caret:end-0'

/**
 * The caret of someone else, with their name above it. Only classes: the strict policy blocks the `style` attributes of the
 * plugin's own. Hidden from screen readers, which hear who is there from the avatars; it is a decoration, so it is never
 * part of the page or of what is copied from it.
 */
function buildCaret(name: string, colour: PresenceColour): HTMLElement {
  const element = document.createElement('span')
  element.className = `${caret} ${caretClass[colour]}`
  element.setAttribute('aria-hidden', 'true')
  element.dataset.testid = 'presence-caret'
  const label = document.createElement('span')
  label.className = `${pill} ${fillClass[colour]}`
  label.textContent = name
  // Word joiners give the element the height of the line, and keep a line from breaking at it.
  element.append('\u2060', label, '\u2060')
  element.addEventListener('pointerenter', () => turn(element))
  return element
}

/** The name goes to the left of a caret in the right half of the page, so that it never sticks out. */
function turn(element: HTMLElement) {
  const page = element.closest('.ProseMirror')?.getBoundingClientRect()
  if (!page) return
  const flipped = element.getBoundingClientRect().left - page.left > page.width / 2
  element.toggleAttribute('data-flipped', flipped)
}

/**
 * Shows where the others are in the text and sends where this person is (run 2.7, decision 4): `yCursorPlugin` with our own
 * elements. A name shows while its caret moves, for a moment after, and on hover.
 */
export const PresenceCarets = Extension.create<PresenceCaretsOptions>({
  name: 'presenceCarets',
  // After Collaboration (1000): the plugin reads the sync plugin's state when it starts.
  priority: 999,

  addOptions() {
    return { awareness: null, look: () => null }
  },

  addProseMirrorPlugins() {
    const { awareness, look } = this.options
    if (!awareness) return []

    /** The element of each caret on the screen, and the carets that moved a moment ago. */
    const elements = new Map<number, HTMLElement>()
    const moving = new Map<number, ReturnType<typeof setTimeout>>()
    const places = new Map<number, string>()
    /** Carets whose name shows and that were drawn, or are about to be, in another place or anew. */
    const toTurn = new Set<number>()

    function stop(clientId: number) {
      clearTimeout(moving.get(clientId))
      moving.delete(clientId)
      elements.get(clientId)?.removeAttribute('data-moving')
    }

    function moved(clientId: number) {
      clearTimeout(moving.get(clientId))
      moving.set(
        clientId,
        setTimeout(() => stop(clientId), NAME_SHOWN_MS),
      )
      elements.get(clientId)?.setAttribute('data-moving', '')
      toTurn.add(clientId)
    }

    function onChange({
      added,
      updated,
      removed,
    }: {
      added: number[]
      updated: number[]
      removed: number[]
    }) {
      for (const clientId of removed) {
        stop(clientId)
        elements.delete(clientId)
        places.delete(clientId)
      }
      for (const clientId of [...added, ...updated]) {
        if (clientId === awareness!.clientID) continue
        const cursor = (awareness!.getStates().get(clientId) as { cursor?: unknown } | undefined)
          ?.cursor
        const place = cursor ? JSON.stringify(cursor) : ''
        if (place === (places.get(clientId) ?? '')) continue
        places.set(clientId, place)
        if (place) moved(clientId)
        else stop(clientId)
      }
    }

    return [
      yCursorPlugin(awareness, {
        awarenessStateFilter: (own: number, clientId: number) =>
          own !== clientId && look(clientId) !== null,
        cursorBuilder: (_user: unknown, clientId: number) => {
          const person = look(clientId)
          const element = buildCaret(person?.name ?? '', person?.colour ?? 1)
          if (moving.has(clientId)) {
            element.setAttribute('data-moving', '')
            toTurn.add(clientId)
          }
          elements.set(clientId, element)
          return element
        },
        selectionBuilder: (_user: unknown, clientId: number) => ({
          class: selectionClass[look(clientId)?.colour ?? 1],
        }),
      }),
      new Plugin({
        view: () => {
          awareness.on('change', onChange)
          return {
            update(view, before) {
              // The plugin drops every caret when this person adds, removes or moves a block, and draws them again only
              // when someone's caret moves: not when the block is elsewhere, as for an upload that is done.
              if (
                view.state.doc !== before.doc &&
                yCursorPluginKey.getState(view.state) === DecorationSet.empty &&
                [...places.values()].some((place) => place !== '')
              )
                setMeta(view, yCursorPluginKey, { awarenessUpdated: true })
              for (const clientId of toTurn) {
                const element = elements.get(clientId)
                if (element?.isConnected) turn(element)
              }
              toTurn.clear()
            },
            destroy() {
              awareness.off('change', onChange)
              for (const timer of moving.values()) clearTimeout(timer)
              moving.clear()
              elements.clear()
              places.clear()
            },
          }
        },
      }),
    ]
  },
})
