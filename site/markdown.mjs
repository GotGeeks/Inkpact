// Markdown to HTML for the guides, as GitHub shows it: the same anchors, notes (`> [!NOTE]`) and relative links, so a guide
// reads the same there and here. A link to another file of the repository leads to its page on the site, or to GitHub.
import MarkdownIt from 'markdown-it'
import { dirname, posix } from 'node:path'
import { REPOSITORY, SHOTS_FOLDER, exists, icon, shotSize } from './repo.mjs'

export const parser = new MarkdownIt({ html: true })

export const escapeHtml = (text) =>
  text.replaceAll('&', '&amp;').replaceAll('<', '&lt;').replaceAll('>', '&gt;').replaceAll('"', '&quot;')

/** The anchor GitHub gives a heading. `used` numbers the ones that come twice. */
export function slug(text, used = new Map()) {
  const base = text
    .trim()
    .toLowerCase()
    .replace(/[^\p{L}\p{M}\p{N}\p{Pc}\- ]/gu, '')
    .replaceAll(' ', '-')
  const times = used.get(base) ?? 0
  used.set(base, times + 1)
  return times === 0 ? base : `${base}-${times}`
}

/** The text of an inline token, without its marks. */
export const textOf = (token) =>
  (token.children ?? [])
    .map((child) => (child.type === 'softbreak' || child.type === 'hardbreak' ? ' ' : child.content))
    .join('')

/** The headings of a Markdown file with their anchors, and the anchors set by hand (`<a id="...">`). */
export function headings(markdown) {
  const tokens = parser.parse(markdown, {})
  const used = new Map()
  return tokens.flatMap((token, at) =>
    token.type === 'heading_open'
      ? [{ level: Number(token.tag.slice(1)), text: textOf(tokens[at + 1]), id: slug(textOf(tokens[at + 1]), used) }]
      : [],
  )
}

/** What the reader sees of a text: without the HTML in it, and without the descriptions of pictures. */
const shownText = (token) =>
  textOf({ children: (token.children ?? []).filter((child) => child.type !== 'html_inline' && child.type !== 'image') })

/** Each heading with the plain text under it, tables, code and folded parts included, for the search. */
export function sections(markdown) {
  const found = headings(markdown).map(({ level, id, text }) => ({ level, id, title: text, under: [] }))
  let at = -1
  parser.parse(markdown, {}).forEach((token, i, tokens) => {
    if (token.type === 'heading_open') at++
    if (at < 0) return
    const { under } = found[at]
    if (token.type === 'inline' && tokens[i - 1].type !== 'heading_open')
      under.push(shownText(token).replace(/^\[!(?:NOTE|TIP|IMPORTANT|WARNING)\]/, ''))
    if (token.type === 'fence' || token.type === 'code_block') under.push(token.content)
    if (token.type === 'html_block')
      under.push(...[...token.content.matchAll(/<summary>([^<]*)<\/summary>/g)].map((match) => match[1]))
  })
  return found.map(({ under, ...heading }) => ({ ...heading, text: under.join(' ').replace(/\s+/g, ' ').trim() }))
}

export const anchors = (markdown) =>
  new Set([
    ...headings(markdown).map((heading) => heading.id),
    ...[...markdown.matchAll(/<a id="([^"]+)"/g)].map((match) => match[1]),
  ])

/** Where a file of the repository is on the site, from the site's root, or null when it is only on GitHub. */
export function sitePath(file) {
  if (file === 'docs/README.md') return 'guides/index.html'
  if (file === `${SHOTS_FOLDER}/README.md`) return 'screenshots.html'
  if (/^docs\/guides\/[^/]+\.md$/.test(file)) return `guides/${posix.basename(file, '.md')}.html`
  return null
}

