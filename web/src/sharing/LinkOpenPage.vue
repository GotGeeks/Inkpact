<script setup lang="ts">
import { computed, nextTick, onMounted, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { useRoute, useRouter } from 'vue-router'
import { api, ApiError } from '../api'
import AppButton from '../components/AppButton.vue'
import AuthLayout from '../components/AuthLayout.vue'
import SubmitButton from '../components/SubmitButton.vue'
import TextField from '../components/TextField.vue'
import { formatWait, useErrorMessage } from '../errors'
import { useAuthStore } from '../stores/auth'
import { tokenOf, type OpenedLink } from './guest'

/**
 * A share link, `/s#<token>` (run 2.4, decision 7), outside the app's shell like an invite. The token is read from the
 * fragment and taken out of the address bar at once, so it is in no history entry, bookmark or screenshot of the address;
 * it is kept in this page only, for a password. The link opens with `POST /api/links/open`, which gives the browser the
 * link's cookie. Then whoever already has the page through their own account goes to it as themselves, and anyone else
 * to the guest view (`/s/{linkId}/{pageId}`), which works on the cookie, so a reload needs no token.
 */
const { t, locale } = useI18n()
const message = useErrorMessage()
const auth = useAuthStore()
const route = useRoute()
const router = useRouter()

type Shown = 'opening' | 'password' | 'noToken' | 'notFound' | 'expired' | 'failed'

const shown = ref<Shown>('opening')
const busy = ref(false)
const password = ref('')
const passwordError = ref<string | null>(null)
/** Why the link could not be opened now (the server, the network, or too many tries), with a retry. */
const failure = ref<string | null>(null)
let token: string | null = null

const codeOf = (caught: unknown) => (caught instanceof ApiError ? caught.code : 'unknown')

const title = computed(() => {
  switch (shown.value) {
    case 'notFound':
    case 'noToken':
      return t('guest.notFoundTitle')
    case 'expired':
      return t('guest.expiredTitle')
    case 'password':
      return t('guest.passwordTitle')
    default:
      return t('guest.openTitle')
  }
})

const intro = computed(() => {
  switch (shown.value) {
    case 'notFound':
      return t('guest.notFound')
    case 'noToken':
      return t('guest.noToken')
    case 'expired':
      return t('guest.expired')
    case 'password':
      return t('guest.passwordIntro')
    default:
      return undefined
  }
})

async function open() {
  if (!token || busy.value) return
  busy.value = true
  failure.value = null
  passwordError.value = null
  try {
    const opened = await api<OpenedLink>('POST', '/api/links/open', {
      token,
      password: shown.value === 'password' ? password.value : null,
    })
    await arrive(opened)
  } catch (caught) {
    const code = codeOf(caught)
    const wait = caught instanceof ApiError ? caught.retryAfterSeconds : undefined
    switch (code) {
      case 'link_not_found':
        shown.value = 'notFound'
        break
      case 'link_expired':
        shown.value = 'expired'
        break
      case 'link_password_required':
        shown.value = 'password'
        break
      case 'link_password_invalid':
        shown.value = 'password'
        passwordError.value = t('guest.passwordInvalid')
        break
      case 'link_locked':
        failure.value = t('guest.locked', { when: formatWait(wait ?? 60, locale.value) })
        break
      default:
        failure.value = message(code, wait)
        if (shown.value === 'opening') shown.value = 'failed'
    }
  } finally {
    busy.value = false
  }
  if (passwordError.value) {
    await nextTick()
    document.getElementById('link-password')?.focus()
  }
}

/**
 * Opened. Someone signed in who has the page through their own account (a member, or a share to them) goes to it with
 * their own role, which may be more than the link's; anyone else to the guest view.
 */
async function arrive(opened: OpenedLink) {
  token = null
  if (auth.user) {
    try {
      await api('GET', `/api/pages/${encodeURIComponent(opened.pageId)}`)
      await router.replace({ name: 'page', params: { pageId: opened.pageId } })
      return
    } catch {
      // Not theirs: they see it as the link shows it.
    }
  }
  await router.replace({
    name: 'linkPage',
    params: { linkId: opened.linkId, pageId: opened.pageId },
  })
}

onMounted(async () => {
  token = tokenOf(route.hash)
  // Out of the address bar before anything else happens.
  if (route.hash) await router.replace({ name: 'link' })
  if (!token) {
    shown.value = 'noToken'
    return
  }
  await open()
})
</script>

<template>
  <AuthLayout :title="title" :intro="intro">
    <p v-if="shown === 'opening' && !failure" role="status" class="text-body-lg">
      {{ t('guest.opening') }}
    </p>

    <div
      v-if="failure && shown !== 'password'"
      role="alert"
      class="flex flex-col items-start gap-space-sm text-body-lg"
      data-testid="link-failure"
    >
      <p>{{ failure }}</p>
      <AppButton @click="open">{{ t('guest.retry') }}</AppButton>
    </div>

    <form
      v-if="shown === 'password'"
      class="flex flex-col gap-space-md"
      novalidate
      data-testid="link-password-form"
      @submit.prevent="open"
    >
      <p v-if="failure" role="alert" class="text-body-sm text-error">{{ failure }}</p>
      <TextField
        id="link-password"
        v-model="password"
        type="password"
        autocomplete="off"
        :label="t('guest.password')"
        :error="passwordError ?? undefined"
        required
      />
      <SubmitButton class="self-start" :busy="busy">{{ t('guest.openLink') }}</SubmitButton>
    </form>
  </AuthLayout>
</template>
