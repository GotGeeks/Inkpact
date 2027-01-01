import { mkdirSync, readFileSync, writeFileSync } from 'node:fs'
import { resolve } from 'node:path'

/** What the seed leaves for the shots: who is signed in where, and the ids of what it made. Not kept in git. */

/** In the picture of the setup page. The server makes one of its own; this has the same form. */
export const SETUP_CODE = 'H7KQ2MXR'

const folder = resolve(import.meta.dirname, '.state')

export const OWNER_STATE = resolve(folder, 'owner.json')
export const EDITOR_STATE = resolve(folder, 'editor.json')
const SAMPLE = resolve(folder, 'sample.json')

export interface Sample {
  workspaceId: string
  /** Page ids by title. */
  pages: Record<string, string>
  importId: string
  /** The address of a share link and of an invite, without the host. */
  shareLink: string
  inviteLink: string
}

export function keepSample(sample: Sample) {
  mkdirSync(folder, { recursive: true })
  writeFileSync(SAMPLE, JSON.stringify(sample, null, 2))
}

export function readSample(): Sample {
  return JSON.parse(readFileSync(SAMPLE, 'utf8')) as Sample
}
