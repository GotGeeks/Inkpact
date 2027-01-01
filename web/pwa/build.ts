import { createHash } from 'node:crypto'
import { readFile, readdir, writeFile } from 'node:fs/promises'
import { join, resolve } from 'node:path'
import type { Plugin, ResolvedConfig } from 'vite'
import en from '../src/locales/en.json'
import nl from '../src/locales/nl.json'
import { isCompressedCopy } from './compressAssets'

/** What a notification says, in one language: the push.* keys of the app's translations (run 2.6). */
export interface PushTexts {
  untitled: string
  due: string
  testTitle: string
  testBody: string
}

/** The notification texts of every language the app has, for the worker, which has no vue-i18n. */
export function pushTexts(messages: Record<string, { push: PushTexts }> = { en, nl }) {
  return Object.fromEntries(
    Object.entries(messages).map(([locale, { push }]) => [
      locale,
      {
        untitled: push.untitled,
        due: push.due,
        testTitle: push.testTitle,
        testBody: push.testBody,
      },
    ]),
  ) as Record<string, PushTexts>
}

/** The worker as it is served: its template with the version, the files to cache and the notification texts put in. */
export function workerSource(
  template: string,
  version: string,
  files: string[],
  texts: Record<string, PushTexts> = pushTexts(),
) {
  // A function as the replacement, so a `$` in a translation is not read as a pattern.
  return template
    .replace('__INKPACT_VERSION__', () => version)
    .replace('__INKPACT_FILES__', () => JSON.stringify(files))
    .replace('__INKPACT_PUSH_TEXTS__', () => JSON.stringify(texts))
}

/**
 * The worker precaches the actual build, including lazy routes and the editor. Its version changes
 * when any cached file or the worker changes, so an unchanged worker cannot strand a new shell.
 */
export function offlineShell(): Plugin {
  let config: ResolvedConfig

  return {
    name: 'inkpact-offline-shell',
    apply: 'build',
    configResolved(resolved) {
      config = resolved
    },
    async closeBundle() {
      const output = resolve(config.root, config.build.outDir)
      const assets = (
        await readdir(join(output, 'assets'), { recursive: true, withFileTypes: true })
      )
        // The copies are the server's: the worker asks for the file itself and gets the one its browser takes.
        .filter((entry) => entry.isFile() && !isCompressedCopy(entry.name))
        .map(
          (entry) =>
            `/${join('assets', entry.parentPath.slice(join(output, 'assets').length), entry.name).replaceAll('\\', '/')}`,
        )
        .sort()
      const files = [
        '/index.html',
        '/manifest.webmanifest',
        '/favicon.ico',
        '/icons/logo.svg',
        '/icons/icon-192.png',
        '/icons/icon-512.png',
        '/icons/badge-96.png',
        ...assets,
      ]
      const template = await readFile(join(config.root, 'pwa', 'service-worker.js'), 'utf8')
      const texts = pushTexts()
      const hash = createHash('sha256').update(template).update(JSON.stringify(texts))
      for (const file of files) {
        hash.update(file)
        hash.update(await readFile(join(output, file.slice(1))))
      }
      const worker = workerSource(template, hash.digest('hex').slice(0, 20), files, texts)
      await writeFile(join(output, 'service-worker.js'), worker)
    },
  }
}
