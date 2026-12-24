<script setup lang="ts">
import { nextTick, ref, useTemplateRef } from 'vue'
import { useI18n } from 'vue-i18n'
import { RouterLink } from 'vue-router'
import { api, ApiError } from '../api'
import AppButton from '../components/AppButton.vue'
import AuthLayout from '../components/AuthLayout.vue'
import SubmitButton from '../components/SubmitButton.vue'
import TextField from '../components/TextField.vue'
import { useErrorMessage } from '../errors'
import { useAuthStore } from '../stores/auth'

/**
 * A forgotten password (run 2.10): asks for a link by mail. The answer is the same for every address, and so is what this page says:
 * it does not tell who has an account. On a server that sends no mail it says whom to ask.
 */
const { t, locale } = useI18n()
const message = useErrorMessage()
const auth = useAuthStore()

const email = ref('')
const emailError = ref<string | null>(null)
const error = ref<string | null>(null)
const busy = ref(false)
/** The address it was asked for, once it was. */
const askedFor = ref<string | null>(null)
const answer = useTemplateRef<HTMLElement>('answer')

async function submit() {
  if (busy.value) return
  busy.value = true
  error.value = null
  emailError.value = null
  try {
    const address = email.value.trim()
    await api('POST', '/api/auth/password-reset', { email: address, language: locale.value })
    askedFor.value = address
    await nextTick()
    answer.value?.focus()
  } catch (caught) {
    const known = caught instanceof ApiError ? caught : null
    const text = message(known?.code ?? 'unknown', known?.retryAfterSeconds)
    if (known?.field === 'email') {
      emailError.value = text
      await nextTick()
      document.getElementById('email')?.focus()
    } else {
      error.value = text
    }
  } finally {
    busy.value = false
  }
}

async function again() {
  askedFor.value = null
  await nextTick()
  document.getElementById('email')?.focus()
}

const link =
  'inline-flex min-h-11 items-center self-start text-body-sm text-primary underline focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-primary md:min-h-9'
</script>

<template>
  <AuthLayout
    :title="t('forgot.title')"
    :intro="auth.passwordReset && !askedFor ? t('forgot.intro') : undefined"
  >
    <p v-if="!auth.passwordReset" class="text-body-lg" data-testid="forgot-unavailable">
      {{ auth.passwordLogin ? t('forgot.noMail') : message('password_login_off') }}
    </p>

    <div v-else-if="askedFor" class="flex flex-col gap-space-md" data-testid="forgot-asked">
      <p
        ref="answer"
        tabindex="-1"
        class="text-body-lg wrap-anywhere focus-visible:outline-2 focus-visible:outline-primary"
      >
        {{ t('forgot.asked', { email: askedFor }) }}
      </p>
      <p class="text-body-sm text-on-surface-variant">{{ t('forgot.nothing') }}</p>
      <AppButton class="self-start" @click="again">{{ t('forgot.again') }}</AppButton>
    </div>

    <form v-else class="flex flex-col gap-space-lg" novalidate @submit.prevent="submit">
      <p v-if="error" role="alert" class="text-body-sm text-error">{{ error }}</p>
      <TextField
        id="email"
        v-model="email"
        type="email"
        autocomplete="email"
        :label="t('fields.email')"
        :error="emailError ?? undefined"
        required
      />
      <SubmitButton :busy="busy">{{ t('forgot.submit') }}</SubmitButton>
    </form>

    <RouterLink :to="{ name: 'login' }" :class="link">{{ t('forgot.back') }}</RouterLink>
  </AuthLayout>
</template>
