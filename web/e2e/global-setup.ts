import {
  bestEffort,
  databaseRunIds,
  dropDatabases,
  isOldFolder,
  isOldLeftover,
  ownsItsDatabase,
  removeFolders,
} from './leftovers'

/** Before the tests: what interrupted runs left behind, once it is old (see `leftovers.ts`). */
export default function globalSetup() {
  const current = process.env.E2E_RUN_ID ?? ''
  const now = Date.now()
  const old = (runId: string) => isOldLeftover(runId, current, now)
  if (ownsItsDatabase()) {
    bestEffort('remove the databases of earlier runs', () =>
      dropDatabases(databaseRunIds().filter(old)),
    )
  }
  removeFolders((runId, modified) => isOldFolder(runId, modified, current, now))
}
