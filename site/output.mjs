// The last look at the website that was built: every link, picture and file its pages name is there.
import { existsSync, readFileSync, readdirSync } from 'node:fs'
import { join, posix } from 'node:path'
import { SITE } from './repo.mjs'

const BASE = new URL(SITE).pathname

export function deadLinks(out) {
  const files = readdirSync(out, { recursive: true }).map((name) => name.replaceAll('\\', '/'))
  const pages = new Map(
    files.filter((name) => name.endsWith('.html')).map((name) => [name, readFileSync(join(out, name), 'utf8')]),
  )
  const ids = new Map([...pages].map(([name, html]) => [name, new Set([...html.matchAll(/\sid="([^"]+)"/g)].map((m) => m[1]))]))
  return [...pages].flatMap(([name, html]) =>
    [...html.matchAll(/\s(?:href|src|srcset)="([^"]*)"/g)]
      .map((match) => match[1])
      .filter((href) => !/^[a-z]+:/i.test(href))
      .filter((href) => {
        const [path, anchor] = href.split('#')
        const target = path.startsWith(BASE)
          ? path.slice(BASE.length) || 'index.html'
          : path
            ? posix.normalize(posix.join(posix.dirname(name), path))
            : name
        if (!existsSync(join(out, target))) return true
        return Boolean(anchor) && !ids.get(target)?.has(anchor)
      })
      .map((href) => `${name}: ${href}`),
  )
}
