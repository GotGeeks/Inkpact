<script setup lang="ts">
import { useI18n } from 'vue-i18n'
import AppButton from '../components/AppButton.vue'
import { useErrorMessage } from '../errors'

/** Said in place of a part that could not be read, with why, and a button to try again. */
defineProps<{ code: string }>()
defineEmits<{ retry: [] }>()

const { t } = useI18n()
const message = useErrorMessage()
</script>

<template>
  <div role="alert" class="flex flex-col items-start gap-space-sm text-body-sm">
    <p>{{ t('admin.loadFailed') }} {{ message(code) }}</p>
    <AppButton @click="$emit('retry')">{{ t('settings.retry') }}</AppButton>
  </div>
</template>
