import { Buffer } from 'node:buffer'
import { mkdirSync, writeFileSync } from 'node:fs'
import { resolve } from 'node:path'
import type { Browser, Page } from '@playwright/test'

const FOLDER = resolve(import.meta.dirname, '../../docs/screenshots')

/** Takes the picture of what the page shows, and writes it as WebP. */
export async function keep(browser: Browser, page: Page, file: string) {
  const png = await page.screenshot({ animations: 'disabled', caret: 'initial' })
  mkdirSync(FOLDER, { recursive: true })
  writeFileSync(resolve(FOLDER, file), await webp(browser, png))
}

/**
 * The browser makes the WebP, so no image library is needed. In an empty page of its own: the app's policy would refuse the
 * picture as a `data:` address.
 */
async function webp(browser: Browser, png: Buffer): Promise<Buffer> {
  const page = await browser.newPage()
  try {
    const encoded = await page.evaluate(
      async (source) => {
        const image = new Image()
        image.src = source
        await image.decode()
        const canvas = document.createElement('canvas')
        canvas.width = image.naturalWidth
        canvas.height = image.naturalHeight
        canvas.getContext('2d')!.drawImage(image, 0, 0)
        return canvas.toDataURL('image/webp', 0.86)
      },
      `data:image/png;base64,${png.toString('base64')}`,
    )
    return Buffer.from(encoded.slice(encoded.indexOf(',') + 1), 'base64')
  } finally {
    await page.close()
  }
}

/** A PNG of an SVG drawing, for the sample's photo. */
export async function drawn(browser: Browser, svg: string): Promise<Buffer> {
  const page = await browser.newPage({ viewport: { width: 1200, height: 520 } })
  try {
    await page.setContent(`<body style="margin:0">${svg}</body>`)
    return await page.screenshot()
  } finally {
    await page.close()
  }
}
