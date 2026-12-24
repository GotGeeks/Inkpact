<script setup lang="ts">
import { ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { api } from '../api'
import AppButton from '../components/AppButton.vue'
import { useErrorMessage } from '../errors'
import { useAdminStatusStore } from '../stores/adminStatus'
import { useAuthStore } from '../stores/auth'
import { codeOf } from './useAdminRead'
import { useMailReason } from './useMailReason'

/** A mail to the administrator's own address (run 2.10), sent while they wait, to see whether the settings for mail are right. */
interface MailTestResult {
  sent: boolean
  reason: string | null
  /** The number the mail server answered with, where it did. */
  code: number | null
}

const { t, locale } = useI18n()
const message = useErrorMessage()
const reasonText = useMailReason()
const auth = useAuthStore()
const status = useAdminStatusStore()

const busy = ref(false)
const result = ref<MailTestResult | null>(null)
const error = ref<string | null>(null)

async function send() {
  busy.value = true
  result.value = null
  error.value = null
  try {
    result.value = await api<MailTestResult>('POST', '/api/admin/mail/test', {
      language: locale.value,
    })
    // The warning about mail above this comes or goes with it.
    void status.load(true)
  } catch (caught) {
    error.value = codeOf(caught)
  } finally {
    busy.value = false
  }
}
</script>

<template>
  <div class="flex flex-col items-start gap-space-xs" data-testid="mail-test">
    <AppButton :disabled="busy" @click="send">
      {{ busy ? t('admin.mail.sending') : t('admin.mail.test') }}
    </AppButton>
    <p v-if="result?.sent" role="status" class="text-body-sm wrap-anywhere">
      {{ t('admin.mail.sent', { email: auth.user?.email }) }}
    </p>
    <p v-else-if="result" role="alert" class="text-body-sm text-error">
      {{ t('admin.mail.notSent') }} {{ reasonText(result.reason ?? undefined) }}
      <template v-if="result.code">{{ t('admin.mail.code', { code: result.code }) }}</template>
    </p>
    <p v-else-if="error" role="alert" class="text-body-sm text-error">{{ message(error) }}</p>
  </div>
</template>
