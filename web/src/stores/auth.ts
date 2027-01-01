import { defineStore } from 'pinia'
import { ref } from 'vue'
import { api, setCsrfToken } from '../api'
import { readOfflineIdentity, writeOfflineIdentity } from '../offline/identity'

export interface CurrentUser {
  id: string
  email: string
  displayName: string
  isAdmin: boolean
}

/** The identity provider people can sign in through (run 2.8), by the name its button gets. */
export interface OidcProvider {
  name: string | null
}

/** A server with made-up notes, and the accounts that everyone may sign in with. */
export interface Demo {
  /** False while the notes are still being put in. */
  ready: boolean
  password: string
  accounts: { name: string; email: string }[]
}

export interface AuthState {
  setupRequired: boolean
  user: CurrentUser | null
  csrfToken: string | null
  /** Null, or not there on an older server: there is no provider. */
  oidc?: OidcProvider | null
  /** Whether a password signs anyone in; it does unless the server says it does not. */
  passwordLogin?: boolean
  /** Whether a forgotten password can be replaced with a link by mail (run 2.10). */
  passwordReset?: boolean
  /** Null, or not there on an older server: this is no demo. */
  demo?: Demo | null
}

export interface SetupForm {
  setupCode: string
  email: string
  displayName: string
  password: string
  workspaceName: string
}

export const useAuthStore = defineStore('auth', () => {
  const loaded = ref(false)
  const setupRequired = ref(false)
  const user = ref<CurrentUser | null>(null)
  const oidc = ref<OidcProvider | null>(null)
  const passwordLogin = ref(true)
  const passwordReset = ref(false)
  const demo = ref<Demo | null>(null)
  const offline = ref(false)
  const offlineUserId = ref<string | null>(null)
  const offlineIdentityFailed = ref(false)
  /** The person just deleted their account (run 2.9c): the login page says that it is gone. */
  const accountDeleted = ref(false)

  function acceptState(state: AuthState) {
    setupRequired.value = state.setupRequired
    user.value = state.user
    oidc.value = state.oidc ?? null
    passwordLogin.value = state.passwordLogin ?? true
    passwordReset.value = state.passwordReset ?? false
    demo.value = state.demo ?? null
    setCsrfToken(state.csrfToken)
    offlineIdentityFailed.value = !writeOfflineIdentity(state.user?.id ?? null)
    offlineUserId.value = null
    offline.value = false
    loaded.value = true
    if (state.user) accountDeleted.value = false
  }

  async function readState(): Promise<AuthState> {
    return api<AuthState>('GET', '/api/auth/state')
  }

  async function load() {
    acceptState(await readState())
  }

  /** Used only when the server could not be reached or is failing, never for a 401, 403, or a different account. */
  function enterOffline() {
    offlineUserId.value = readOfflineIdentity()
    user.value = null
    setCsrfToken(null)
    offline.value = true
    loaded.value = true
  }

  async function setup(form: SetupForm) {
    await api('POST', '/api/auth/setup', form)
    await load()
  }

  async function login(email: string, password: string) {
    await api('POST', '/api/auth/login', { email, password })
    await load()
  }

  /** Signed out, and nothing else about the server changed. */
  function acceptSignedOut() {
    acceptState({
      setupRequired: setupRequired.value,
      user: null,
      csrfToken: null,
      oidc: oidc.value,
      passwordLogin: passwordLogin.value,
      passwordReset: passwordReset.value,
      demo: demo.value,
    })
  }

  async function logout() {
    await api('POST', '/api/auth/logout')
    acceptSignedOut()
    await load()
  }

  async function logoutEverywhere() {
    await api('POST', '/api/auth/logout-everywhere')
    acceptSignedOut()
    await load()
  }

  /** Deletes the person's account for good (run 2.9c). Once it is gone, a server that cannot be read is no failure. */
  async function deleteAccount(password: string) {
    await api('POST', '/api/account/delete', { password })
    acceptSignedOut()
    accountDeleted.value = true
    await load().catch(() => undefined)
  }

  return {
    loaded,
    setupRequired,
    user,
    oidc,
    passwordLogin,
    passwordReset,
    demo,
    offline,
    offlineUserId,
    offlineIdentityFailed,
    accountDeleted,
    readState,
    acceptState,
    enterOffline,
    load,
    setup,
    login,
    logout,
    logoutEverywhere,
    deleteAccount,
  }
})
