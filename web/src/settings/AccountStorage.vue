<script setup lang="ts">
import { computed, onMounted, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { api } from '../api'
import AppButton from '../components/AppButton.vue'
import { formatFileSize } from '../fileSize'

/** What the person's files take, and how much they may take when there is a limit (run 2.9c, decision 5). */
interface AccountStorage {
  files: number
  /** Null when there is none. */
  limit: number | null
}

const { t, locale } = useI18n()
const storage = ref<AccountStorage | null>(null)
const failed = ref(false)

async function load() {
  failed.value = false
  try {
    storage.value = await api<AccountStorage>('GET', '/api/account/storage')
  } catch {
    failed.value = true
  }
}
onMounted(load)

const text = computed(() => {
  if (!storage.value) return ''
  const { files, limit } = storage.value
  const used = formatFileSize(files, locale.value)
  return limit === null
    ? t('settings.account.storage.used', { used })
    : t('settings.account.storage.usedOf', { used, limit: formatFileSize(limit, locale.value) })
})
const full = computed(
  () =>
    !!storage.value && storage.value.limit !== null && storage.value.files >= storage.value.limit,
)
</script>

<template>
  <div class="flex flex-col gap-space-sm" data-testid="account-storage">
    <h3 class="text-label-md">{{ t('settings.account.storage.title') }}</h3>
    <div v-if="failed" role="alert" class="flex flex-col items-start gap-space-sm text-body-sm">
      <p>{{ t('settings.account.storage.failed') }}</p>
      <AppButton @click="load">{{ t('settings.retry') }}</AppButton>
    </div>
    <p v-else-if="!storage" role="status" class="text-body-sm">{{ t('settings.loading') }}</p>
    <template v-else>
      <p class="text-body-lg">{{ text }}</p>
      <p v-if="full" class="text-body-sm text-error" data-testid="account-storage-full">
        {{ t('settings.account.storage.full') }}
      </p>
      <p class="text-body-sm text-on-surface-variant">{{ t('settings.account.storage.note') }}</p>
    </template>
  </div>
</template>
