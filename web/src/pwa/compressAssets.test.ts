import { mkdtemp, readFile, readdir, rm, writeFile } from 'node:fs/promises'
import { tmpdir } from 'node:os'
import { join } from 'node:path'
import { brotliDecompressSync, gunzipSync } from 'node:zlib'
import { afterEach, beforeEach, describe, expect, it } from 'vitest'
import { isCompressedCopy, writeCompressedCopies } from '../../pwa/compressAssets'

describe('the compressed copies of the build', () => {
  let folder: string

  beforeEach(async () => {
    folder = await mkdtemp(join(tmpdir(), 'inkpact-assets-'))
  })
  afterEach(() => rm(folder, { recursive: true, force: true }))

  it('writes a Brotli and a gzip copy of a script and a stylesheet, and leaves the file itself', async () => {
    const script = 'export const greeting = "hello";\n'.repeat(200)
    const styles = '.a { color: red }\n'.repeat(200)
    await writeFile(join(folder, 'app-abc123.js'), script)
    await writeFile(join(folder, 'app-abc123.css'), styles)

    await writeCompressedCopies(folder)

    expect((await readdir(folder)).sort()).toEqual([
      'app-abc123.css',
      'app-abc123.css.br',
      'app-abc123.css.gz',
      'app-abc123.js',
      'app-abc123.js.br',
      'app-abc123.js.gz',
    ])
    expect(await readFile(join(folder, 'app-abc123.js'), 'utf8')).toBe(script)
    const brotli = await readFile(join(folder, 'app-abc123.js.br'))
    const gzip = await readFile(join(folder, 'app-abc123.js.gz'))
    expect(brotliDecompressSync(brotli).toString()).toBe(script)
    expect(gunzipSync(gzip).toString()).toBe(script)
    expect(brotli.length).toBeLessThan(script.length / 4)
  })

  it('leaves small files and files that are compressed already', async () => {
    await writeFile(join(folder, 'small.js'), 'export {}')
    await writeFile(join(folder, 'photo.png'), Buffer.alloc(5000))

    await writeCompressedCopies(folder)

    expect((await readdir(folder)).sort()).toEqual(['photo.png', 'small.js'])
  })

  it('knows its copies, which the service worker must not list', () => {
    expect(isCompressedCopy('app-abc123.js.br')).toBe(true)
    expect(isCompressedCopy('app-abc123.js.gz')).toBe(true)
    expect(isCompressedCopy('app-abc123.js')).toBe(false)
  })
})
