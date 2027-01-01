// Builds the website into _site/ (or the folder that is given): the pages of site/pages, the guides of docs/guides, and the
// gallery of docs/screenshots. `pnpm site:build`; .github/workflows/pages.yml publishes the result.
import { cpSync, mkdirSync, readdirSync, rmSync, writeFileSync } from 'node:fs'
import { basename, dirname, join, resolve } from 'node:path'
import { problems } from './check.mjs'
import { isGuide, readIndex } from './index.mjs'
import { icon, layout } from './layout.mjs'
import { codeBlock, escapeHtml, headings, render, sections, shot, siteLink, sitePath } from './markdown.mjs'
import { RAW, REPOSITORY, ROOT, SHOTS_FOLDER, SITE, brandMark, brandName, read, tokens } from './repo.mjs'
import { deadLinks } from './output.mjs'

export function build(out) {
  const wrong = problems()
  if (wrong.length > 0) throw new Error(`The documentation needs a look:\n  ${wrong.join('\n  ')}`)

  // Emptied and not removed, so that a preview server in it goes on.
  mkdirSync(out, { recursive: true })
  for (const name of readdirSync(out)) rmSync(join(out, name), { recursive: true, force: true })

  const pages = new Map()
  const add = (page) => pages.set(page.path, layout(page))
  const groups = readIndex()

  for (const name of readdirSync(join(ROOT, 'site/pages'))) add(written(name))
  add(guidesPage(groups))
  const guides = groups.flatMap((group) => group.rows.filter(isGuide))
  guides.forEach((row, at) => add(guidePage(row, groups, guides[at - 1], guides[at + 1])))
  add(galleryPage())

  for (const [path, html] of pages) write(out, path, html)
  write(out, 'assets/tokens.css', tokens())
  write(out, 'guides/search-index.js', `export default ${JSON.stringify(guides.flatMap(({ file }) => searchable(file, read(file))))}\n`)
  write(out, 'sitemap.xml', sitemap([...pages.keys()]))
  // Served as it is: no Jekyll.
  write(out, '.nojekyll', '')
  cpSync(join(ROOT, 'site/assets'), join(out, 'assets'), { recursive: true })
  cpSync(join(ROOT, 'web/public/icons'), join(out, 'icons'), { recursive: true })
  cpSync(join(ROOT, SHOTS_FOLDER), join(out, 'screenshots'), {
    recursive: true,
    filter: (source) => !source.endsWith('.md'),
  })

  const dead = deadLinks(out)
  if (dead.length > 0) throw new Error(`The website has links that lead nowhere:\n  ${dead.join('\n  ')}`)
  return pages.size
}

function write(out, path, text) {
  const file = join(out, path)
  mkdirSync(dirname(file), { recursive: true })
  writeFileSync(file, text)
}

/**
 * A page of site/pages: HTML that starts with a comment holding its title and description, and has short tags for what the
 * build knows: `{{icon name}}`, `{{logo}}` (the mark and the name), `{{shot name | description}}` (`{{hero name | description}}` for one at the top of a page) and
 * `{{code language}} ... {{/code}}`.
 */
function written(name) {
  const source = read(`site/pages/${name}`)
  const head = /^<!--\n([\s\S]*?)\n-->\n/.exec(source)
  if (!head) throw new Error(`site/pages/${name} has to start with a comment that holds its title and description`)
  const { title, description, nav } = Object.fromEntries(
    head[1].split('\n').map((line) => [line.slice(0, line.indexOf(':')), line.slice(line.indexOf(':') + 1).trim()]),
  )
  // The page for an address that does not exist is shown at any depth, so its links are whole.
  const root = name === '404.html' ? new URL(SITE).pathname : ''
  const body = source
    .slice(head[0].length)
    .replace(/\{\{icon (\w+)\}\}/g, (_, icons) => icon(icons))
    .replaceAll('{{logo}}', `<span class="logo">${brandMark()}${brandName()}</span>`)
    .replace(/\{\{(shot|hero) ([\w-]+) \| ([^}]+)\}\}/g, (_, kind, file, alt) => shot(file, alt, { root, eager: kind === 'hero' }))
    .replace(/\{\{code (\w+)\}\}\n([\s\S]*?)\{\{\/code\}\}/g, (_, language, code) => codeBlock(code, language))
    .replaceAll('{{root}}', root)
    .replaceAll('{{repository-raw}}', RAW)
    .replaceAll('{{repository}}', REPOSITORY)
  return { title, description, nav, path: name, body, root: root || undefined }
}

/** The address of a row of the index, from a page in guides/. */
const addressOf = (row) => siteLink(row.href, 'docs/README.md', '../')

/** What the search finds of a guide: each heading with the text under it, addressed from a page in guides/. */
export function searchable(file, markdown) {
  const page = basename(sitePath(file))
  const parts = sections(markdown)
  return parts.map(({ level, id, title, text }) => ({
    href: level === 1 ? page : `${page}#${id}`,
    guide: parts[0].title,
    title,
    text,
  }))
}

