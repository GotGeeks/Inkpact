<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { api } from '../api'
import AppButton from '../components/AppButton.vue'
import { useErrorMessage } from '../errors'
import { formatFileSize } from '../fileSize'
import { useAdminStatusStore } from '../stores/adminStatus'
import LoadFailed from './LoadFailed.vue'
import type { BackupState, DumpFile } from './types'
import { codeOf } from './useAdminRead'
import { useBackupReason } from './useBackupReason'

/**
 * The dumps of the database (run 2.9, decision 9): which there are, whether the last one worked, and making one now. No
 * download and no restore: a dump holds everyone's notes.
 */
/** How often a dump that is being made is looked at: a small one takes a second, a large one minutes. */
const LOOK_AGAIN_MS = 2000

const { t, locale } = useI18n()
const message = useErrorMessage()
const reasonText = useBackupReason()
const status = useAdminStatusStore()

const state = ref<BackupState | null>(null)
const loadError = ref<string | null>(null)
const actionError = ref<string | null>(null)
const starting = ref(false)
/** A dump this page saw being made is there now. */
const made = ref(false)
/** The dumps that were there before the one that is being made: only a name that is not among them is a new one. */
let before = new Set<string>()
let timer: ReturnType<typeof setTimeout> | undefined
let closed = false

const running = computed(() => starting.value || state.value?.running === true)

const namesIn = (answer: BackupState | null) =>
  new Set((answer?.dumps ?? []).map((dump) => dump.name))

/** Shows an answer of the server, and looks again while a dump is being made. */
function show(answer: BackupState) {
  if (closed) return
  const wasRunning = running.value
  if (answer.running && !wasRunning) before = namesIn(answer)
  state.value = answer
  loadError.value = null
  clearTimeout(timer)
  if (answer.running) {
    timer = setTimeout(() => void load(), LOOK_AGAIN_MS)
  } else if (wasRunning) {
    // The server also takes this turn to look whether one is due, and may have made none.
    made.value = answer.failure === null && [...namesIn(answer)].some((name) => !before.has(name))
    actionError.value = null
    // What is above may have said that a dump failed, or is overdue.
    void status.load(true)
  }
}

async function load() {
  try {
    show(await api<BackupState>('GET', '/api/admin/backups'))
  } catch (caught) {
    if (closed) return
    loadError.value = codeOf(caught)
    // A dump goes on without this page: one answer that did not come is no reason to stop following it.
    clearTimeout(timer)
    if (state.value?.running) timer = setTimeout(() => void load(), LOOK_AGAIN_MS)
  }
}

onMounted(load)
onBeforeUnmount(() => {
  closed = true
  clearTimeout(timer)
})

async function backUp() {
  made.value = false
  actionError.value = null
  starting.value = true
  before = namesIn(state.value)
  try {
    show(await ask())
  } catch (caught) {
    actionError.value = message(codeOf(caught))
  } finally {
    starting.value = false
  }
}

const start = () => api<BackupState>('POST', '/api/admin/backups', {})

/**
 * Asks for a dump. When one is being made already, by the clock or from another tab, that one is followed; when the server was
 * only looking whether one is due, which takes a moment, it is asked once more.
 */
async function ask(): Promise<BackupState> {
  try {
    return await start()
  } catch (caught) {
    if (codeOf(caught) !== 'backup_running') throw caught
    const now = await api<BackupState>('GET', '/api/admin/backups')
    if (now.running || [...namesIn(now)].some((name) => !before.has(name))) return now
    return await start()
  }
}

const number = computed(() => new Intl.NumberFormat(locale.value))
const whenFormat = computed(
  () => new Intl.DateTimeFormat(locale.value, { dateStyle: 'medium', timeStyle: 'short' }),
)
const when = (iso: string) => whenFormat.value.format(new Date(iso))

const plan = computed(() => {
  if (!state.value) return ''
  const { daily, keep } = state.value
  if (!daily) return t('admin.backups.off')
  return keep === 0
    ? t('admin.backups.dailyAll')
    : t('admin.backups.daily', { n: number.value.format(keep) }, keep)
})

function kindName(kind: string): string {
  switch (kind) {
    case 'daily':
      return t('admin.backups.kinds.daily')
    case 'manual':
      return t('admin.backups.kinds.manual')
    case 'migration':
      return t('admin.backups.kinds.migration')
    default:
      return kind
  }
}

const details = (dump: DumpFile) =>
  [kindName(dump.kind), formatFileSize(dump.bytes, locale.value)].join(' · ')
</script>

<template>
  <section aria-labelledby="admin-backups" class="flex flex-col gap-space-md" data-testid="backups">
    <h2 id="admin-backups" class="text-headline-sm">{{ t('admin.backups.title') }}</h2>
    <LoadFailed v-if="loadError" :code="loadError" @retry="load" />
    <p v-else-if="!state" role="status" class="text-body-sm">{{ t('admin.loading') }}</p>
    <template v-if="state">
      <p class="text-body-lg">{{ plan }}</p>
      <p class="text-body-sm text-on-surface-variant">{{ t('admin.backups.note') }}</p>

      <p
        v-if="state.failure && !running"
        role="alert"
        class="rounded bg-error-container p-space-md text-body-sm text-on-error-container"
        data-testid="backup-failure"
      >
        {{ t('admin.backups.failed', { date: when(state.failure.at) }) }}
        {{ reasonText(state.failure.reason) }}
      </p>

      <div class="flex flex-wrap items-center gap-space-md">
        <!-- Not disabled while it runs: that would take the focus away from whoever pressed it with the keyboard. -->
        <AppButton
          variant="primary"
          :aria-disabled="running"
          class="aria-disabled:opacity-50"
          @click="running || backUp()"
        >
          {{ t('admin.backups.now') }}
        </AppButton>
        <p role="status" class="text-body-sm" data-testid="backup-progress">
          <template v-if="running">{{ t('admin.backups.running') }}</template>
          <template v-else-if="made">{{ t('admin.backups.made') }}</template>
        </p>
      </div>
      <p v-if="actionError" role="alert" class="text-body-sm text-error">{{ actionError }}</p>

      <h3 class="text-label-md">{{ t('admin.backups.there') }}</h3>
      <p v-if="state.dumps === null" class="text-body-sm">{{ t('admin.backups.unreadable') }}</p>
      <p v-else-if="state.dumps.length === 0" class="text-body-sm">
        {{ t('admin.backups.none') }}
      </p>
      <ul v-else class="flex flex-col">
        <li
          v-for="dump in state.dumps"
          :key="dump.name"
          class="flex flex-col gap-space-xs border-b border-border-subtle py-space-md last:border-b-0"
          data-testid="dump"
        >
          <p class="text-body-lg">{{ when(dump.at) }}</p>
          <p class="text-body-sm text-on-surface-variant">
            {{ details(dump) }}
          </p>
          <p class="text-body-sm wrap-anywhere text-on-surface-variant">{{ dump.name }}</p>
        </li>
      </ul>
    </template>
  </section>
</template>
