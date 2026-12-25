<script setup lang="ts">
import { computed, onMounted, reactive, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { useRoute, useRouter } from 'vue-router'
import { api, ApiError } from '../api'
import AppButton from '../components/AppButton.vue'
import AuthLayout from '../components/AuthLayout.vue'
import OrDivider from '../components/OrDivider.vue'
import SubmitButton from '../components/SubmitButton.vue'
import TextField from '../components/TextField.vue'
import { useInviteToken } from '../composables/useInviteToken'
import { useOidc } from '../composables/useOidc'
import { useErrorMessage } from '../errors'
import { useSignOut } from '../layout/signOut'
import { loginRoute } from '../router'
import { useAuthStore } from '../stores/auth'
import { useTreeStore } from '../stores/tree'

/**
 * An invite link, `/invite#<token>` (run 2.1), outside the app's shell like login and setup. It says who invites the person
 * to which workspace, and then, by case: the account form (no account for the address yet), "Sign in to accept" (an
 * account, signed out), "Join" (signed in as that account), or which address it is for (signed in as another). An invite
 * that is expired, used, withdrawn or unknown says what happened. After joining, the shared workspace opens. Someone new can
 * also continue with the identity provider instead of a password (run 2.8), and comes back here from it. The key only ever goes to
 * the server in the body of a request (run 2.10a).
 */
interface InviteDetails {
  state: 'open' | 'expired' | 'used'
  workspaceName: string | null
  invitedBy: string | null
  role: 'editor' | 'viewer' | null
  email: string | null
  hasAccount: boolean | null
  expiresAt: string | null
}

const { t } = useI18n()
const message = useErrorMessage()
const auth = useAuthStore()
const tree = useTreeStore()
const route = useRoute()
const router = useRouter()
const signOut = useSignOut()
const oidc = useOidc()

const { token, broken, opened, forget } = useInviteToken()
const codeOf = (caught: unknown) => (caught instanceof ApiError ? caught.code : 'unknown')

const details = ref<InviteDetails | null>(null)
const notFound = ref(false)
/** Why the invite could not be read (the server or the network), with a retry. */
const loadError = ref<string | null>(null)
const error = ref('')
/** Back from the provider with an account: the workspace to open, kept until the server says who is signed in. */
const joinedWorkspace = ref<string | null>(null)
const busy = ref(false)

const form = reactive({ displayName: '', password: '', workspaceName: t('setup.workspaceDefault') })
const fieldErrors = reactive<Record<string, string>>({})

async function load() {
  loadError.value = null
  const asked = token.value
  if (!asked && joinedWorkspace.value === null) return
  try {
    // The app started without the server: who is signed in is only known again now.
    if (auth.offline) await auth.load()
    if (joinedWorkspace.value !== null && auth.user) return await open(joinedWorkspace.value)
    joinedWorkspace.value = null
    if (!asked) return
    const answer = await api<InviteDetails>('POST', '/api/invites/open', { token: asked })
    if (token.value !== asked) return
    details.value = answer
    notFound.value = false
    if (answer.state !== 'open') forget()
  } catch (caught) {
    if (token.value !== asked) return
    if (codeOf(caught) === 'invite_not_found') {
      details.value = null
      notFound.value = true
      forget()
    } else {
      loadError.value = message(
        codeOf(caught),
        caught instanceof ApiError ? caught.retryAfterSeconds : undefined,
      )
    }
  }
}

onMounted(async () => {
  const { workspace: given } = route.query
  const code = oidc.takeCode()
  // The account is made and signed in. The workspace is only a value in the address: one the person is not in opens nothing.
  if (code === 'joined') joinedWorkspace.value = typeof given === 'string' ? given : ''
  await load()
  if (!code || code === 'joined') return
  // An invite that ended meanwhile says so itself, or what to do now.
  if (code === 'invite_not_open' && !['signUp', 'noLink'].includes(shown.value)) return
  error.value = code === 'oidc_in_use' ? t('invite.loginHasAccount') : oidc.messageFor(code)
})

// A link opened in this tab, another one or the same again: the browser does not load the page for what stands after the `#`.
watch(opened, async () => {
  joinedWorkspace.value = null
  details.value = null
  notFound.value = false
  clearErrors()
  await load()
})

/** The server keeps addresses in lower case. */
const sameAddress = (a: string, b: string) => a.trim().toLowerCase() === b.trim().toLowerCase()

type Case =
  | 'loading'
  | 'failed'
  | 'noLink'
  | 'notFound'
  | 'expired'
  | 'used'
  | 'signUp'
  | 'signIn'
  | 'join'
  | 'other'

const shown = computed<Case>(() => {
  if (notFound.value || broken.value) return 'notFound'
  if (!details.value && loadError.value) return 'failed'
  if (!token.value && joinedWorkspace.value === null) return 'noLink'
  if (!details.value) return 'loading'
  if (details.value.state !== 'open') return details.value.state
  const email = details.value.email ?? ''
  if (auth.user) return sameAddress(auth.user.email, email) ? 'join' : 'other'
  return details.value.hasAccount ? 'signIn' : 'signUp'
})

const workspace = computed(() => details.value?.workspaceName ?? '')

// The keys written out, so the lint rule that finds unused translations can see them.
const invitation = computed(() => {
  const names = { inviter: details.value?.invitedBy ?? '', workspace: workspace.value }
  return details.value?.role === 'viewer'
    ? t('invite.asViewer', names)
    : t('invite.asEditor', names)
})

const title = computed(() => {
  switch (shown.value) {
    case 'noLink':
      return t('invite.noLinkTitle')
    case 'notFound':
      return t('invite.notFoundTitle')
    case 'expired':
      return t('invite.expiredTitle')
    case 'used':
      return t('invite.usedTitle')
    default:
      return t('invite.title')
  }
})

const intro = computed(() => {
  switch (shown.value) {
    case 'noLink':
      return t('invite.noLink')
    case 'notFound':
      return t('invite.notFound')
    case 'expired':
      return t('invite.expired')
    case 'used':
      return t('invite.used')
    case 'loading':
    case 'failed':
      return undefined
    default:
      return invitation.value
  }
})

/** Joined: the shared workspace opens (also when the list cannot be read now: then the person's own opens). */
async function open(workspaceId: string) {
  forget()
  await tree.select(workspaceId)
  await router.replace({ name: 'home' })
}

/** A refusal that means the invite changed meanwhile: the page reads it again and says what it is now. */
async function refused(caught: unknown) {
  const code = codeOf(caught)
  if (code === 'invite_not_found' || code === 'invite_not_open') {
    const before = shown.value
    await load()
    // Still the same case: the invite itself cannot be taken any more (its maker is no longer the administrator). A case
    // that changed says what to do now itself, such as "Sign in to accept" for an address that got an account meanwhile.
    if (shown.value === before) error.value = message(code)
    return
  }
  // Turned off since this page was opened: the form shows the way in that there is.
  if (code === 'password_login_off') await auth.load().catch(() => undefined)
  error.value = message(code, caught instanceof ApiError ? caught.retryAfterSeconds : undefined)
}

function clearErrors() {
  error.value = ''
  for (const key of Object.keys(fieldErrors)) delete fieldErrors[key]
}

async function signUp() {
  if (busy.value || oidc.leaving.value) return
  if (!auth.passwordLogin) return signUpAtProvider()
  busy.value = true
  clearErrors()
  try {
    const joined = await api<{ workspaceId: string }>('POST', '/api/invites/sign-up', {
      token: token.value,
      ...form,
    })
    await auth.load()
    await open(joined.workspaceId)
  } catch (caught) {
    form.password = ''
    const field = caught instanceof ApiError ? caught.field : undefined
    if (field && field in form) fieldErrors[field] = message(codeOf(caught))
    else await refused(caught)
  } finally {
    busy.value = false
  }
}

/** The same account, with a login at the provider instead of a password. */
async function signUpAtProvider() {
  if (busy.value || oidc.leaving.value) return
  clearErrors()
  try {
    await oidc.start('/api/invites/oidc', {
      token: token.value,
      displayName: form.displayName,
      workspaceName: form.workspaceName,
    })
  } catch (caught) {
    const field = caught instanceof ApiError ? caught.field : undefined
    if (field && field in form) fieldErrors[field] = message(codeOf(caught))
    else await refused(caught)
  }
}

async function join() {
  if (busy.value) return
  busy.value = true
  error.value = ''
  try {
    const joined = await api<{ workspaceId: string }>('POST', '/api/invites/accept', {
      token: token.value,
    })
    await open(joined.workspaceId)
  } catch (caught) {
    await refused(caught)
  } finally {
    busy.value = false
  }
}

/** The key stays in this tab: in the login page's address the server would see it. */
async function signIn() {
  await router.push(loginRoute(route.path))
}

/** Signed in as another account: once signed out, the page shows the form or "Sign in to accept". */
async function leave() {
  if (busy.value) return
  busy.value = true
  error.value = ''
  try {
    const result = await signOut()
    if (result.error && !result.signedOut) error.value = message(result.error)
  } finally {
    busy.value = false
  }
}
</script>

<template>
  <AuthLayout :title="title" :intro="intro">
    <p v-if="shown === 'loading'" role="status" class="text-body-sm">{{ t('invite.loading') }}</p>

    <div v-else-if="shown === 'failed'" role="alert" class="flex flex-col items-start gap-space-sm">
      <p class="text-body-sm">{{ loadError }}</p>
      <AppButton @click="load">{{ t('invite.retry') }}</AppButton>
    </div>

    <template v-else>
      <p
        v-if="error && !['notFound', 'expired', 'used'].includes(shown)"
        role="alert"
        class="rounded border border-error bg-error-container p-space-md text-body-sm text-on-error-container"
        data-testid="invite-error"
      >
        {{ error }}
      </p>

      <RouterLink
        v-if="['noLink', 'notFound', 'expired', 'used'].includes(shown)"
        :to="{ name: 'home' }"
        class="self-start text-label-md text-primary underline focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-primary"
        data-testid="invite-to-app"
      >
        {{ t('invite.toApp') }}
      </RouterLink>

      <form
        v-else-if="shown === 'signUp'"
        class="flex flex-col gap-space-lg"
        data-testid="invite-sign-up"
        @submit.prevent="signUp"
      >
        <p class="text-body-sm text-on-surface-variant">{{ t('invite.newAccount') }}</p>
        <TextField
          id="invite-email"
          :model-value="details?.email ?? ''"
          type="email"
          autocomplete="username"
          :label="t('fields.email')"
          :hint="t('invite.emailHint')"
          readonly
        />
        <TextField
          id="display-name"
          v-model="form.displayName"
          autocomplete="name"
          :label="t('fields.displayName')"
          :error="fieldErrors.displayName"
          required
        />
        <TextField
          v-if="auth.passwordLogin"
          id="password"
          v-model="form.password"
          type="password"
          autocomplete="new-password"
          :label="t('fields.password')"
          :hint="t('setup.passwordHint')"
          :error="fieldErrors.password"
          required
        />
        <TextField
          id="workspace-name"
          v-model="form.workspaceName"
          :label="t('invite.workspaceName')"
          :hint="t('invite.workspaceNameHint')"
          :error="fieldErrors.workspaceName"
          required
        />
        <SubmitButton v-if="auth.passwordLogin" :busy="busy || oidc.leaving.value">
          {{ t('invite.createAndJoin') }}
        </SubmitButton>
        <SubmitButton v-else :busy="oidc.leaving.value">{{ oidc.label.value }}</SubmitButton>
        <template v-if="auth.oidc && auth.passwordLogin">
          <OrDivider />
          <p id="with-provider" class="text-body-sm text-on-surface-variant">
            {{ t('invite.withProvider', { name: oidc.name.value }) }}
          </p>
          <AppButton
            :disabled="busy || oidc.leaving.value"
            :aria-busy="oidc.leaving.value ? 'true' : undefined"
            aria-describedby="with-provider"
            data-testid="oidc-sign-up"
            @click="signUpAtProvider"
          >
            {{ oidc.label.value }}
          </AppButton>
        </template>
      </form>

      <div v-else-if="shown === 'signIn'" class="flex flex-col gap-space-lg">
        <p class="text-body-lg">{{ t('invite.hasAccount', { email: details?.email }) }}</p>
        <AppButton variant="primary" class="self-start" @click="signIn">
          {{ t('invite.signIn') }}
        </AppButton>
      </div>

      <div v-else-if="shown === 'join'" class="flex flex-col gap-space-lg">
        <p class="text-body-lg">{{ t('invite.signedInAs', { email: auth.user?.email }) }}</p>
        <AppButton variant="primary" class="self-start" :disabled="busy" @click="join">
          {{ t('invite.join', { workspace }) }}
        </AppButton>
      </div>

      <div v-else class="flex flex-col gap-space-lg" data-testid="invite-other-account">
        <p class="text-body-lg">
          {{ t('invite.otherAccount', { email: details?.email, current: auth.user?.email }) }}
        </p>
        <AppButton class="self-start" :disabled="busy" @click="leave">
          {{ t('invite.signOut') }}
        </AppButton>
      </div>
    </template>
  </AuthLayout>
</template>
