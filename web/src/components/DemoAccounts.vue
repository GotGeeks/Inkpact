<script setup lang="ts">
import { onBeforeUnmount, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { useAuthStore, type Demo } from '../stores/auth'
import AppButton from './AppButton.vue'

/** On the sign-in page of a demo: the people to sign in as, or that the notes are not there yet. */
const props = defineProps<{ demo: Demo; busy: boolean }>()
defineEmits<{ signIn: [email: string] }>()

const { t } = useI18n()
const auth = useAuthStore()

/** Someone who starts the demo opens it at once, and it takes some seconds to fill. */
const ASK_EVERY_MS = 2000
let timer: ReturnType<typeof setInterval> | undefined
watch(
  () => props.demo.ready,
  (ready) => {
    clearInterval(timer)
    if (!ready) timer = setInterval(() => void auth.load().catch(() => undefined), ASK_EVERY_MS)
  },
  { immediate: true },
)
onBeforeUnmount(() => clearInterval(timer))
</script>

<template>
  <section class="flex flex-col gap-space-md" data-testid="demo-accounts">
    <p class="text-body-sm">{{ t('demo.intro') }}</p>
    <p role="status" class="text-body-sm text-on-surface-variant empty:hidden">
      <template v-if="!demo.ready">{{ t('demo.filling') }}</template>
    </p>
    <template v-if="demo.ready">
      <AppButton
        v-for="(account, index) in demo.accounts"
        :key="account.email"
        :variant="index === 0 ? 'primary' : 'outline'"
        :disabled="busy"
        @click="$emit('signIn', account.email)"
      >
        {{ t('demo.signInAs', { name: account.name }) }}
      </AppButton>
      <p class="text-body-sm text-on-surface-variant">{{ t('demo.together') }}</p>
    </template>
  </section>
</template>
