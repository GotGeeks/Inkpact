<script setup lang="ts">
import { computed, nextTick, ref, useTemplateRef } from 'vue'
import { useI18n } from 'vue-i18n'
import { useRouter } from 'vue-router'
import { api, ApiError } from '../api'
import AppButton from '../components/AppButton.vue'
import SubmitButton from '../components/SubmitButton.vue'
import TextField from '../components/TextField.vue'
import { useExport } from '../composables/useExport'
import { useErrorMessage } from '../errors'
import { useNotificationsStore } from '../stores/notifications'
import { useTreeStore } from '../stores/tree'
import type { Member } from './members'

/**
 * Deleting the open workspace for good, for its owner (run 2.9c, decision 1): the question says what goes and offers the
 * export first, and the person types the workspace's name. The server compares the name; the last one they own stays.
 */
const props = defineProps<{ workspaceId: string; workspaceName: string }>()

const { t, n } = useI18n()
const message = useErrorMessage()
const tree = useTreeStore()
const notifications = useNotificationsStore()
const router = useRouter()
const exportWorkspace = useExport()

const isLast = computed(() => tree.workspaces.filter((item) => item.role === 'owner').length <= 1)
// The trash lists only the top of what was deleted, so no page is counted twice.
const pages = computed(
  () => tree.pages.length + tree.trash.reduce((sum, page) => sum + 1 + (page.pagesBelow ?? 0), 0),
)

const asking = ref(false)
const name = ref('')
const busy = ref(false)
const nameError = ref<string | null>(null)
const error = ref<string | null>(null)
/** How many others are in it; null while that is not known. */
const others = ref<number | null>(null)
const question = useTemplateRef<HTMLElement>('question')

async function ask() {
  name.value = ''
  nameError.value = null
  error.value = null
  others.value = null
  asking.value = true
  if (!tree.treeRead) void tree.refresh()
  // The question does not wait for it: without an answer that line is left out.
  void api<Member[]>('GET', `/api/workspaces/${encodeURIComponent(props.workspaceId)}/members`)
    .then((members) => (others.value = members.filter((member) => !member.you).length))
    .catch(() => undefined)
  await nextTick()
  question.value?.focus()
}

async function cancel() {
  asking.value = false
  await nextTick()
  document.getElementById('delete-workspace')?.focus()
}

async function remove() {
  if (busy.value) return
  busy.value = true
  nameError.value = null
  error.value = null
  const gone = props.workspaceName
  try {
    await tree.giveUpWorkspace(props.workspaceId, () =>
      api('DELETE', `/api/workspaces/${encodeURIComponent(props.workspaceId)}`, {
        name: name.value,
      }),
    )
  } catch (caught) {
    const code = caught instanceof ApiError ? caught.code : 'unknown'
    busy.value = false
    if (caught instanceof ApiError && caught.field === 'name') {
      nameError.value = message(code)
      await nextTick()
      document.getElementById('delete-workspace-name')?.focus()
    } else error.value = message(code)
    return
  }
  notifications.post({ type: 'workspaceDeleted', name: gone })
  await router.push({ name: 'home' })
}
</script>

<template>
  <div class="flex flex-col gap-space-sm" data-testid="delete-workspace">
    <h3 class="text-label-md">{{ t('settings.workspace.delete.title') }}</h3>
    <p v-if="isLast" class="text-body-sm text-on-surface-variant">
      {{ t('errors.last_workspace') }}
    </p>
    <AppButton v-else-if="!asking" id="delete-workspace" class="self-start" @click="ask">
      {{ t('settings.workspace.delete.start') }}
    </AppButton>
    <form
      v-else
      class="flex flex-col gap-space-md rounded border border-error p-space-md"
      aria-labelledby="delete-workspace-question"
      novalidate
      @submit.prevent="remove"
    >
      <p
        id="delete-workspace-question"
        ref="question"
        tabindex="-1"
        class="text-body-lg wrap-anywhere focus-visible:outline-2 focus-visible:outline-primary"
      >
        {{ t('settings.workspace.delete.question', { workspace: workspaceName }) }}
      </p>
      <ul class="flex list-disc flex-col gap-space-xs ps-space-lg text-body-sm">
        <li data-testid="delete-workspace-pages">
          {{
            tree.treeRead
              ? t('settings.workspace.delete.pages', { n: n(pages) }, pages)
              : t('settings.workspace.delete.allPages')
          }}
        </li>
        <li v-if="others" data-testid="delete-workspace-members">
          {{ t('settings.workspace.delete.members', { n: n(others) }, others) }}
        </li>
      </ul>
      <AppButton class="self-start" :disabled="busy" @click="exportWorkspace(workspaceId)">
        {{ t('settings.workspace.delete.export') }}
      </AppButton>
      <TextField
        id="delete-workspace-name"
        v-model="name"
        autocomplete="off"
        :label="t('settings.workspace.delete.name')"
        :error="nameError ?? undefined"
        required
      />
      <p v-if="error" role="alert" class="text-body-sm text-error">{{ error }}</p>
      <div class="flex flex-wrap gap-space-sm">
        <SubmitButton :busy="busy">
          {{
            busy ? t('settings.workspace.delete.deleting') : t('settings.workspace.delete.confirm')
          }}
        </SubmitButton>
        <AppButton :disabled="busy" @click="cancel">{{ t('settings.cancel') }}</AppButton>
      </div>
    </form>
  </div>
</template>
