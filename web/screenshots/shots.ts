/**
 * What the screenshots are: the devices and every shot. The steps that bring the app into the state a shot shows are in
 * `steps.ts`, under the same name. This file opens no browser, as the check of the documentation (`site/check.mjs`) reads it
 * too, to say which pictures are missing or left over.
 *
 * Adding one: a line here, its steps in `steps.ts`, `pnpm screenshots <name>`, and a place in
 * `docs/screenshots/README.md`. How it all works is in that file, under "Taking new ones".
 */

export type Device = 'desktop' | 'phone'

export interface Shot {
  /** The file's name, without the device before it and `.webp` after it. */
  name: string
  devices: Device[]
  /**
   * Also taken in the light theme, as `<device>-<name>-light.webp`. The website shows that one to a reader whose system is
   * light, and the dark one to the others.
   */
  light?: boolean
}

const both: Device[] = ['desktop', 'phone']

export const SHOTS: Shot[] = [
  // Before there is an account, so the seed takes this one itself.
  { name: 'setup', devices: ['desktop'] },
  { name: 'login', devices: both },
  { name: 'page', devices: both, light: true },
  { name: 'sidebar', devices: ['phone'], light: true },
  { name: 'together', devices: ['desktop'], light: true },
  { name: 'slash-menu', devices: both },
  { name: 'block-menu', devices: ['desktop'] },
  { name: 'link-picker', devices: ['desktop'] },
  { name: 'icon', devices: ['desktop'] },
  { name: 'search', devices: both, light: true },
  { name: 'commands', devices: ['desktop'] },
  { name: 'tags', devices: ['desktop'] },
  { name: 'todos', devices: both, light: true },
  { name: 'todo-page', devices: ['desktop'] },
  { name: 'history', devices: both, light: true },
  { name: 'trash', devices: ['desktop'] },
  { name: 'share', devices: both },
  { name: 'share-guest', devices: ['phone'] },
  { name: 'invite', devices: ['desktop'] },
  { name: 'invite-open', devices: ['phone'] },
  { name: 'import', devices: ['desktop'] },
  { name: 'import-report', devices: both },
  { name: 'offline', devices: ['phone'] },
  { name: 'account', devices: ['desktop'] },
  { name: 'admin-people', devices: ['desktop'] },
  { name: 'admin-storage', devices: ['desktop'] },
  { name: 'admin-backups', devices: ['desktop'] },
  { name: 'admin-log', devices: ['desktop'] },
]

/** Every file a shot gives. */
export function filesOf(shot: Shot): string[] {
  return shot.devices.flatMap((device) => [
    `${device}-${shot.name}.webp`,
    ...(shot.light ? [`${device}-${shot.name}-light.webp`] : []),
  ])
}
