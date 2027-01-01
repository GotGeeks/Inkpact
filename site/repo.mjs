// What the website takes from the repository, each from the one place that has it: the app's colours, icons and texts, and the
// size of a screenshot.
import { existsSync, readFileSync, readdirSync } from 'node:fs'
import { join, resolve } from 'node:path'
import { MARK_VIEW_BOX, MIRROR, NAME_PARTS, TINE } from '../web/src/brand/mark.ts'

export const ROOT = resolve(import.meta.dirname, '..')
export const REPOSITORY = 'https://github.com/GotGeeks/Inkpact'
/** Where a file of the main branch can be downloaded. */
export const RAW = 'https://raw.githubusercontent.com/GotGeeks/Inkpact/main'
export const SITE = 'https://gotgeeks.github.io/Inkpact/'
export const SHOTS_FOLDER = 'docs/screenshots'

export const read = (path) => readFileSync(join(ROOT, path), 'utf8').replaceAll('\r\n', '\n')
export const exists = (path) => existsSync(join(ROOT, path))

/** The guides, as paths in the repository. */
export const guideFiles = () =>
  readdirSync(join(ROOT, 'docs/guides'))
    .filter((name) => name.endsWith('.md'))
    .map((name) => `docs/guides/${name}`)

/** The colours and fonts of the app, from its stylesheet: each colour is `light-dark(...)`, so the site has both themes. */
export function tokens(stylesheet = read('web/src/style.css')) {
  const lines = stylesheet.match(/^ {2}--(?:color|font)-[\w-]+:.*;$/gm)
  if (!lines || lines.length < 20) throw new Error('No colours found in web/src/style.css')
  return `/* From web/src/style.css, by site/build.mjs. */\n:root {\n  color-scheme: light dark;\n${lines.join('\n')}\n}\n`
}

const SITE_ICONS = {
  arrow: 'M5 12h14M13 6l6 6-6 6',
  menu: 'M4 6h16M4 12h16M4 18h16',
  copy: 'M9 9h11v11H9zM5 15H4V4h11v1',
  server: 'M4 5h16v6H4zM4 13h16v6H4zM8 8h.01M8 16h.01',
  people: 'M9 11a3.5 3.5 0 1 0 0-7 3.5 3.5 0 0 0 0 7M2.5 20a6.5 6.5 0 0 1 13 0M16 4.5a3.5 3.5 0 0 1 0 6.5M18 14a6.5 6.5 0 0 1 3.500 6',
  cloudOff: 'M4 4l16 16M8 8a5 5 0 0 0-1 9.900h10M11 6.200A6 6 0 0 1 18 11a3.500 3.500 0 0 1 2.500 5.500',
  lock: 'M6 11h12v9H6zM8.500 11V8a3.500 3.500 0 0 1 7 0v3',
  info: 'M12 21a9 9 0 1 0 0-18 9 9 0 0 0 0 18M12 11v5M12 8h.01',
  warning: 'M12 4 2.500 20h19zM12 10v4M12 17h.01',
}

/** An icon of the app (web/src/components/AppIcon.vue) or one of the few that only the site has. */
export function icon(name, source = read('web/src/components/AppIcon.vue')) {
  const path = SITE_ICONS[name] ?? new RegExp(`^ {2}${name}: '([^']+)',$`, 'm').exec(source)?.[1]
  if (!path) throw new Error(`There is no icon called ${name}`)
  return `<svg class="icon" aria-hidden="true" viewBox="0 0 24 24"><path d="${path}"/></svg>`
}

/** The name in its two tones, in one span, so that it stays one word in a row with gaps. */
export const brandName = () => `<span>${NAME_PARTS[0]}<span class="brand-accent">${NAME_PARTS[1]}</span></span>`

/** The mark without its tile, in the colours of the theme. */
export const brandMark = () =>
  `<svg class="brand-mark" aria-hidden="true" viewBox="${MARK_VIEW_BOX}"><path d="${TINE}"/><path transform="${MIRROR}" d="${TINE}"/></svg>`

/** Every English text of the app, without the placeholders' names, to check what a guide calls a button or a menu. */
export function appTexts(messages = JSON.parse(read('web/src/locales/en.json'))) {
  const found = new Set()
  const walk = (value) => {
    if (typeof value === 'string') for (const part of value.split(' | ')) found.add(plainText(part))
    else Object.values(value).forEach(walk)
  }
  walk(messages)
  return found
}

/**
 * The tabs of the app's pages that have them. A guide's way there goes through one: the name of a heading further down is a text
 * of the app as well, and would send the reader looking for a tab that is not there.
 */
export function appTabs(messages = JSON.parse(read('web/src/locales/en.json'))) {
  const { settings, admin } = messages
  return new Map([
    [settings.title, Object.values(settings.tabs)],
    [admin.title, [admin.people, admin.storage, admin.backups, admin.log].map((part) => part.title)],
  ])
}

/** A text as it is compared: a `{name}` and a guide's `…` are the same thing, and a last ellipsis does not count. */
export const plainText = (text) =>
  text
    .replace(/\{\w+\}/g, '…')
    .replace(/…$/, '')
    .trim()

/** The width and height in the header of a WebP file. */
export function webpSize(bytes) {
  const text = (from, to) => bytes.subarray(from, to).toString('latin1')
  if (text(0, 4) !== 'RIFF' || text(8, 12) !== 'WEBP') throw new Error('Not a WebP file')
  switch (text(12, 16)) {
    case 'VP8X':
      return { width: 1 + bytes.readUIntLE(24, 3), height: 1 + bytes.readUIntLE(27, 3) }
    case 'VP8L': {
      const bits = bytes.readUInt32LE(21)
      return { width: 1 + (bits & 0x3fff), height: 1 + ((bits >> 14) & 0x3fff) }
    }
    default:
      return { width: bytes.readUInt16LE(26) & 0x3fff, height: bytes.readUInt16LE(28) & 0x3fff }
  }
}

export const shotSize = (file) => webpSize(readFileSync(join(ROOT, SHOTS_FOLDER, file)))
