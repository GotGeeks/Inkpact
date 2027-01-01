<script setup lang="ts">
import { onMounted, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { ApiError } from '../api'
import AppButton from '../components/AppButton.vue'
import { vKeepFocus } from '../components/keepFocus'
import { useErrorMessage } from '../errors'
import {
  browserEnvironment,
  pushSupport,
  remindersOn,
  sendTest,
  turnOff,
  turnOn,
  type PushSupport,
} from '../push/devicePush'

/**
 * Reminders on this device (run 2.6, decision 8): one switch, for this browser and this session. The browser asks for
 * permission when it is turned on; a test notification shows that reminders arrive. Where the device cannot take them,
 * it says why instead.
 */
const { t, locale } = useI18n()
const message = useErrorMessage()
const env = browserEnvironment()

const support = ref<PushSupport>(pushSupport(env))
/** Whether reminders are on here; null while that is read. */
const on = ref<boolean | null>(null)
const loadFailed = ref(false)
const busy = ref(false)
const testing = ref(false)
/** What the last action came to, said in a status line: permission not given, the worker not running yet, a test sent. */
const notice = ref<'dismissed' | 'notReady' | 'testSent' | null>(null)
const actionError = ref<string | null>(null)

const codeOf = (error: unknown) => (error instanceof ApiError ? error.code : 'unknown')

async function load() {
  loadFailed.value = false
  if (support.value !== 'ready') return
  try {
    on.value = await remindersOn(env)
  } catch (error) {
    console.error('Whether reminders are on could not be read', error)
    loadFailed.value = true
  }
}

onMounted(load)

/**
 * The switch. Nothing is awaited before `turnOn` asks for permission: browsers allow that only while a click is being
 * handled. The switch shows what is true once it is done, also when it failed.
 */
async function toggle(event: Event) {
  const input = event.target as HTMLInputElement
  const wanted = input.checked
  busy.value = true
  notice.value = null
  actionError.value = null
  try {
    if (wanted) {
      const result = await turnOn(env, locale.value)
      if (result === 'on') on.value = true
      else if (result === 'dismissed' || result === 'notReady') notice.value = result
      else support.value = result
    } else {
      await turnOff(env)
      on.value = false
    }
  } catch (error) {
    if (!(error instanceof ApiError)) console.error('Reminders could not be changed', error)
    actionError.value = codeOf(error)
  } finally {
    busy.value = false
    input.checked = on.value === true
  }
}

async function test() {
  testing.value = true
  notice.value = null
  actionError.value = null
  try {
    await sendTest()
    notice.value = 'testSent'
  } catch (error) {
    const code = codeOf(error)
    // The push service no longer knew this device, or its session's subscription is gone: reminders are off here.
    if (code === 'push_subscription_not_found') on.value = false
    actionError.value = code
  } finally {
    testing.value = false
  }
}
</script>

<template>
  <section
    aria-labelledby="reminder-settings"
    class="flex flex-col gap-space-md"
    data-testid="reminder-settings"
  >
    <h2 id="reminder-settings" class="text-headline-sm">{{ t('settings.reminders.title') }}</h2>
    <p class="text-body-sm text-on-surface-variant">{{ t('settings.reminders.description') }}</p>

    <p v-if="support === 'unsupported'" class="text-body-sm" data-testid="reminders-unsupported">
      {{ t('settings.reminders.unsupported') }}
    </p>
    <p
      v-else-if="support === 'homeScreen'"
      class="text-body-sm"
      data-testid="reminders-home-screen"
    >
      {{ t('settings.reminders.homeScreen') }}
    </p>
    <p v-else-if="support === 'blocked'" class="text-body-sm" data-testid="reminders-blocked">
      {{ t('settings.reminders.blocked') }}
    </p>
    <div
      v-else-if="loadFailed"
      role="alert"
      class="flex flex-col items-start gap-space-sm text-body-sm"
    >
      <p>{{ t('settings.reminders.loadFailed') }}</p>
      <AppButton @click="load">{{ t('settings.retry') }}</AppButton>
    </div>
    <p v-else-if="on === null" role="status" class="text-body-sm">{{ t('settings.loading') }}</p>
    <template v-else>
      <label class="flex min-h-11 items-center gap-space-sm text-body-lg md:min-h-9">
        <input
          v-keep-focus
          type="checkbox"
          role="switch"
          :checked="on"
          :disabled="busy"
          class="size-5 shrink-0 accent-primary focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-primary"
          data-testid="reminders-switch"
          @change="toggle"
        />
        {{ t('settings.reminders.switch') }}
      </label>
      <p v-if="busy" role="status" class="text-body-sm">{{ t('settings.reminders.working') }}</p>
      <p v-if="notice === 'dismissed'" role="status" class="text-body-sm">
        {{ t('settings.reminders.dismissed') }}
      </p>
      <p v-else-if="notice === 'notReady'" role="status" class="text-body-sm">
        {{ t('settings.reminders.notReady') }}
      </p>

      <div v-if="on" class="flex flex-wrap items-center gap-space-md">
        <AppButton :disabled="testing || busy" data-testid="reminders-test" @click="test">
          {{ t('settings.reminders.test') }}
        </AppButton>
        <p v-if="notice === 'testSent'" role="status" class="text-body-sm">
          {{ t('settings.reminders.testSent') }}
        </p>
      </div>
    </template>

    <p
      v-if="actionError"
      role="alert"
      class="text-body-sm text-error"
      data-testid="reminders-error"
    >
      {{ message(actionError) }}
    </p>
  </section>
</template>