/** The search box of the guides (assets/search.js). Without a script it is not shown. */
const searchBox = () => `<form class="search" role="search">
<input type="search" aria-label="Search the guides" placeholder="Search the guides" autocomplete="off" spellcheck="false">
<div class="search-panel" hidden><p class="search-status" role="status"></p><ul></ul></div>
</form>
<script type="module" src="../assets/search.js"></script>`

function guidesPage(groups) {
  const { title, lead, leadHtml } = render(read('docs/README.md'), { file: 'docs/README.md', root: '../' })
  const body = `<div class="page-head"><div class="wide"><h1>${escapeHtml(title)}</h1><p class="lead">${leadHtml}</p>
${searchBox()}</div></div>
<div class="wide guide-index">
${groups
  .map(
    (group) => `<section><h2>${escapeHtml(group.title)}</h2><ul class="cards">
${group.rows
  .map(
    (row) =>
      `<li><a class="card" href="${addressOf(row)}"><strong>${escapeHtml(row.title)}</strong><span>${escapeHtml(row.about)}</span></a></li>`,
  )
  .join('\n')}
</ul></section>`,
  )
  .join('\n')}
</div>`
  return { title: 'Guides', description: lead, nav: 'guides', path: 'guides/index.html', body }
}

function guidePage(row, groups, before, after) {
  const { title, lead, leadHtml, body, toc } = render(read(row.file), { file: row.file, root: '../' })
  const menu = groups
    .map((group) => ({ ...group, rows: group.rows.filter(isGuide) }))
    .filter((group) => group.rows.length > 0)
    .map(
      (group) => `<p>${escapeHtml(group.title)}</p><ul>
${group.rows
  .map((item) => `<li><a href="${addressOf(item)}"${item === row ? ' aria-current="page"' : ''}>${escapeHtml(item.title)}</a></li>`)
  .join('\n')}
</ul>`,
    )
    .join('\n')
  const contents =
    toc.length > 1
      ? `<nav class="toc" aria-label="On this page"><p>On this page</p><ul>
${toc.map((heading) => `<li><a href="#${heading.id}">${escapeHtml(heading.text)}</a></li>`).join('\n')}
</ul></nav>`
      : ''
  const step = (item, label, kind) =>
    item ? `<a class="card step-${kind}" href="${addressOf(item)}"><span>${label}</span><strong>${escapeHtml(item.title)}</strong></a>` : ''
  const html = `<div class="wide guide">
<div class="guide-side">
${searchBox()}
<details class="guide-menu" data-menu><summary>${icon('menu')}All guides</summary><nav aria-label="Guides">${menu}</nav></details>
</div>
<article class="prose">
<h1>${escapeHtml(title)}</h1>
${leadHtml ? `<p class="lead">${leadHtml}</p>` : ''}
${contents}
${body}
<p class="edit"><a href="${REPOSITORY}/edit/main/${row.file}">Something wrong or missing? Change this page on GitHub</a></p>
<nav class="steps-nav" aria-label="Previous and next guide">${step(before, 'Previous', 'back')}${step(after, 'Next', 'on')}</nav>
</article>
</div>`
  return { title, description: lead || row.about, nav: 'guides', path: siteLink(row.href, 'docs/README.md', ''), body: html }
}

/** The gallery: the same text as docs/screenshots/README.md, up to the part for who takes the pictures. */
function galleryPage() {
  const file = `${SHOTS_FOLDER}/README.md`
  const markdown = read(file)
  const [shown] = markdown.split(/^## Taking new ones$/m)
  if (headings(markdown).length === headings(shown).length)
    throw new Error(`${file} has no part “Taking new ones” any more, where the website stops`)
  const { title, lead, leadHtml, body } = render(shown, { file, root: '' })
  return {
    title,
    description: lead,
    nav: 'screenshots',
    path: 'screenshots.html',
    body: `<div class="page-head"><div class="wide"><h1>${escapeHtml(title)}</h1><p class="lead">${leadHtml}</p></div></div>
<div class="wide prose gallery" data-gallery>${body}</div>`,
  }
}

const sitemap = (paths) => `<?xml version="1.0" encoding="UTF-8"?>
<urlset xmlns="http://www.sitemaps.org/schemas/sitemap/0.9">
${paths
  .filter((path) => path !== '404.html')
  .map((path) => `<url><loc>${SITE}${path.replace(/(^|\/)index\.html$/, '$1')}</loc></url>`)
  .join('\n')}
</urlset>
`

if (import.meta.main) {
  const out = resolve(process.argv[2] ?? join(ROOT, '_site'))
  try {
    console.log(`${build(out)} pages in ${out}`)
  } catch (error) {
    console.error(error.message)
    process.exit(1)
  }
}
