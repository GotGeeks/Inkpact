// The index of the documentation, docs/README.md: its headings are the groups of guides and its tables their order, for the
// menu of the site too. So a guide has one place where it is listed.
import { parser, textOf } from './markdown.mjs'
import { read } from './repo.mjs'

/** The groups with their rows: `file` is a path in the repository, or null for a link that leads elsewhere. */
export function readIndex(markdown = read('docs/README.md')) {
  const tokens = parser.parse(markdown, {})
  const groups = []
  let row = null
  tokens.forEach((token, at) => {
    if (token.type === 'heading_open' && token.tag === 'h2')
      groups.push({ title: textOf(tokens[at + 1]), rows: [] })
    if (token.type === 'tr_open') row = []
    if (token.type === 'td_open') row.push(tokens[at + 1])
    if (token.type !== 'tr_close' || row.length < 2) return
    const link = row[0].children.find((child) => child.type === 'link_open')
    if (!link) return
    const href = link.attrGet('href')
    groups.at(-1).rows.push({
      href,
      file: /^[a-z]+:/i.test(href) ? null : new URL(href, 'file:///docs/').pathname.slice(1),
      title: textOf(row[0]),
      about: textOf(row[1]),
    })
  })
  return groups.filter((group) => group.rows.length > 0)
}

export const isGuide = (row) => row.file?.startsWith('docs/guides/') ?? false
