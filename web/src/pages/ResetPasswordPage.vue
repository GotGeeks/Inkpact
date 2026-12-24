<script setup lang="ts">
import { computed, nextTick, ref, useTemplateRef, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { RouterLink } from 'vue-router'
import { api, ApiError } from '../api'
import AuthLayout from '../components/AuthLayout.vue'
import SubmitButton from '../components/SubmitButton.vue'
import TextField from '../components/TextField.vue'
import { useLinkToken } from '../composables/useLinkToken'
import { useErrorMessage } from '../errors'
import { useAuthStore } from '../stores/auth'

/**
 * A new password with the link from the mail, `/reset-password#<token>` (run 2.10). Open to everyone, signed in or not. It signs
 * nobody in: the person does that with the new password, on every device.
 */
const { t, locale } = useI18n()
const message = useErrorMessage()
const auth = useAuthStore()
const token = useLinkToken()

const password = ref('')
const passwordError = ref<string | null>(null)
const error = ref<string | null>(null)
const busy = ref(false)
const ended = ref<'done' | 'notFound' | null>(null)
const outcome = useTemplateRef<HTMLElement>('outcome')

// Another link in the same tab starts again.
watch(token, () => {
  ended.value = null
  error.value = null
  passwordError.value = null
})

const shown = computed(() => ended.value ?? (token.value ? 'form' : 'noToken'))

async function submit() {
  if (busy.value || !token.value) return
  busy.value = true
  error.value = null
  passwordError.value = null
  try {
    await api('POST', '/api/auth/password-reset/complete', {
      token: token.value,
      password: password.value,
      language: locale.value,
    })
    password.value = ''
    ended.value = 'done'
    // Whoever was signed in here with that account is not any more.
    await auth.load().catch(() => undefined)
  } catch (caught) {
    const known = caught instanceof ApiError ? caught : null
    const text = message(known?.code ?? 'unknown', known?.retryAfterSeconds)
    if (known?.code === 'password_reset_not_found') ended.value = 'notFound'
    else if (known?.field === 'password') passwordError.value = text
    else error.value = text
  } finally {
    busy.value = false
  }
  await nextTick()
  if (ended.value) outcome.value?.focus()
  else if (passwordError.value) document.getElementById('new-password')?.focus()
}

const link =
  'inline-flex min-h-11 items-center self-start text-body-lg text-primary underline focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-primary md:min-h-9'
</script>

<template>
  <AuthLayout :title="t('reset.title')">
    <form
      v-if="shown === 'form'"
      class="flex flex-col gap-space-lg"
      novalidate
      data-testid="reset-form"
      @submit.prevent="submit"
    >
      <p v-if="error" role="alert" class="text-body-sm text-error">{{ error }}</p>
      <TextField
        id="new-password"
        v-model="password"
        type="password"
        autocomplete="new-password"
        :label="t('settings.account.newPassword')"
        :hint="t('setup.passwordHint')"
        :error="passwordError ?? undefined"
        required
      />
      <p class="text-body-sm text-on-surface-variant">{{ t('reset.signsOut') }}</p>
      <SubmitButton :busy="busy">{{ t('reset.submit') }}</SubmitButton>
    </form>

    <template v-else>
      <p
        ref="outcome"
        tabindex="-1"
        class="text-body-lg focus-visible:outline-2 focus-visible:outline-primary"
        :data-testid="`reset-${shown}`"
      >
        <template v-if="shown === 'done'">{{ t('reset.done') }}</template>
        <template v-else-if="shown === 'notFound'">{{
          t('errors.password_reset_not_found')
        }}</template>
        <template v-else>{{ t('reset.noToken') }}</template>
      </p>
      <RouterLink v-if="shown === 'done'" :to="{ name: 'login' }" :class="link">{{
        t('login.submit')
      }}</RouterLink>
      <RouterLink v-else :to="{ name: 'forgotPassword' }" :class="link">{{
        t('reset.askAgain')
      }}</RouterLink>
    </template>
  </AuthLayout>
</template>
