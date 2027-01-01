<script setup lang="ts">
import { onMounted, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { RouterLink, useRouter } from 'vue-router'
import { ApiError } from '../api'
import AppButton from '../components/AppButton.vue'
import AuthLayout from '../components/AuthLayout.vue'
import DemoAccounts from '../components/DemoAccounts.vue'
import OrDivider from '../components/OrDivider.vue'
import SubmitButton from '../components/SubmitButton.vue'
import TextField from '../components/TextField.vue'
import { useOidc } from '../composables/useOidc'
import { useErrorMessage } from '../errors'
import { safeRedirect } from '../router'
import { useAuthStore } from '../stores/auth'

const { t } = useI18n()
const message = useErrorMessage()
const auth = useAuthStore()
const router = useRouter()
const oidc = useOidc()

const email = ref('')
const password = ref('')
const error = ref('')
const busy = ref(false)

// Back from the identity provider without being signed in (run 2.8): why.
onMounted(() => {
  const code = oidc.takeCode()
  if (!code) return
  error.value =
    code === 'oidc_not_linked' && !auth.passwordLogin
      ? t('login.notLinkedNoPasswords')
      : oidc.messageFor(code)
})

function show(caught: unknown) {
  error.value = message(
    caught instanceof ApiError ? caught.code : 'unknown',
    caught instanceof ApiError ? caught.retryAfterSeconds : undefined,
  )
}

/** To the provider, and from there back to where the person was going. Only our own router decides where that is. */
async function signInAtProvider() {
  if (busy.value || oidc.leaving.value) return
  error.value = ''
  try {
    await oidc.start('/api/auth/oidc/start', {
      redirect: safeRedirect(router.currentRoute.value.query.redirect),
    })
  } catch (caught) {
    show(caught)
  }
}

/** In a demo: as one of the people it is about. */
async function signInAs(account: string) {
  email.value = account
  password.value = auth.demo?.password ?? ''
  await submit()
}

async function submit() {
  if (busy.value || oidc.leaving.value) return
  busy.value = true
  error.value = ''
  try {
    await auth.login(email.value, password.value)
    await router.replace(safeRedirect(router.currentRoute.value.query.redirect) ?? { name: 'home' })
  } catch (caught) {
    show(caught)
    password.value = ''
    // Turned off since this page was opened: it is read again, and shows the way in that there is.
    if (caught instanceof ApiError && caught.code === 'password_login_off') {
      await auth.load().catch(() => undefined)
    }
  } finally {
    busy.value = false
  }
}
</script>

<template>
  <AuthLayout :title="t('login.title')" :intro="t('app.tagline')">
    <p
      v-if="error"
      role="alert"
      class="rounded border border-error bg-error-container p-space-md text-body-sm text-on-error-container"
    >
      {{ error }}
    </p>
    <p
      v-else-if="auth.accountDeleted"
      role="status"
      class="rounded border border-border-strong bg-surface-elevated p-space-md text-body-sm"
      data-testid="account-deleted"
    >
      {{ t('login.accountDeleted') }}
    </p>
    <template v-if="auth.demo && auth.passwordLogin">
      <DemoAccounts :demo="auth.demo" :busy="busy" @sign-in="signInAs" />
      <OrDivider v-if="auth.demo.ready" />
    </template>
    <form
      v-if="auth.passwordLogin && (!auth.demo || auth.demo.ready)"
      class="flex flex-col gap-space-lg"
      @submit.prevent="submit"
    >
      <TextField
        id="email"
        v-model="email"
        type="email"
        autocomplete="email"
        :label="t('fields.email')"
        required
      />
      <TextField
        id="password"
        v-model="password"
        type="password"
        autocomplete="current-password"
        :label="t('fields.password')"
        required
      />
      <SubmitButton :busy="busy">{{ t('login.submit') }}</SubmitButton>
      <RouterLink
        v-if="auth.passwordReset"
        :to="{ name: 'forgotPassword' }"
        class="inline-flex min-h-11 items-center self-start text-body-sm text-primary underline focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-primary md:min-h-9"
        >{{ t('login.forgot') }}</RouterLink
      >
      <p v-else class="text-body-sm text-on-surface-variant" data-testid="forgot-ask">
        {{ t('login.forgotNoMail') }}
      </p>
    </form>
    <template v-if="auth.oidc">
      <OrDivider v-if="auth.passwordLogin" />
      <AppButton
        :variant="auth.passwordLogin ? 'outline' : 'primary'"
        :disabled="busy || oidc.leaving.value"
        :aria-busy="oidc.leaving.value ? 'true' : undefined"
        data-testid="oidc-sign-in"
        @click="signInAtProvider"
      >
        {{ oidc.label.value }}
      </AppButton>
    </template>
  </AuthLayout>
</template>
