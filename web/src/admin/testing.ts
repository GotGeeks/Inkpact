import { flushPromises } from '@vue/test-utils'
import { readFileSync } from 'node:fs'
import { resolve } from 'node:path'
import type { Component } from 'vue'
import type { Locale } from '../i18n'
import { jsonResponse, mountAt, signedIn, state, stubApi, type Route } from '../testing/helpers'
import type { Account, PersonRef, ServerStatus, WorkspaceRef } from './types'

/** What the tests of the administrator's page share: people, and mounting a part as the administrator, Jos. */

export const jos: PersonRef = { id: '1', displayName: 'Jos' }
export const robin: PersonRef = { id: 'r', displayName: 'Robin' }
export const work: WorkspaceRef = { id: 'w1', name: 'Work', owner: jos }
/** One that the administrator cannot see: no name. */
export const robins: WorkspaceRef = { id: 'w2', name: null, owner: robin }

export function account(over: Partial<Account> = {}): Account {
  return {
    id: 'r',
    displayName: 'Robin',
    email: 'robin@example.com',
    isAdmin: false,
    createdAt: '2026-11-01T10:00:00Z',
    // Three days ago, whenever the tests run: a fixed date becomes "last month" one day.
    lastSeenAt: new Date(Date.now() - 3 * 86_400_000).toISOString(),
    hasPassword: true,
    linked: false,
    devices: 2,
    workspaces: 1,
    blockedAt: null,
    quotaBytes: null,
    ...over,
  }
}
export const administrator = account({
  id: '1',
  displayName: 'Jos',
  email: 'jos@example.com',
  isAdmin: true,
})

export const status = (over: Partial<ServerStatus> = {}): ServerStatus => ({
  version: '0.15.0',
  development: false,
  update: null,
  attention: [],
  ...over,
})

export const get = (path: string, body: unknown): Route => ({
  method: 'GET',
  path,
  respond: () => jsonResponse(200, body),
})

export const offline = (method: string, path: string): Route => ({
  method,
  path,
  respond: () => Promise.reject(new TypeError('Failed to fetch')),
})

/** Mounts a part in the document, signed in as the administrator, with these answers of the server. */
export async function openPart(
  component: Component,
  routes: Route[],
  locale: Locale = 'en',
  user: Partial<(typeof signedIn)['user']> = {},
) {
  const fetchMock = stubApi([
    state({ ...signedIn, user: { ...signedIn.user, ...user } }),
    ...routes,
  ])
  const { wrapper, router } = await mountAt(component, '/admin/people', locale, { attach: true })
  await flushPromises()
  const calls = () =>
    fetchMock.mock.calls
      .map(([input, init]) => `${(init as RequestInit)?.method ?? 'GET'} ${String(input)}`)
      .filter((call) => call.includes('/api/admin/'))
  return { wrapper, router, calls }
}

export const words = (text: string) => text.replace(/\s+/g, ' ').trim()

/** The string constants of a C# class: what the server can answer, so that a new one here cannot be forgotten. */
export function constantsOf(file: string, className: string): string[] {
  const source = readFileSync(resolve(import.meta.dirname, '../../../server/src', file), 'utf8')
  const body = source.slice(source.indexOf(`static class ${className}`))
  const end = body.search(/^}/m)
  return [...body.slice(0, end).matchAll(/public const string \w+ = "(\w+)"/g)].map((m) => m[1]!)
}