/** A link in a file of the repository, as it has to be on the page made of that file. `root` leads to the site's root. */
export function siteLink(href, file, root) {
  if (/^(?:[a-z]+:|#)/i.test(href)) return href
  const [path, anchor] = href.split('#')
  const target = posix.normalize(posix.join(dirname(file).replaceAll('\\', '/'), path))
  const page = sitePath(target)
  const address = page ? root + page : `${REPOSITORY}/blob/main/${target}`
  return anchor ? `${address}#${anchor}` : address
}

/**
 * A screenshot: a link to the picture itself (site.js shows it large in place), in the light version for a reader whose system
 * is light, when there is one. With its size, so that the text does not jump when it arrives.
 */
export function shot(name, alt, { root = '', eager = false, className = '' } = {}) {
  const file = `${name}.webp`
  const { width, height } = shotSize(file)
  const light = exists(`${SHOTS_FOLDER}/${name}-light.webp`)
  const source = light
    ? `<source media="(prefers-color-scheme: light)" srcset="${root}screenshots/${name}-light.webp">`
    : ''
  const kind = name.startsWith('phone-') ? 'shot shot-phone' : 'shot'
  return (
    `<a class="${[kind, className].filter(Boolean).join(' ')}" href="${root}screenshots/${file}" data-shot>` +
    `<picture>${source}<img src="${root}screenshots/${file}" alt="${escapeHtml(alt)}" width="${width}" height="${height}"` +
    `${eager ? ' fetchpriority="high"' : ' loading="lazy"'}></picture></a>`
  )
}

const CALLOUTS = {
  NOTE: ['Note', 'info'],
  TIP: ['Tip', 'check'],
  IMPORTANT: ['Important', 'info'],
  WARNING: ['Warning', 'warning'],
}

/** A Markdown file as the parts of a page: its title, the paragraph under it, the rest, and its headings. */
export function render(markdown, { file, root = '' }) {
  const env = {}
  const tokens = parser.parse(markdown, env)
  const list = headings(markdown)
  const next = list[Symbol.iterator]()
  const image = (src, alt) => {
    const name = /([^/]+)\.webp$/.exec(src)?.[1]
    if (!name) throw new Error(`${file}: only screenshots can be shown, not ${src}`)
    return shot(name, alt, { root })
  }

  const md = new MarkdownIt({ html: true })
  const rules = md.renderer.rules
  const plain = (all, at, options, _, self) => self.renderToken(all, at, options)
  rules.heading_open = (all, at) => {
    const { id } = next.next().value
    return `<${all[at].tag} id="${id}"><a class="anchor" href="#${id}">`
  }
  rules.heading_close = (all, at) => `</a></${all[at].tag}>\n`
  rules.link_open = (all, at, options, state, self) => {
    all[at].attrSet('href', siteLink(all[at].attrGet('href'), file, root))
    return plain(all, at, options, state, self)
  }
  rules.image = (all, at) => image(all[at].attrGet('src'), all[at].content)
  // A phone's screenshot is an <img> in the Markdown, as only that can say how wide it is on GitHub.
  const html = (all, at) =>
    all[at].content.replace(/<img\s([^>]*)>/g, (_, attributes) => {
      const value = (name) => new RegExp(`${name}="([^"]*)"`).exec(attributes)?.[1] ?? ''
      return image(value('src'), value('alt'))
    })
  rules.html_block = html
  rules.html_inline = html
  rules.table_open = () => '<div class="table-scroll"><table>\n'
  rules.table_close = () => '</table></div>\n'
  rules.fence = (all, at) => codeBlock(all[at].content, all[at].info.trim())
  rules.blockquote_open = (all, at) => {
    const kind = callout(all, at)
    if (!kind) return '<blockquote>\n'
    const [label, name] = CALLOUTS[kind]
    return `<aside class="callout callout-${kind.toLowerCase()}">${icon(name)}<div><p class="callout-label">${label}</p>\n`
  }
  rules.blockquote_close = (all, at) => (all[at].meta?.callout ? '</div></aside>\n' : '</blockquote>\n')

  // The title and the first paragraph go in the head of the page, not in its text.
  const title = list[0]?.level === 1 ? next.next().value.text : ''
  const rest = title ? tokens.slice(3) : tokens
  const hasLead = title && rest[0]?.type === 'paragraph_open' && !/^!?\[|^</.test(rest[1].content)
  const lead = hasLead ? textOf(rest[1]) : ''
  const leadHtml = hasLead ? md.renderer.render([rest[1]], md.options, env) : ''
  return {
    title,
    lead,
    leadHtml,
    body: md.renderer.render(hasLead ? rest.slice(3) : rest, md.options, env),
    toc: list.filter((heading) => heading.level === 2),
  }
}

/** Whether a quote is one of GitHub's notes: then its mark goes, and the end of the quote is told. */
function callout(tokens, at) {
  const inline = tokens[at + 2]
  const kind = /^\[!(NOTE|TIP|IMPORTANT|WARNING)\]/.exec(inline?.content ?? '')?.[1]
  if (!kind) return null
  // The mark is the first text, with the line break after it.
  const rest = inline.children.findIndex((child) => child.type === 'softbreak')
  inline.children = rest < 0 ? [] : inline.children.slice(rest + 1)
  for (let depth = 0, i = at; i < tokens.length; i++) {
    depth += tokens[i].type === 'blockquote_open' ? 1 : tokens[i].type === 'blockquote_close' ? -1 : 0
    if (depth === 0) {
      tokens[i].meta = { callout: true }
      break
    }
  }
  return kind
}

/** A block of code with its language above it and a button that copies it (site.js makes that work, and shows it). */
export function codeBlock(code, language = '') {
  const name = { bash: 'Terminal', yaml: 'YAML', sql: 'SQL', nginx: 'nginx', caddyfile: 'Caddyfile' }[language] ?? language
  return (
    `<div class="code"><div class="code-head"><span>${escapeHtml(name)}</span>` +
    `<button type="button" class="copy" data-copy hidden>${icon('copy')}<span>Copy</span></button></div>` +
    `<pre tabindex="0"><code>${escapeHtml(code)}</code></pre></div>\n`
  )
}
