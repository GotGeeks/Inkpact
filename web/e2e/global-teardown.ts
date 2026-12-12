import { bestEffort, dropDatabases, ownsItsDatabase, removeFolders } from './leftovers'

/** After the tests: this run's database and folders (see `leftovers.ts`). */
export default function globalTeardown() {
  const current = process.env.E2E_RUN_ID
  if (!current || !ownsItsDatabase()) return
  bestEffort('remove this run’s database', () => dropDatabases([current]))
  removeFolders((runId) => runId === current)
}
