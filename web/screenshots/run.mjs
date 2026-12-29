// `pnpm screenshots [name ...]`: every shot, or only those with these names (see shots.ts).
import { spawnSync } from 'node:child_process'
import { SHOTS } from './shots.ts'

const names = process.argv.slice(2)
const unknown = names.filter((name) => !SHOTS.some((shot) => shot.name === name))
if (unknown.length > 0) {
  console.error(`No shot is called ${unknown.join(', ')}. There are:`)
  console.error(SHOTS.map((shot) => `  ${shot.name}`).join('\n'))
  process.exit(1)
}

// Playwright gives a filter to the seed as well, so it is named too.
const filter = names.length > 0 ? ['--grep', `(?:^|\\s)(?:the sample|${names.join('|')})$`] : []
const result = spawnSync(
  process.execPath,
  [
    'node_modules/@playwright/test/cli.js',
    'test',
    '--config',
    'playwright.screenshots.config.ts',
    ...filter,
  ],
  { stdio: 'inherit', cwd: new URL('..', import.meta.url) },
)
process.exit(result.status ?? 1)
