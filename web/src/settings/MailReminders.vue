<script setup lang="ts">
import { computed, onMounted, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { ApiError } from '../api'
import AppButton from '../components/AppButton.vue'
import { vKeepFocus } from '../components/keepFocus'
import { useErrorMessage } from '../errors'
import { browserZone, useAccountMailStore } from '../stores/accountMail'
import { useAuthStore } from '../stores/auth'

/**
 * Reminders by mail (run 2.10, decision 4): a switch for the account, where the one above it is for the device. Only there on a server
 * that sends mail. The mails are in the language and the time zone of the browser that turned them on; from a browser with another one,
 * a button takes those over.
 */
const { t, locale } = useI18n()
const message = useErrorMessage()
const auth = useAuthStore()
const mail = useAccountMailStore()

const busy = ref(false)
const error = ref<string | null>(null)

onMounted(() => mail.load())

const on = computed(() => mail.current?.reminders === true)
const zone = browserZone()
const differs = computed(
  () => on.value && (mail.current?.timeZone !== zone || mail.current.language !== locale.value),
)

/** "English, Europe/Amsterdam": the language by its name in the language of the page. */
const described = (language: string | null, timeZone: string | null) => ({
  language: language
    ? new Intl.DisplayNames(locale.value, { type: 'language' }).of(language)
    : undefined,
  zone: timeZone,
})

async function change(action: () => Promise<void>) {
  busy.value = true
  error.value = null
  try {
    await action()
  } catch (caught) {
    const known = caught instanceof ApiError ? caught : null
    error.value = message(known?.code ?? 'unknown', known?.retryAfterSeconds)
  } finally {
    busy.value = false
  }
}

/** The switch shows what is true once it is done, also when it failed. */
async function toggle(event: Event) {
  const input = event.target as HTMLInputElement
  const wanted = input.checked
  await change(() => (wanted ? mail.turnOn(locale.value, zone) : mail.turnOff()))
  input.checked = on.value
}
</script>

<template>
  <section
    v-if="mail.current ? mail.current.available : mail.error"
    aria-labelledby="mail-reminder-settings"
    class="flex flex-col gap-space-md"
    data-testid="mail-reminders"
  >
    <h2 id="mail-reminder-settings" class="text-headline-sm">
      {{ t('settings.mailReminders.title') }}
    </h2>
    <div
      v-if="!mail.current"
      role="alert"
      class="flex flex-col items-start gap-space-sm text-body-sm"
    >
      <p>{{ t('settings.mailReminders.loadFailed') }}</p>
      <AppButton @click="mail.load()">{{ t('settings.retry') }}</AppButton>
    </div>
    <template v-else>
      <p class="text-body-sm wrap-anywhere text-on-surface-variant">
        {{ t('settings.mailReminders.description', { email: auth.user?.email }) }}
      </p>
      <label class="flex min-h-11 items-center gap-space-sm text-body-lg md:min-h-9">
        <input
          v-keep-focus
          type="checkbox"
          role="switch"
          :checked="on"
          :disabled="busy"
          aria-describedby="mail-reminders-readable"
          class="size-5 shrink-0 accent-primary focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-primary"
          data-testid="mail-reminders-switch"
          @change="toggle"
        />
        {{ t('settings.mailReminders.switch') }}
      </label>
      <p id="mail-reminders-readable" class="text-body-sm text-on-surface-variant">
        {{ t('settings.mailReminders.readable') }}
      </p>
      <p v-if="on" role="status" class="text-body-sm" data-testid="mail-reminders-how">
        {{
          t('settings.mailReminders.how', described(mail.current.language, mail.current.timeZone))
        }}
      </p>
      <AppButton
        v-if="differs"
        class="self-start"
        :disabled="busy"
        data-testid="mail-reminders-here"
        @click="change(() => mail.turnOn(locale, zone))"
      >
        {{ t('settings.mailReminders.useHere', described(locale, zone)) }}
      </AppButton>
    </template>
    <p v-if="error" role="alert" class="text-body-sm text-error">{{ error }}</p>
  </section>
</template>
