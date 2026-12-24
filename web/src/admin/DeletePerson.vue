<script setup lang="ts">
import { onMounted, ref, useTemplateRef } from 'vue'
import { useI18n } from 'vue-i18n'
import { api } from '../api'
import AppButton from '../components/AppButton.vue'
import { useErrorMessage } from '../errors'
import LoadFailed from './LoadFailed.vue'
import type { Account, DeletionPreview } from './types'
import { codeOf, useAdminRead } from './useAdminRead'

/**
 * The question before the administrator deletes someone's account for good (run 2.9c, decision 3): how much goes with it, in
 * numbers only, as which workspaces someone has is theirs to know. It cannot be answered before that is on the screen.
 */
const props = defineProps<{ person: Account }>()
const emit = defineEmits<{ deleted: []; cancel: [] }>()

const { t, n } = useI18n()
const message = useErrorMessage()
const path = `/api/admin/people/${encodeURIComponent(props.person.id)}`
const { data: preview, error: loadError, load } = useAdminRead<DeletionPreview>(`${path}/deletion`)
const busy = ref(false)
const error = ref<string | null>(null)
const question = useTemplateRef<HTMLElement>('question')

onMounted(() => question.value?.focus())

async function remove() {
  busy.value = true
  error.value = null
  try {
    await api('DELETE', path)
    emit('deleted')
  } catch (caught) {
    error.value = message(codeOf(caught))
  } finally {
    busy.value = false
  }
}
</script>

<template>
  <div
    role="group"
    :aria-labelledby="`delete-question-${person.id}`"
    class="flex flex-col gap-space-md rounded border border-error p-space-md"
    data-testid="delete-person"
  >
    <p
      :id="`delete-question-${person.id}`"
      ref="question"
      tabindex="-1"
      class="text-body-lg wrap-anywhere focus-visible:outline-2 focus-visible:outline-primary"
    >
      {{ t('admin.people.delete.question', { name: person.displayName }) }}
    </p>
    <LoadFailed v-if="loadError" :code="loadError" @retry="load" />
    <p v-else-if="!preview" role="status" class="text-body-sm">{{ t('admin.loading') }}</p>
    <ul v-else class="flex list-disc flex-col gap-space-xs ps-space-lg text-body-sm">
      <li>
        {{
          t(
            'admin.people.delete.goes',
            {
              n: n(preview.workspaces),
              pages: t('admin.storage.pages', { n: n(preview.pages) }, preview.pages),
            },
            preview.workspaces,
          )
        }}
      </li>
      <li v-if="preview.sharedPages > 0">
        {{ t('admin.people.delete.shared', { n: n(preview.sharedPages) }, preview.sharedPages) }}
      </li>
      <li v-if="preview.handedOver > 0">
        {{ t('admin.people.delete.handedOver', { n: n(preview.handedOver) }, preview.handedOver) }}
      </li>
      <li>{{ t('admin.people.delete.stays') }}</li>
      <li v-if="!person.blockedAt">{{ t('admin.people.delete.blockInstead') }}</li>
    </ul>
    <p v-if="error" role="alert" class="text-body-sm text-error">{{ error }}</p>
    <div class="flex flex-wrap gap-space-sm">
      <AppButton v-if="preview && !loadError" variant="primary" :disabled="busy" @click="remove">
        {{ busy ? t('admin.people.delete.deleting') : t('admin.people.delete.confirm') }}
      </AppButton>
      <AppButton :disabled="busy" @click="emit('cancel')">{{ t('settings.cancel') }}</AppButton>
    </div>
  </div>
</template>
