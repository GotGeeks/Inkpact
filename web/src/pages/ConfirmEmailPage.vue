<script setup lang="ts">
import { computed, nextTick, ref, useTemplateRef, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { RouterLink, useRoute, useRouter } from 'vue-router'
import { api, ApiError } from '../api'
import AppButton from '../components/AppButton.vue'
import AuthLayout from '../components/AuthLayout.vue'
import { useLinkToken } from '../composables/useLinkToken'
import { useErrorMessage } from '../errors'
import { useSignOut } from '../layout/signOut'
import { loginRoute } from '../router'
import { useAccountMailStore } from '../stores/accountMail'
import { useAuthStore, type CurrentUser } from '../stores/auth'

/**
 * The link that was mailed to someone's new address, `/confirm-email#<token>` (run 2.10). Only someone who is signed in to the account
 * that asked for it can use it, so the page says which account is open. Whoever is not signed in goes to the login page and comes back;
 * the token waits in this tab, and never stands in an address that is sent to the server.
 */
const { t, locale } = useI18n()
const message = useErrorMessage()
const auth = useAuthStore()
const accountMail = useAccountMailStore()
const route = useRoute()
const router = useRouter()
const signOut = useSignOut()

const fromAddress = useLinkToken()
watch(
  fromAddress,
  (token) => {
    if (token) accountMail.confirmToken = token
  },
  { immediate: true },
)

const busy = ref(false)
const error = ref<string | null>(null)
const ended = ref<'done' | 'notFound' | null>(null)
const outcome = useTemplateRef<HTMLElement>('outcome')

watch(
  () => accountMail.confirmToken,
  (token) => {
    if (!token) return
    ended.value = null
    error.value = null
  },
)

const shown = computed(() => {
  if (ended.value) return ended.value
  if (!accountMail.confirmToken) return 'noToken'
  if (auth.offline) return 'offline'
  return auth.user ? 'confirm' : 'signIn'
})
const who = computed(() => ({ name: auth.user?.displayName, email: auth.user?.email }))

async function act(action: () => Promise<void>) {
  if (busy.value) return
  busy.value = true
  error.value = null
  try {
    await action()
  } catch (caught) {
    const known = caught instanceof ApiError ? caught : null
    if (known?.code === 'email_change_not_found') ended.value = 'notFound'
    else error.value = message(known?.code ?? 'unknown', known?.retryAfterSeconds)
    // Signed out meanwhile: it is read again, and the page asks to sign in.
    if (known?.code === 'not_authenticated') await auth.load().catch(() => undefined)
  } finally {
    busy.value = false
  }
  await nextTick()
  if (ended.value) outcome.value?.focus()
}

const confirm = () =>
  act(async () => {
    auth.user = await api<CurrentUser>('POST', '/api/account/email/confirm', {
      token: accountMail.confirmToken,
      language: locale.value,
    })
    accountMail.confirmToken = null
    ended.value = 'done'
  })

const toLogin = () => router.push(loginRoute(route.path))

/** The link may be for another account of theirs: it still works there. */
const otherAccount = () =>
  act(async () => {
    const result = await signOut()
    if (!result.signedOut) {
      error.value = message(result.error ?? 'unknown')
      return
    }
    await toLogin()
  })

const link =
  'inline-flex min-h-11 items-center self-start text-body-lg text-primary underline focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-primary md:min-h-9'
</script>

<template>
  <AuthLayout :title="t('confirmEmail.title')">
    <p v-if="error" role="alert" class="text-body-sm text-error">{{ error }}</p>

    <div v-if="shown === 'confirm'" class="flex flex-col gap-space-lg">
      <p class="text-body-lg wrap-anywhere" data-testid="confirm-who">
        {{ t('confirmEmail.who', who) }}
      </p>
      <AppButton variant="primary" :disabled="busy" @click="confirm">{{
        t('confirmEmail.submit')
      }}</AppButton>
    </div>

    <div v-else-if="shown === 'signIn'" class="flex flex-col gap-space-lg">
      <p class="text-body-lg" data-testid="confirm-sign-in">{{ t('confirmEmail.signIn') }}</p>
      <AppButton variant="primary" @click="toLogin">{{ t('login.submit') }}</AppButton>
    </div>

    <div v-else-if="shown === 'offline'" class="flex flex-col gap-space-lg">
      <p role="alert" class="text-body-lg">{{ message('network_error') }}</p>
      <AppButton :disabled="busy" @click="act(auth.load)">{{ t('settings.retry') }}</AppButton>
    </div>

    <template v-else>
      <p
        ref="outcome"
        tabindex="-1"
        class="text-body-lg wrap-anywhere focus-visible:outline-2 focus-visible:outline-primary"
        :data-testid="`confirm-${shown}`"
      >
        <template v-if="shown === 'done'">{{
          t('confirmEmail.done', { email: auth.user?.email })
        }}</template>
        <template v-else-if="shown === 'notFound'">{{ t('confirmEmail.notFound', who) }}</template>
        <template v-else>{{ t('confirmEmail.noToken') }}</template>
      </p>
      <AppButton
        v-if="shown === 'notFound'"
        class="self-start"
        :disabled="busy"
        @click="otherAccount"
        >{{ t('confirmEmail.otherAccount') }}</AppButton
      >
      <RouterLink v-if="shown === 'done'" :to="{ name: 'home' }" :class="link">{{
        t('confirmEmail.home')
      }}</RouterLink>
      <RouterLink v-else :to="{ name: 'settingsAccount' }" :class="link">{{
        t('confirmEmail.settings')
      }}</RouterLink>
    </template>
  </AuthLayout>
</template>
