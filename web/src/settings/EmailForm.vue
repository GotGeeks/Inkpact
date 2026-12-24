<script setup lang="ts">
import { nextTick, reactive, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { api, ApiError } from '../api'
import SubmitButton from '../components/SubmitButton.vue'
import TextField from '../components/TextField.vue'
import { useErrorMessage } from '../errors'
import { useAuthStore } from '../stores/auth'

/**
 * Another address for the account (run 2.10), asked with the password. Nothing changes until the link that is mailed to the new
 * address is opened, so this only says that it is on its way. Only there on a server that sends mail.
 */
const { t, locale } = useI18n()
const message = useErrorMessage()
const auth = useAuthStore()

const form = reactive({ newEmail: '', password: '' })
type Field = keyof typeof form
const fieldIds: Record<Field, string> = { newEmail: 'new-email', password: 'email-password' }
const fieldErrors = reactive<Partial<Record<Field, string>>>({})
const error = ref<string | null>(null)
const busy = ref(false)
/** The address the link went to. */
const sentTo = ref<string | null>(null)

/** The server says which field is wrong by its own names. */
function fieldOf(name: string | undefined): Field | null {
  if (name === 'newEmail') return 'newEmail'
  return name === 'currentPassword' ? 'password' : null
}

async function submit() {
  if (busy.value) return
  busy.value = true
  error.value = null
  sentTo.value = null
  delete fieldErrors.newEmail
  delete fieldErrors.password
  try {
    const newEmail = form.newEmail.trim()
    await api('POST', '/api/account/email/change', {
      newEmail,
      password: form.password,
      language: locale.value,
    })
    form.newEmail = ''
    form.password = ''
    sentTo.value = newEmail
  } catch (caught) {
    const known = caught instanceof ApiError ? caught : null
    const text = message(known?.code ?? 'unknown', known?.retryAfterSeconds)
    const field = fieldOf(known?.field)
    if (field) {
      fieldErrors[field] = text
      await nextTick()
      document.getElementById(fieldIds[field])?.focus()
    } else {
      error.value = text
    }
  } finally {
    busy.value = false
  }
}
</script>

<template>
  <form
    class="flex flex-col gap-space-md"
    aria-labelledby="email-settings"
    novalidate
    data-testid="email-form"
    @submit.prevent="submit"
  >
    <h3 id="email-settings" class="text-label-md">{{ t('settings.account.email.title') }}</h3>
    <p class="text-body-sm wrap-anywhere text-on-surface-variant">
      {{ t('settings.account.email.now', { email: auth.user?.email }) }}
    </p>
    <p v-if="error" role="alert" class="text-body-sm text-error">{{ error }}</p>
    <TextField
      :id="fieldIds.newEmail"
      v-model="form.newEmail"
      type="email"
      autocomplete="email"
      :label="t('settings.account.email.new')"
      :error="fieldErrors.newEmail"
      required
    />
    <TextField
      :id="fieldIds.password"
      v-model="form.password"
      type="password"
      autocomplete="current-password"
      :label="t('settings.account.email.password')"
      :error="fieldErrors.password"
      required
    />
    <SubmitButton class="self-start" :busy="busy">{{
      t('settings.account.email.submit')
    }}</SubmitButton>
    <p v-if="sentTo" role="status" class="text-body-sm wrap-anywhere" data-testid="email-sent">
      {{ t('settings.account.email.sent', { email: sentTo }) }}
    </p>
  </form>
</template>
