// The search of the guides: what the build puts in its index, and what it finds in there. The box itself (assets/search.js) only
// shows it.
import assert from 'node:assert/strict'
import { test } from 'node:test'
import { MAX_RESULTS, markWords, searchParts, searchWords, snippet } from './assets/search-match.js'
import { searchable } from './build.mjs'
import { sections } from './markdown.mjs'

const part = (guide, title, text = '') => ({ href: `${title}.html`, guide, title, text })
const titles = (parts, query) => searchParts(parts, query).map(({ title }) => title)

const PARTS = [
  part('Pages', 'Pages', 'Every note is a page.'),
  part('Pages', 'Move a page', 'Drag it to another page, or use the menu.'),
  part('Configuration', 'Database', 'POSTGRES_HOST is the database server.'),
  part('Sharing', 'Links', 'Who has the link can open the page, also after a move.'),
]

test('the index has each heading with the plain text under it: tables, code, notes and folded parts too', () => {
  const found = sections(
    'Before\n\n# One\n\n- a **bold**\n  word\n\n| Name | Is |\n| --- | --- |\n| <a id="k"></a>`KEY` | [x](y) |\n\n' +
      '## Two\n\n```bash\nrun   it\n```\n\n> [!NOTE]\n> Mind this.\n\n<details>\n<summary>More</summary>\n\nhidden\n\n</details>\n\n' +
      '![A picture](a.webp)\n\n## `Two`',
  )
  assert.deepEqual(
    found.map(({ id, title, text }) => [id, title, text]),
    [
      ['one', 'One', 'a bold word Name Is KEY x'],
      ['two', 'Two', 'run it Mind this. More hidden'],
      ['two-1', 'Two', ''],
    ],
  )
})

test('a part of a guide leads to its heading, and the title to the top of the page', () => {
  assert.deepEqual(searchable('docs/guides/mail.md', '# Mail\n\nGive it *one*.\n\n## Set it up\n\nSo.\n'), [
    { href: 'mail.html', guide: 'Mail', title: 'Mail', text: 'Give it one.' },
    { href: 'mail.html#set-it-up', guide: 'Mail', title: 'Set it up', text: 'So.' },
  ])
})

test('the search finds only what holds every word, whatever the case, also in the name of the guide', () => {
  assert.deepEqual(titles(PARTS, 'DRAG menu'), ['Move a page'])
  assert.deepEqual(titles(PARTS, 'postgres_host'), ['Database'])
  assert.deepEqual(titles(PARTS, 'configuration server'), ['Database'])
  assert.deepEqual(titles(PARTS, 'page kangaroo'), [])
  assert.deepEqual(titles(PARTS, '  '), [])
})

test('a heading comes before a text, the start of a word before its middle, and words together before words apart', () => {
  assert.deepEqual(titles([...PARTS].reverse(), 'move page'), ['Move a page', 'Links'])
  assert.deepEqual(titles([part('A', 'Unlocked'), part('B', 'Locked')], 'lock'), ['Locked', 'Unlocked'])
  assert.deepEqual(titles([part('A', 'One', 'log of the server'), part('B', 'Two', 'the server log')], 'server log'), ['Two', 'One'])
})

test('equal ones keep the order of the menu, and only the best are shown', () => {
  const many = Array.from({ length: 15 }, (_, i) => part('Guide', `Part ${i}`, 'same'))
  assert.deepEqual(titles(many, 'same'), many.slice(0, MAX_RESULTS).map(({ title }) => title))
  // Repeating the words of its heading does not put a guide first.
  const same = [part('To-dos', 'Due dates', 'Pick a day.'), part('Search', 'Due dates', 'It finds due dates.')]
  assert.deepEqual(searchParts(same, 'due date').map(({ guide }) => guide), ['To-dos', 'Search'])
})

test('a result shows the text around the first word found, cut between words', () => {
  const words = 'word '.repeat(40)
  assert.equal(snippet('Every note is a page.', ['page']), 'Every note is a page.')
  const cut = snippet(`${words}needle ${words}`.trim(), ['needle'])
  assert.match(cut, /^… (word )+needle (word )+…$/)
  assert.ok(cut.length < 140)
  assert.match(snippet(words, ['needle']), /^word .* …$/)
  assert.match(snippet(`${'x'.repeat(200)}needle${'y'.repeat(300)}`, ['needle']), /needle/)
})

test('the words are marked, and the text stays as it is', () => {
  const pieces = markWords('Sharing and share (all)', searchWords('share sharing (all)'))
  assert.deepEqual(pieces.filter(({ marked }) => marked).map(({ text }) => text), ['Sharing', 'share', '(all)'])
  assert.equal(pieces.map(({ text }) => text).join(''), 'Sharing and share (all)')
  assert.deepEqual(markWords('text', []), [{ text: 'text', marked: false }])
})
