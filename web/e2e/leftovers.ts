import { execFileSync } from 'node:child_process'
import { readdirSync, rmSync, statSync } from 'node:fs'
import { tmpdir } from 'node:os'
import { join, resolve } from 'node:path'

/**
 * What a run of the suite leaves behind: its database in the development container and three folders in the temporary
 * directory, all named after the run (`E2E_RUN_ID`, the time it started in base 36). The run's own are removed when it
 * ends; what an interrupted run left (Ctrl+C skips the teardown) goes at the start of a later one, once it is six hours
 * old (a database by the time in its name, a folder by when it last changed), so a run started meanwhile in another
 * checkout keeps its own.
 *
 * Only a database the config named itself is touched: with `E2E_DATABASE` (CI) or `E2E_BASE_URL` the database is
 * someone else's. Postgres is reached through `docker compose exec`, as the suite needs the development container
 * anyway and Node has no Postgres client of its own.
 */

export const DATABASE_PREFIX = 'inkpact_e2e_'
const FOLDERS = /^inkpact-e2e-(?:keys|attachments|imports)-([0-9a-z]+)$/
const OLD_AFTER_MS = 6 * 60 * 60 * 1000

const composeFile = resolve(import.meta.dirname, '../../deploy/docker-compose.dev.yml')

/** Whether this run made its own database and folders, which are then its to remove. */
export function ownsItsDatabase(): boolean {
  return !process.env.E2E_DATABASE && !process.env.E2E_BASE_URL
}

const EARLIEST = Date.UTC(2024, 0, 1)

/**
 * The time a run started, from its id, or null for an id that is not one: a name only looks like the suite's, or someone
 * set `E2E_RUN_ID` by hand (such an id read in base 36 is no plausible time). Those are never removed by age.
 */
export function startedAt(runId: string, now: number = Date.now()): number | null {
  if (!/^[0-9a-z]+$/.test(runId)) return null
  const time = parseInt(runId, 36)
  return time >= EARLIEST && time <= now + OLD_AFTER_MS ? time : null
}

/** A database of another run that is old enough to remove: never the current run's, never a recent one. */
export function isOldLeftover(runId: string, currentRunId: string, now: number): boolean {
  if (runId === currentRunId) return false
  const time = startedAt(runId, now)
  return time !== null && now - time > OLD_AFTER_MS
}

/** A folder of another run, by when it last changed, which also covers ids set by hand. */
export function isOldFolder(runId: string, modified: number, currentRunId: string, now: number) {
  return runId !== currentRunId && now - modified > OLD_AFTER_MS
}

function psql(sql: string): string {
  return execFileSync(
    'docker',
    [
      'compose',
      '-f',
      composeFile,
      'exec',
      '-T',
      'postgres',
      'psql',
      '-U',
      'postgres',
      '-v',
      'ON_ERROR_STOP=1',
      '-tAc',
      sql,
    ],
    { encoding: 'utf8', stdio: ['ignore', 'pipe', 'pipe'] },
  )
}

/** Drops the databases, forcing their connections closed: the run's own server is still running at the teardown. */
export function dropDatabases(runIds: string[]) {
  for (const runId of runIds) {
    if (!/^[0-9a-z]+$/.test(runId)) continue
    psql(`DROP DATABASE IF EXISTS "${DATABASE_PREFIX}${runId}" WITH (FORCE)`)
  }
}

/** The run ids of the databases in the development container that look like the suite's. */
export function databaseRunIds(): string[] {
  return psql(`SELECT datname FROM pg_database WHERE datname LIKE 'inkpact\\_e2e\\_%'`)
    .split(/\r?\n/)
    .map((name) => name.trim())
    .filter((name) => name.startsWith(DATABASE_PREFIX))
    .map((name) => name.slice(DATABASE_PREFIX.length))
}

/**
 * Removes the temporary folders `select` picks, by run id and the time the folder last changed. A file the server still
 * holds open stays; the next sweep takes it.
 */
export function removeFolders(select: (runId: string, modified: number) => boolean) {
  for (const entry of readdirSync(tmpdir())) {
    const runId = FOLDERS.exec(entry)?.[1]
    if (!runId) continue
    const path = join(tmpdir(), entry)
    try {
      if (!select(runId, statSync(path).mtimeMs)) continue
      rmSync(path, { recursive: true, force: true })
    } catch (error) {
      console.warn(`Could not remove ${entry}:`, error)
    }
  }
}

/** Cleaning up must never fail the run: a database left behind is the old behaviour, not a broken one. */
export function bestEffort(what: string, work: () => void) {
  try {
    work()
  } catch (error) {
    const reason = error instanceof Error ? error.message.split('\n')[0] : String(error)
    console.warn(`e2e: could not ${what} (${reason}).`)
  }
}
