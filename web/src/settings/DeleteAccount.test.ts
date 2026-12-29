import { flushPromises } from '@vue/test-utils'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { Locale } from '../i18n'
import { useAuthStore } from '../stores/auth'
import { useOfflineStore } from '../stores/offline'
import { useSyncStore } from '../stores/sync'
import {
  jsonResponse,
  mountAt,
  refused,
  signedIn,
  signedOut,
  state,
  stubApi,
  withProvider,
  type Route,
} from '../testing/helpers'
import AccountSection from './AccountSection.vue'

let wrapper: Awaited<ReturnType<typeof mountAt>>['wrapper'] | null = null
afterEach(() => {
  wrapper?.unmount()
  wrapper = null
  document.body.innerHTML = ''
  vi.unstubAllGlobals()
  vi.restoreAllMocks()
})

const robin = {
  setupRequired: false,
  user: { id: 'r', email: 'robin@example.com', displayName: 'Robin', isAdmin: false },
}
const get = (path: string, body: unknown): Route => ({
  method: 'GET',
  path,
  respond: () => jsonResponse(200, body),
})
const preview = {
  workspaces: 2,
  pages: 1200,
  sharedPages: 1,
  handedOver: [{ id: 'w', name: 'Family', newOwner: 'Anna' }],
}

async function open(
  options: {
    who?: object
    routes?: Route[]
    answer?: object
    locale?: Locale
    storage?: object
  } = {},
) {
  const fetchMock = stubApi([
    ...(options.routes ?? []),
    state(options.who ?? robin),
    get('/api/account/sessions', { sessions: [], more: 0 }),
    get('/api/account/storage', options.storage ?? { files: 1_200_000_000, limit: null }),
    get('/api/account/deletion', options.answer ?? preview),
  ])
  const mounted = await mountAt(AccountSection, '/settings/account', options.locale, {
    attach: true,
  })
  wrapper = mounted.wrapper
  return { ...mounted, fetchMock }
}

const part = () => wrapper!.find('[data-testid="delete-account"]')
const lines = () =>
  wrapper!.findAll('[data-testid="delete-account-preview"] li').map((l) => l.text())
async function ask() {
  await wrapper!.get('#delete-account').trigger('click')
  await flushPromises()
}
async function confirm(password: string) {
  await wrapper!.get('#delete-account-password').setValue(password)
  await part().get('form').trigger('submit')
  await flushPromises()
}

