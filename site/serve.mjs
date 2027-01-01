// The website on http://localhost:4173 for while you write: built at the start, and again when a file it is made from changes
// (reload the page to see it). `pnpm site:dev`
import { readFile } from 'node:fs/promises'
import { watch } from 'node:fs'
import { createServer } from 'node:http'
import { extname, join, resolve, sep } from 'node:path'
import { spawnSync } from 'node:child_process'
import { ROOT } from './repo.mjs'

const port = Number(process.env.PORT ?? 4173)
// Not the folder of `pnpm site:build` and `pnpm docs:check`: those would empty it under the server.
const out = join(ROOT, '_site-dev')
const TYPES = {
  '.html': 'text/html; charset=utf-8',
  '.css': 'text/css; charset=utf-8',
  '.js': 'text/javascript; charset=utf-8',
  '.png': 'image/png',
  '.svg': 'image/svg+xml',
  '.webp': 'image/webp',
  '.xml': 'application/xml',
}

// In a process of its own, so that a change to the build's own files counts too.
const build = () => spawnSync(process.execPath, [join(ROOT, 'site/build.mjs'), out], { stdio: 'inherit' })

build()
let waiting
for (const folder of ['docs', 'site', 'web/src/style.css', 'web/src/components/AppIcon.vue', 'web/src/brand', 'web/public/icons'])
  watch(join(ROOT, folder), { recursive: true }, () => {
    clearTimeout(waiting)
    waiting = setTimeout(build, 200)
  })

createServer(async (request, response) => {
  const { pathname } = new URL(request.url, 'http://localhost')
  // As on GitHub Pages, the site is below /Inkpact/; here it is at the root as well.
  const path = decodeURIComponent(pathname).replace(/^\/Inkpact(?=\/)/, '').replace(/\/$/, '/index.html')
  const file = resolve(out, `.${path}`)
  const send = async (status, name) => {
    const bytes = await readFile(name)
    response.writeHead(status, { 'Content-Type': TYPES[extname(name)] ?? 'application/octet-stream' }).end(bytes)
  }
  try {
    if (!file.startsWith(out + sep)) throw new Error('outside the site')
    await send(200, file)
  } catch {
    await send(404, join(out, '404.html')).catch(() => response.writeHead(404).end())
  }
}).listen(port, '127.0.0.1', () => console.log(`http://localhost:${port}`))
