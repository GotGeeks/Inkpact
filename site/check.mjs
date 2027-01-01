// What is wrong with the documentation: links that lead nowhere, guides that are not in the index, pictures that are missing,
// left over or without a description, and names of menus and settings that the app does not have (any more). `site/build.mjs`
// stops on any of them, and so do `pnpm docs:check` and CI.
import { readdirSync } from 'node:fs'
import { join, posix } from 'node:path'
import { SHOTS, filesOf } from '../web/screenshots/shots.ts'
import { readIndex } from './index.mjs'
import { anchors, parser } from './markdown.mjs'
import { ROOT, SHOTS_FOLDER, appTabs, appTexts, exists, guideFiles, plainText, read } from './repo.mjs'

/** The files that someone who uses, runs or helps with Inkpact reads. The plan and its run cards are not checked. */
export const documents = () => [
  'README.md',
  'docs/README.md',
  'docs/self-hosting.md',
  'docs/style-guide.md',
  `${SHOTS_FOLDER}/README.md`,
  '.github/ACCESSIBILITY.md',
  '.github/CONTRIBUTING.md',
  '.github/SECURITY.md',
  '.github/CODE_OF_CONDUCT.md',
  ...guideFiles(),
]

export function problems() {
  const found = []
  const known = new Map()
  const anchorsOf = (file) => {
    if (!known.has(file)) known.set(file, anchors(read(file)))
    return known.get(file)
  }
  for (const file of documents()) {
    const markdown = read(file)
    const say = (text) => found.push(`${file}: ${text}`)
    linkProblems(markdown, file, { exists, anchorsOf }).forEach(say)
    if (guideFiles().includes(file)) menuProblems(markdown, appTexts(), appTabs()).forEach(say)
    settingProblems(markdown, serverSource()).forEach(say)
  }
  return [...found, ...indexProblems(), ...shotProblems()]
}

/** Every link and picture of a Markdown file: its address, and for a picture its description. */
export function references(markdown) {
  const list = []
  const walk = (tokens) => {
    for (const token of tokens) {
      if (token.type === 'link_open') list.push({ href: token.attrGet('href') })
      if (token.type === 'image') list.push({ href: token.attrGet('src'), alt: token.content })
      if (token.type === 'html_block' || token.type === 'html_inline') {
        for (const [, attributes] of token.content.matchAll(/<(?:img|source)\s([^>]*)>/g)) {
          const value = (name) => new RegExp(`${name}="([^"]*)"`).exec(attributes)?.[1]
          if (value('srcset')) list.push({ href: value('srcset') })
          else list.push({ href: value('src') ?? '', alt: value('alt') ?? '' })
        }
        for (const [, href] of token.content.matchAll(/<a\s[^>]*href="([^"]*)"/g)) list.push({ href })
      }
      if (token.children) walk(token.children)
    }
  }
  walk(parser.parse(markdown, {}))
  return list
}

export function linkProblems(markdown, file, { exists, anchorsOf }) {
  return references(markdown).flatMap(({ href, alt }) => {
    const wrong = []
    if (alt !== undefined && alt.trim().length < 10) wrong.push(`${href} needs a description (alt text) of what it shows`)
    if (/^[a-z]+:/i.test(href)) return wrong
    const [path, anchor] = href.split('#')
    const target = path ? posix.normalize(posix.join(posix.dirname(file), path)) : file
    if (!exists(target)) return [...wrong, `the link to ${href} leads to nothing`]
    if (anchor && target.endsWith('.md') && !anchorsOf(target).has(anchor)) wrong.push(`there is no ${href}`)
    return wrong
  })
}

/**
 * A way through the menus stands in bold with arrows (**Settings → About**), and each part of it has to be a text of the app: a
 * button that gets another name fails here, and not with a reader. After a page with tabs comes the name of a tab.
 */
export function menuProblems(markdown, texts, tabs = new Map()) {
  return [...markdown.matchAll(/\*\*([^*\n]*→[^*\n]*)\*\*/g)].flatMap(([, path]) => {
    const parts = path.split('→').map((part) => part.trim())
    return parts.flatMap((part, i) => {
      if (!texts.has(plainText(part))) return [`the app has no text “${part}” (in “${path}”)`]
      const among = tabs.get(parts[i - 1])
      return among && !among.includes(part) ? [`${parts[i - 1]} has no tab “${part}” (in “${path}”)`] : []
    })
  })
}

/** Every setting that is named (`Trash__RetentionDays`) has to be one that the server reads. */
export function settingProblems(markdown, sources) {
  const names = new Set([...markdown.matchAll(/\b([A-Z][A-Za-z]+(?:__[A-Za-z0-9]+)+)\b/g)].map((match) => match[1]))
  return [...names].flatMap((name) => {
    const parts = name.split('__').filter((part) => !/^\d+$/.test(part))
    // .NET has a method of its own for these: GetConnectionString("Inkpact").
    const section = parts[0] === 'ConnectionStrings' ? /GetConnectionString\(/ : new RegExp(`"${parts[0]}[":]`)
    const key = new RegExp(`\\b${parts.at(-1)}\\b`)
    return sources.some((text) => section.test(text) && key.test(text)) ? [] : [`the server has no setting ${name}`]
  })
}

let source
const serverSource = () =>
  (source ??= ['server/src/Inkpact.Api', 'server/src/Inkpact.Data']
    .flatMap((folder) =>
      readdirSync(join(ROOT, folder), { recursive: true })
        .map((name) => `${folder}/${name.replaceAll('\\', '/')}`)
        .filter((name) => /(?:\.cs|appsettings\.json)$/.test(name) && !/\/(?:bin|obj|data)\//.test(name)),
    )
    .map(read))

function indexProblems() {
  const listed = readIndex().flatMap((group) => group.rows.map((row) => row.file))
  return guideFiles()
    .filter((file) => !listed.includes(file))
    .map((file) => `docs/README.md: ${file} is not in one of its tables, so nobody finds it`)
}

function shotProblems() {
  const present = readdirSync(join(ROOT, SHOTS_FOLDER)).filter((name) => name.endsWith('.webp'))
  const expected = SHOTS.flatMap(filesOf)
  const gallery = read(`${SHOTS_FOLDER}/README.md`)
  return [
    ...expected
      .filter((name) => !present.includes(name))
      .map((name) => `${SHOTS_FOLDER}/${name} is missing: pnpm screenshots takes it`),
    ...present
      .filter((name) => !expected.includes(name))
      .map((name) => `${SHOTS_FOLDER}/${name} is of no shot in web/screenshots/shots.ts: delete it`),
    ...expected
      .filter((name) => !name.endsWith('-light.webp') && !gallery.includes(name))
      .map((name) => `${SHOTS_FOLDER}/README.md does not show ${name}`),
  ]
}