describe('DeleteAccount', () => {
  it('says what goes and what stays before it asks for the password', async () => {
    await open()
    await ask()

    expect(document.activeElement?.textContent).toContain('Delete your account for good?')
    expect(lines()).toEqual([
      '2 workspaces that only you use go, with everything in them: 1,200 pages.',
      '1 of those pages is shared with others, who lose it too.',
      '“Family” stays, as others use it: Anna becomes the owner.',
      expect.stringContaining('What you wrote in workspaces that stay is kept'),
    ])
    expect(wrapper!.get('#delete-account-password').attributes()).toMatchObject({
      type: 'password',
      autocomplete: 'current-password',
    })
  })

  it('says little when little goes', async () => {
    await open({ answer: { workspaces: 0, pages: 0, sharedPages: 0, handedOver: [] } })
    await ask()
    expect(lines()).toHaveLength(2)
    expect(lines()[0]).toBe('No workspace goes with it.')
  })

  it('deletes the account, clears this device and leaves for the login page', async () => {
    let gone = false
    const { fetchMock, router } = await open({
      routes: [
        {
          method: 'POST',
          path: '/api/account/delete',
          respond: () => {
            gone = true
            return jsonResponse(204)
          },
        },
        {
          method: 'GET',
          path: '/api/auth/state',
          respond: () => jsonResponse(200, gone ? signedOut : robin),
        },
      ],
    })
    const forget = vi.spyOn(useOfflineStore(), 'forgetAccount').mockResolvedValue(0)
    await ask()
    await confirm('a long passphrase')

    const call = fetchMock.mock.calls.find(([path]) => path === '/api/account/delete')!
    expect(JSON.parse(String((call[1] as RequestInit).body))).toEqual({
      password: 'a long passphrase',
    })
    expect(forget).toHaveBeenCalledExactlyOnceWith('r')
    expect(useAuthStore().user).toBeNull()
    expect(useAuthStore().accountDeleted).toBe(true)
    // The page is loaded when it is needed, which can take a moment.
    await vi.waitFor(() => expect(router.currentRoute.value.name).toBe('login'), 10_000)
  })

  it('waits for edits that the server does not have yet', async () => {
    const { fetchMock } = await open()
    const sync = useSyncStore()
    sync.pages = {
      p: { state: 'syncing', readOnly: false, unsent: true, firstSyncBytes: 0, hasContent: true },
    }
    await ask()
    await confirm('a long passphrase')

    expect(part().get('[role="alert"]').text()).toContain('not on the server yet')
    expect(fetchMock.mock.calls.some(([path]) => path === '/api/account/delete')).toBe(false)
    expect(useAuthStore().user?.id).toBe('r')
  })

  it('keeps the account when the password is wrong, and says so at the field', async () => {
    const { router } = await open({
      routes: [refused('POST', '/api/account/delete', 400, 'current_password_invalid', 'password')],
    })
    const forget = vi.spyOn(useOfflineStore(), 'forgetAccount').mockResolvedValue(0)
    await ask()
    await confirm('wrong')

    expect(document.activeElement?.id).toBe('delete-account-password')
    expect(wrapper!.get('#delete-account-password').attributes('aria-invalid')).toBe('true')
    expect(forget).not.toHaveBeenCalled()
    expect(useAuthStore().user?.id).toBe('r')
    expect(router.currentRoute.value.name).toBe('settingsAccount')
  })

  it('says why the account cannot go now', async () => {
    await open({ routes: [refused('POST', '/api/account/delete', 409, 'import_in_progress')] })
    await ask()
    await confirm('a long passphrase')
    expect(part().get('[role="alert"]').text()).toContain('An import is already running')
  })

  it('cannot be confirmed before it is known what goes, and tries again', async () => {
    let fails = true
    await open({
      routes: [
        {
          method: 'GET',
          path: '/api/account/deletion',
          respond: () =>
            fails ? jsonResponse(500, { code: 'server_error' }) : jsonResponse(200, preview),
        },
      ],
    })
    await ask()
    expect(part().get('[role="alert"]').text()).toContain('could not be read')
    expect(part().find('button[type="submit"]').exists()).toBe(false)

    fails = false
    await part().get('[role="alert"] button').trigger('click')
    await flushPromises()
    expect(lines()).toHaveLength(4)
    expect(part().find('button[type="submit"]').exists()).toBe(true)
  })

  it('gives the focus back after a second thought', async () => {
    await open()
    await ask()
    await part()
      .findAll('button')
      .find((b) => b.text() === 'Cancel')!
      .trigger('click')
    await flushPromises()
    expect(document.activeElement?.id).toBe('delete-account')
  })

  it('is not there for the administrator, and sends someone without a password to them', async () => {
    await open({ who: signedIn })
    expect(part().exists()).toBe(false)
    wrapper!.unmount()

    await open({
      who: { ...robin, ...withProvider },
      routes: [get('/api/account/sign-in', { hasPassword: false, linked: true })],
    })
    expect(part().text()).toContain('Whoever runs this server can delete it for you.')
    expect(part().find('button').exists()).toBe(false)
  })

  it('speaks Dutch', async () => {
    await open({ locale: 'nl' })
    await ask()
    expect(lines()[0]).toBe(
      '2 werkruimtes die alleen jij gebruikt verdwijnen, met alles erin: 1.200 pagina’s.',
    )
  })
})

describe('AccountStorage', () => {
  const storage = () => wrapper!.get('[data-testid="account-storage"]')

  it('says what the files take, and of how much when there is a limit', async () => {
    await open()
    expect(storage().text()).toContain('1.2 GB in use')
    expect(storage().text()).not.toContain('at most')
    wrapper!.unmount()

    await open({ storage: { files: 1_200_000_000, limit: 5_000_000_000 }, locale: 'nl' })
    expect(storage().text()).toContain('1,2 GB in gebruik, van hoogstens 5 GB')
    expect(wrapper!.find('[data-testid="account-storage-full"]').exists()).toBe(false)
  })

  it('says that the limit is reached', async () => {
    await open({ storage: { files: 5, limit: 5 } })
    expect(wrapper!.get('[data-testid="account-storage-full"]').text()).toContain(
      'Your limit is reached',
    )
  })
})
