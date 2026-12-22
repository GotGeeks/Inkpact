import { resolve } from 'node:path'

/** The administrator the setup project creates; every other project signs in as this account. */
export const ADMIN = {
  setupCode: 'E2ESETUP',
  email: 'admin@example.com',
  displayName: 'E2E Admin',
  password: 'correct horse battery staple',
  workspaceName: 'E2E workspace',
} as const

/** The signed-in browser state saved by the setup project. */
export const AUTH_STATE_FILE = resolve(import.meta.dirname, '.auth/admin.json')

/**
 * A second account, for tests that need a workspace of their own (`openOwnWorkspace`): an account may own only fifty
 * workspaces, and the specs that share and invite use up most of the administrator's in one run.
 */
export const SOLO = {
  email: 'solo@example.com',
  displayName: 'E2E Solo',
  password: 'another correct horse battery',
} as const

/** The signed-in browser state of the second account, saved by the setup project. */
export const SOLO_STATE_FILE = resolve(import.meta.dirname, '.auth/solo.json')

export const SIGNED_OUT: { cookies: []; origins: [] } = { cookies: [], origins: [] }
