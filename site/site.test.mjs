// The website's own code: what it makes of a guide, and that each check of the documentation notices what it is for. Whether the
// guides themselves are right is what the build says (`pnpm docs:check` does both).
import assert from 'node:assert/strict'
import { Buffer } from 'node:buffer'
import { mkdirSync, mkdtempSync, rmSync, writeFileSync } from 'node:fs'
import { tmpdir } from 'node:os'
import { join } from 'node:path'
import { test } from 'node:test'
import { linkProblems, menuProblems, settingProblems } from './check.mjs'
import { isGuide, readIndex } from './index.mjs'
import { layout } from './layout.mjs'
import { anchors, headings, render, siteLink, slug } from './markdown.mjs'
import { deadLinks } from './output.mjs'
import { appTabs, appTexts, brandMark, icon, plainText, read, tokens, webpSize } from './repo.mjs'

const GUIDE = { file: 'docs/guides/x.md', root: '../' }

test('an anchor is the one GitHub makes', () => {
  assert.equal(slug('1. Get the two files'), '1-get-the-two-files')
  assert.equal(slug('Forgot your password?'), 'forgot-your-password')
  assert.equal(slug('Café & thé'), 'café--thé')
  const used = new Map()
  assert.deepEqual([slug('Search', used), slug('Search', used), slug('Search', used)], ['search', 'search-1', 'search-2'])
})

test('headings give their text without marks, and an anchor can be set by hand', () => {
  assert.deepEqual(headings('# The `log`\n\n## Two'), [
    { level: 1, text: 'The log', id: 'the-log' },
    { level: 2, text: 'Two', id: 'two' },
  ])
  assert.ok(anchors('| <a id="unraid"></a>Unraid |').has('unraid'))
})

test('a link leads to the page on the site, and otherwise to GitHub', () => {
  assert.equal(siteLink('mail.md#set-it-up', GUIDE.file, '../'), '../guides/mail.html#set-it-up')
  assert.equal(siteLink('../README.md', GUIDE.file, '../'), '../guides/index.html')
  assert.equal(siteLink('../threat-model.md', GUIDE.file, '../'), 'https://github.com/GotGeeks/Inkpact/blob/main/docs/threat-model.md')
  assert.equal(siteLink('https://example.org/a.md', GUIDE.file, '../'), 'https://example.org/a.md')
  assert.equal(siteLink('#here', GUIDE.file, '../'), '#here')
})

test('a guide gives its title, the paragraph under it, its text and its contents', () => {
  const page = render('# Mail\n\nGive it *one*.\n\nMore.\n\n## Set it up\n\n### Deeper\n', GUIDE)
  assert.equal(page.title, 'Mail')
  assert.equal(page.lead, 'Give it one.')
  assert.equal(page.leadHtml, 'Give it <em>one</em>.')
  assert.match(page.body, /^<p>More\.<\/p>/)
  assert.match(page.body, /<h2 id="set-it-up"><a class="anchor" href="#set-it-up">Set it up<\/a><\/h2>/)
  assert.deepEqual(page.toc.map((heading) => heading.id), ['set-it-up'])
})

