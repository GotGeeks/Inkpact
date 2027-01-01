import { existsSync, readFileSync } from 'node:fs'
import { resolve } from 'node:path'
import { describe, expect, it } from 'vitest'
import en from '../locales/en.json'
import nl from '../locales/nl.json'
import {
  BOX,
  BUSY_COLORS,
  LOGO_FILE,
  MARK_VIEW_BOX,
  NAME_PARTS,
  OFFLINE_COLORS,
  TILE_COLORS,
  TINE,
  tileSvg,
} from './mark'

const web = resolve(import.meta.dirname, '../..')
const read = (path: string) => readFileSync(resolve(web, path), 'utf8')
const isPublic = (address: string) => existsSync(resolve(web, 'public', address.slice(1)))

describe('the mark', () => {
  it('is what the icon files were made from (if not: `pnpm icons`, and commit what it writes)', () => {
    expect(read(`public${LOGO_FILE}`).trim()).toBe(tileSvg())
  })

  it('has its tile in the colour of the main buttons', () => {
    expect(read('src/style.css')).toContain(
      `--color-primary-container: light-dark(${TILE_COLORS.tile}, ${TILE_COLORS.tile});`,
    )
  })

  it('is the same drawing in the tab while something is on its way, and without a connection', () => {
    const shape = (svg: string) => svg.replaceAll(/#[0-9a-f]{6}/g, '')
    for (const colors of [BUSY_COLORS, OFFLINE_COLORS]) {
      const tile = tileSvg(colors)
      expect(shape(tile)).toBe(shape(tileSvg()))
      for (const color of Object.values(colors)) expect(tile).toContain(color)
    }
  })

  it('is drawn to the edges of its own viewBox, with the gap in the middle', () => {
    const [left, top, width, height] = MARK_VIEW_BOX.split(' ').map(Number) as number[]
    // The tine starts at its point, beside the middle of the box.
    const [, x, y] = /^M(\d+) (\d+)/.exec(TINE)!.map(Number) as number[]
    expect(left! + width! / 2).toBe(BOX / 2)
    expect(x).toBeLessThan(BOX / 2)
    expect(y).toBe(top! + height!)
  })

  it('goes with the name of the app, in two parts', () => {
    expect(NAME_PARTS.join('')).toBe(en.app.name)
    expect(NAME_PARTS.join('')).toBe(nl.app.name)
  })
})

describe('the icon files', () => {
  it('are there for everything that index.html and the manifest name', () => {
    const inPage = [...read('index.html').matchAll(/<link rel="[^"]*icon"[^>]*href="([^"]+)"/g)]
    const inManifest = JSON.parse(read('public/manifest.webmanifest')) as {
      icons: { src: string; purpose: string }[]
    }
    const addresses = [...inPage.map((m) => m[1]!), ...inManifest.icons.map((icon) => icon.src)]
    expect(addresses.length).toBeGreaterThanOrEqual(5)
    expect(addresses.filter((address) => !isPublic(address))).toEqual([])
    expect(inManifest.icons.map((icon) => icon.purpose)).toContain('maskable')
  })
})
