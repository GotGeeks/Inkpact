/** A socket that never connects, so a component that opens the sync socket does not reach for the network in a test. */
class IdleWebSocket {
  static readonly CONNECTING = 0
  static readonly OPEN = 1
  static readonly CLOSING = 2
  static readonly CLOSED = 3
  readyState = 0
  binaryType = 'blob'
  onopen: unknown = null
  onmessage: unknown = null
  onclose: unknown = null
  send() {}
  close() {
    this.readyState = 3
  }
}

globalThis.WebSocket = IdleWebSocket as unknown as typeof WebSocket

/** jsdom has no ClipboardEvent, which ProseMirror's `pasteHTML` makes. */
if (typeof globalThis.ClipboardEvent === 'undefined') {
  globalThis.ClipboardEvent = class extends Event {
    readonly clipboardData: DataTransfer | null
    constructor(type: string, init: { clipboardData?: DataTransfer | null } = {}) {
      super(type, init as EventInit)
      this.clipboardData = init.clipboardData ?? null
    }
  } as unknown as typeof ClipboardEvent
}

/** jsdom has no layout, so ProseMirror's scroll-to-caret finds no rectangles on a text range or an element. */
if (typeof Range !== 'undefined') {
  Range.prototype.getClientRects ??= () =>
    ({
      length: 0,
      item: () => null,
      [Symbol.iterator]: [][Symbol.iterator],
    }) as unknown as DOMRectList
  Range.prototype.getBoundingClientRect ??= () => new DOMRect()
}

/** For the same reason nothing is at a point, which ProseMirror asks for at a click. */
if (typeof document !== 'undefined') {
  Document.prototype.elementFromPoint ??= () => null
}

/** jsdom does not lay anything out, so it has no scrollIntoView, which Reka's listbox calls on a keyboard move. */
if (typeof Element.prototype.scrollIntoView !== 'function') {
  Element.prototype.scrollIntoView = function scrollIntoView() {}
}

/** And nothing in it has a size that changes, which Reka watches of the arrow of a menu. */
globalThis.ResizeObserver ??= class {
  observe() {}
  unobserve() {}
  disconnect() {}
}
