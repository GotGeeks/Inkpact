// `pnpm icons`: makes every icon file from the mark in src/brand/mark.ts. Run it after a change there, and commit what it
// writes. It also makes the photo in the sample notes (demo/sample.ts) from its drawing. Playwright's Chromium draws them (`pnpm --filter web e2e:install`), so no image library is needed.
import { readFileSync, writeFileSync } from 'node:fs'
import { resolve } from 'node:path'
import { chromium } from '@playwright/test'
import {
  MARK_VIEW_BOX,
  MIRROR,
  NAME_PARTS,
  TILE_COLORS,
  TINE,
  appIconSvg,
  badgeSvg,
  tileSvg,
} from '../src/brand/mark.ts'

const ROOT = resolve(import.meta.dirname, '../..')
const browser = await chromium.launch()

/** A PNG of what the HTML shows. What it does not cover stays transparent. */
async function png(html, width, height) {
  const page = await browser.newPage({ viewport: { width, height } })
  try {
    await page.setContent(`<body style="margin:0">${html}</body>`)
    return await page.screenshot({ omitBackground: true })
  } finally {
    await page.close()
  }
}

const square = (svg, size) =>
  png(
    svg.replace('<svg ', `<svg width="${size}" height="${size}" style="display:block" `),
    size,
    size,
  )

/** An .ico file with PNG pictures in it. */
function ico(pictures) {
  const header = Buffer.alloc(6 + 16 * pictures.length)
  header.writeUInt16LE(1, 2)
  header.writeUInt16LE(pictures.length, 4)
  let offset = header.length
  pictures.forEach(({ size, bytes }, i) => {
    const entry = 6 + 16 * i
    header.writeUInt8(size, entry)
    header.writeUInt8(size, entry + 1)
    header.writeUInt16LE(1, entry + 4)
    header.writeUInt16LE(32, entry + 6)
    header.writeUInt32LE(bytes.length, entry + 8)
    header.writeUInt32LE(offset, entry + 12)
    offset += bytes.length
  })
  return Buffer.concat([header, ...pictures.map(({ bytes }) => bytes)])
}

/** The picture beside a link to Inkpact on a chat or a forum: the colours are those of the dark theme in style.css. */
const socialPreview = () =>
  png(
    `<div style="box-sizing:border-box;width:1280px;height:640px;display:flex;flex-direction:column;align-items:center;justify-content:center;gap:44px;background:#090a0f;color:#e4e1ee;font-family:Inter,'Segoe UI',system-ui,sans-serif">
      <div style="display:flex;align-items:center;gap:44px;font-size:148px;font-weight:700;letter-spacing:-0.03em;line-height:1">
        <svg height="190" viewBox="${MARK_VIEW_BOX}"><path fill="#8b84ff" d="${TINE}"/><path fill="#c3c0ff" transform="${MIRROR}" d="${TINE}"/></svg>
        <span>${NAME_PARTS[0]}<span style="color:#c3c0ff">${NAME_PARTS[1]}</span></span>
      </div>
      <div style="font-size:38px;color:#c7c4d8">Your notes, on your own server. Write together in real time.</div>
      <div style="position:absolute;left:0;bottom:0;width:1280px;height:12px;background:${TILE_COLORS.tile}"></div>
    </div>`,
    1280,
    640,
  )

const sizes = await Promise.all(
  [16, 32, 48].map(async (size) => ({ size, bytes: await square(tileSvg(), size) })),
)
const files = {
  'web/public/icons/logo.svg': `${tileSvg()}\n`,
  'web/public/favicon.ico': ico(sizes),
  'web/public/icons/icon-192.png': await square(appIconSvg(), 192),
  'web/public/icons/icon-512.png': await square(appIconSvg(), 512),
  'web/public/icons/apple-touch-icon.png': await square(appIconSvg(), 180),
  'web/public/icons/badge-96.png': await square(badgeSvg(), 96),
  'site/assets/social-preview.png': await socialPreview(),
  'web/demo/fjord.png': await png(
    readFileSync(resolve(ROOT, 'web/demo/fjord.svg'), 'utf8'),
    1200,
    520,
  ),
}
await browser.close()

for (const [file, content] of Object.entries(files)) {
  writeFileSync(resolve(ROOT, file), content)
  console.log(`${file} (${content.length} bytes)`)
}
