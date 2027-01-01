/**
 * Inkpact's mark: the nib of a pen whose two tines, one in each tone, meet in one point. Ink, and a pact.
 *
 * This file is the only place where it is drawn. `BrandLogo.vue` draws it in the app, `site/build.mjs` on the website, and
 * `scripts/brand-icons.mjs` makes every icon file from it. After a change here, run `pnpm icons` and commit what it writes.
 * How to use the logo is in `docs/style-guide.md`.
 *
 * Only TypeScript that Node can strip here: the script and the website import this file without a build.
 */

/** The name in its two tones: the first part in the colour of the text, the second in `primary`. */
export const NAME_PARTS = ['Ink', 'pact'] as const

/** The file with the mark on its tile (`tileSvg`), as the app asks for it. */
export const LOGO_FILE = '/icons/logo.svg'

/** The box the mark is drawn in. */
export const BOX = 64

/** The left tine, in the box. The right one is its mirror image (MIRROR). */
export const TINE =
  'M30 60L13 35.5Q11.5 33.2 12.4 30.5C14.5 24 19 14.5 20.7 7.5Q21.3 5 23.8 5H30V26.7A6 6 0 0 0 30 38Z'
export const MIRROR = `matrix(-1 0 0 1 ${BOX} 0)`

/** The viewBox that has the mark to its edges, for the mark without a tile. */
export const MARK_VIEW_BOX = '12 5 40 55'

/** The colours on the tile. The mark without one has those of the theme: `brand-ink` and `brand-pact` in style.css. */
export const TILE_COLORS: TileColors = { tile: '#4f46e5', ink: '#ffffff', pact: '#b0abff' }

/**
 * The same tile in the browser's tab while something is on its way, and without a connection (`useFavicon`). Nowhere else:
 * everywhere else the logo has one colour.
 */
export const BUSY_COLORS: TileColors = { tile: '#d97706', ink: '#ffffff', pact: '#fde68a' }
export const OFFLINE_COLORS: TileColors = { tile: '#64748b', ink: '#ffffff', pact: '#cbd5e1' }

export interface TileColors {
  tile: string
  ink: string
  pact: string
}

interface Placing {
  /** How large the mark is in the box, 1 being its own size. */
  scale: number
  /** How much further each tine stands from the middle. */
  apart?: number
}

/**
 * On the tile the tines stand a little further apart. In a browser's tab the gap is otherwise half a pixel wide, and the two
 * tones run into each other.
 */
export const ON_TILE: Placing = { scale: 0.86, apart: 1.4 }

/** In the middle of the box and a little smaller: Android cuts an icon to a circle of 80% of its width. */
export const IN_APP_ICON: Placing = { scale: 0.8, apart: 1 }

/** The mark in the middle of the box, as SVG without the `<svg>` around it. */
export function markSvg(ink: string, pact: string, { scale, apart = 0 }: Placing): string {
  const middle = BOX / 2
  const [, top, , height] = MARK_VIEW_BOX.split(' ').map(Number) as [number, number, number, number]
  const place = `translate(${middle} ${middle}) scale(${scale}) translate(${-middle} ${-(top + height / 2)})`
  return (
    `<g transform="${place}">` +
    `<path fill="${ink}" transform="translate(${-apart} 0)" d="${TINE}"/>` +
    `<path fill="${pact}" transform="translate(${apart} 0) ${MIRROR}" d="${TINE}"/>` +
    '</g>'
  )
}

const svg = (content: string) =>
  `<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 ${BOX} ${BOX}">${content}</svg>`

/** The logo on its own: the mark on a rounded tile. It is the favicon too. */
export const tileSvg = ({ tile, ink, pact }: TileColors = TILE_COLORS) =>
  svg(`<rect width="${BOX}" height="${BOX}" rx="14" fill="${tile}"/>` + markSvg(ink, pact, ON_TILE))

/** The icon of the installed app: the tile without its corners, which the phone rounds off in its own way. */
export const appIconSvg = () =>
  svg(
    `<rect width="${BOX}" height="${BOX}" fill="${TILE_COLORS.tile}"/>` +
      markSvg(TILE_COLORS.ink, TILE_COLORS.pact, IN_APP_ICON),
  )

/** The mark alone in white, for Android's status bar, which takes only the shape of it. */
export const badgeSvg = () => svg(markSvg('#ffffff', '#ffffff', { scale: 1, apart: 1 }))
