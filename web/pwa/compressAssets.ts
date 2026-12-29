import { readFile, readdir, writeFile } from 'node:fs/promises'
import { join, resolve } from 'node:path'
import { promisify } from 'node:util'
import { brotliCompress, constants, gzip } from 'node:zlib'
import type { Plugin, ResolvedConfig } from 'vite'

/** Below this a file fits in one packet anyway. */
const MIN_BYTES = 1024

/** A file `compressAssets` wrote next to the one it is of: not a file of the app itself. */
export const isCompressedCopy = (name: string) => /\.(?:br|gz)$/.test(name)

const variants = [
  {
    extension: '.br',
    compress: (source: Buffer) =>
      promisify(brotliCompress)(source, {
        params: {
          [constants.BROTLI_PARAM_MODE]: constants.BROTLI_MODE_TEXT,
          [constants.BROTLI_PARAM_QUALITY]: constants.BROTLI_MAX_QUALITY,
          [constants.BROTLI_PARAM_SIZE_HINT]: source.length,
        },
      }),
  },
  {
    extension: '.gz',
    compress: (source: Buffer) => promisify(gzip)(source, { level: constants.Z_BEST_COMPRESSION }),
  },
]

/** Writes a Brotli and a gzip copy next to every script and stylesheet in the folder that is worth it. */
export async function writeCompressedCopies(folder: string) {
  const names = (await readdir(folder)).filter((name) => /\.(?:js|css)$/.test(name))
  await Promise.all(
    names.map(async (name) => {
      const source = await readFile(join(folder, name))
      if (source.length < MIN_BYTES) return
      await Promise.all(
        variants.map(async ({ extension, compress }) =>
          writeFile(join(folder, name + extension), await compress(source)),
        ),
      )
    }),
  )
}

/** The server sends these copies to a browser that takes them (`CompressedAssets.cs`), so no request waits for compressing. */
export function compressAssets(): Plugin {
  let config: ResolvedConfig

  return {
    name: 'inkpact-compress-assets',
    apply: 'build',
    configResolved(resolved) {
      config = resolved
    },
    async closeBundle() {
      await writeCompressedCopies(
        join(resolve(config.root, config.build.outDir), config.build.assetsDir),
      )
    },
  }
}