test('a note of GitHub becomes one here, with what is in it, and a quote stays a quote', () => {
  const { body } = render('# T\n\nLead.\n\n> [!WARNING]\n> Mind **this**.\n>\n> - and this\n\n> Said someone.\n', GUIDE)
  assert.match(body, /<aside class="callout callout-warning">.*<p class="callout-label">Warning<\/p>/s)
  assert.match(body, /Mind <strong>this<\/strong>\./)
  assert.match(body, /<li>and this<\/li>\n<\/ul>\n<\/div><\/aside>/)
  assert.match(body, /<blockquote>\n<p>Said someone\.<\/p>\n<\/blockquote>/)
  assert.doesNotMatch(body, /\[!/)
})

test('a screenshot has its size and description, and its light version for who has a light system', () => {
  const { body } = render('# T\n\nLead.\n\n![A page "with" a table](../screenshots/desktop-page.webp)\n', GUIDE)
  assert.match(body, /href="\.\.\/screenshots\/desktop-page\.webp" data-shot/)
  assert.match(body, /<source media="\(prefers-color-scheme: light\)" srcset="\.\.\/screenshots\/desktop-page-light\.webp">/)
  assert.match(body, /alt="A page &quot;with&quot; a table" width="1920" height="1200" loading="lazy"/)
  const phone = render('# T\n\nLead.\n\n<img src="../screenshots/phone-offline.webp" alt="On a phone" width="260">\n', GUIDE).body
  assert.match(phone, /class="shot shot-phone"/)
  assert.throws(() => render('# T\n\nLead.\n\n![Something else](photo.png)\n', GUIDE), /only screenshots/)
})

test('code is shown as it is, with a button that copies it', () => {
  const { body } = render('# T\n\nLead.\n\n```bash\necho "<b>" && ls\n```\n', GUIDE)
  assert.match(body, /<span>Terminal<\/span><button type="button" class="copy" data-copy hidden>/)
  assert.match(body, /<code>echo &quot;&lt;b&gt;&quot; &amp;&amp; ls\n<\/code>/)
})

test('the index gives the groups and their guides, in order', () => {
  const groups = readIndex('# G\n\n## One\n\n| Guide | What |\n| --- | --- |\n| [A](guides/a.md) | About `a` |\n| [B](https://example.org) | B |\n\n## Empty\n')
  assert.deepEqual(groups, [
    {
      title: 'One',
      rows: [
        { href: 'guides/a.md', file: 'docs/guides/a.md', title: 'A', about: 'About a' },
        { href: 'https://example.org', file: null, title: 'B', about: 'B' },
      ],
    },
  ])
  assert.deepEqual(groups[0].rows.map(isGuide), [true, false])
})

test('check: a link to a file or heading that is not there, and a picture without a description', () => {
  const there = { exists: (file) => file === 'docs/guides/mail.md', anchorsOf: () => new Set(['set-it-up']) }
  const check = (markdown) => linkProblems(markdown, GUIDE.file, there)
  assert.deepEqual(check('[a](mail.md) [b](mail.md#set-it-up) [c](https://example.org/x)'), [])
  assert.deepEqual(check('[a](gone.md)'), ['the link to gone.md leads to nothing'])
  assert.deepEqual(check('[a](mail.md#gone)'), ['there is no mail.md#gone'])
  assert.equal(check('![](mail.md)').length, 1)
  assert.equal(check('<img src="mail.md" width="260">').length, 1)
  assert.equal(check('<a href="gone.md">x</a>').length, 1)
})

test('check: a way through the menus has the names that the app has', () => {
  const texts = new Set(['Settings', 'About', 'About Inkpact', 'Workspace', 'Members'])
  assert.deepEqual(menuProblems('Go to **Settings → About**, or **anything**.', texts), [])
  assert.deepEqual(menuProblems('Go to **Settings → Info**.', texts), ['the app has no text “Info” (in “Settings → Info”)'])
  const tabs = new Map([['Settings', ['About', 'Workspace']]])
  assert.deepEqual(menuProblems('**Settings → About** and **Settings → Workspace → Members**', texts, tabs), [])
  assert.deepEqual(menuProblems('**Settings → About Inkpact**', texts, tabs), [
    'Settings has no tab “About Inkpact” (in “Settings → About Inkpact”)',
  ])
  assert.ok(appTabs().get('Settings').includes('Workspace'))
  assert.ok(appTabs().get('Administration').includes('Backups'))
  assert.ok(appTexts().has('Settings'))
  assert.equal(plainText('Delete my account…'), 'Delete my account')
})

test('check: a setting is one that the server reads', () => {
  const sources = ['GetSection("Trash") int RetentionDays', 'config["Network:ForwardLimit"]', 'configuration.GetConnectionString("Inkpact")']
  assert.deepEqual(settingProblems('`Trash__RetentionDays` `Network__ForwardLimit` `ConnectionStrings__Inkpact`', sources), [])
  assert.deepEqual(settingProblems('`Trash__Days` and `Trash__Days`', sources), ['the server has no setting Trash__Days'])
  assert.deepEqual(settingProblems('`Bin__RetentionDays`', sources), ['the server has no setting Bin__RetentionDays'])
})

test('the size of a WebP comes from its header, in each of its three forms', () => {
  const file = (kind, fill) => {
    const bytes = Buffer.alloc(40)
    bytes.write('RIFF', 0, 'latin1')
    bytes.write(`WEBP${kind}`, 8, 'latin1')
    fill(bytes)
    return bytes
  }
  const size = { width: 1920, height: 1200 }
  assert.deepEqual(webpSize(file('VP8 ', (b) => (b.writeUInt16LE(1920, 26), b.writeUInt16LE(1200, 28)))), size)
  assert.deepEqual(webpSize(file('VP8L', (b) => b.writeUInt32LE((1919 | (1199 << 14)) >>> 0, 21))), size)
  assert.deepEqual(webpSize(file('VP8X', (b) => (b.writeUIntLE(1919, 24, 3), b.writeUIntLE(1199, 27, 3)))), size)
  assert.throws(() => webpSize(Buffer.from('not a picture at all')), /Not a WebP/)
})

test('the colours and icons are those of the app', () => {
  assert.match(tokens(), /--color-surface-canvas: ?light-dark\(/)
  assert.match(icon('search'), /<svg/)
  assert.throws(() => icon('no-such-icon'))
})

test('the brand page names the colours that the logo has', () => {
  const source = tokens() + read('web/src/brand/mark.ts')
  const named = read('site/pages/brand.html').match(/#[0-9a-f]{6}/g)
  assert.ok(named.length >= 7)
  assert.deepEqual(named.filter((colour) => !source.includes(colour)), [])
  assert.match(brandMark(), /<path d="M[^"]+"\/><path transform="matrix/)
})

test('a page loads nothing from elsewhere, and has no script or style in it', () => {
  const html = layout({ title: 'T', description: 'A "quote"', path: 'guides/x.html', nav: 'guides', body: '<h1>T</h1>' })
  assert.match(html, /default-src 'none'/)
  assert.match(html, /content="A &quot;quote&quot;"/)
  assert.match(html, />Ink<span class="brand-accent">pact<\/span>/)
  assert.doesNotMatch(html, /<style|\sstyle=|\son\w+=/)
  assert.doesNotMatch(html, /<(?:script|img|link rel="(?:icon|stylesheet|apple-touch-icon)")[^>]*(?:src|href)="https?:/)
  assert.match(html, /<a href="\.\.\/guides\/index\.html" aria-current="page">Guides<\/a>/)
})

test('the last look finds a link of the built website that leads nowhere', () => {
  const out = mkdtempSync(join(tmpdir(), 'inkpact-site-'))
  try {
    mkdirSync(join(out, 'guides'))
    writeFileSync(join(out, 'index.html'), '<a href="guides/a.html#one">a</a> <a href="guides/a.html#two">b</a> <img src="gone.webp">')
    writeFileSync(join(out, 'guides/a.html'), '<h2 id="one">One</h2> <a href="../index.html">home</a> <a href="/Inkpact/index.html">home</a>')
    assert.deepEqual(deadLinks(out), ['index.html: guides/a.html#two', 'index.html: gone.webp'])
  } finally {
    rmSync(out, { recursive: true, force: true })
  }
})
