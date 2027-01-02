<script setup lang="ts">
import { computed, nextTick, onMounted, ref, useTemplateRef, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { RouterLink } from 'vue-router'
import { ApiError, api } from '../api'
import AppIcon from '../components/AppIcon.vue'
import DetailButton from '../components/DetailButton.vue'
import { useKeepFresh } from '../composables/keepFresh'
import { useOnTabVisible } from '../composables/onTabVisible'
import { useNotificationsStore } from '../stores/notifications'
import { useTagsStore } from '../stores/tags'
import { useTreeStore } from '../stores/tree'
import PageTagsDialog from '../tags/PageTagsDialog.vue'
import type { TagRef } from '../tags/types'

/**
 * The tags of a page, among the details under its title. Pressing one opens the pages that have it, its cross takes it off,
 * and "Add tag" opens a dialog with all of them. The changes of both are sent from here, one after another.
 */
const props = defineProps<{ pageId: string; tags: TagRef[]; readOnly: boolean }>()

const { t } = useI18n()
const notifications = useNotificationsStore()
const tree = useTreeStore()
const tagsStore = useTagsStore()

// The page's tags as the server last said. Seeded from the page the view read (the view gives every page its own row),
// then only from this row's own requests: a later read of the page by the view could be older than a change made here.
const current = ref<TagRef[]>(props.tags)

/** A tag to put on the page, without an id when it is still to be made, or the id of one to take off. */
type Change = { add: { id: string | null; name: string } } | { remove: string }

/** What was asked for and is not answered yet. The dialog shows it as done: a check mark that waits looks like a missed press. */
const waiting = ref<Change[]>([])
const shown = computed(() => waiting.value.reduce(withChange, current.value))

function withChange(tags: TagRef[], change: Change): TagRef[] {
  if ('remove' in change) return tags.filter((tag) => tag.id !== change.remove)
  const { id, name } = change.add
  return id === null || tags.some((tag) => tag.id === id) ? tags : [...tags, { id, name }]
}

const choosing = ref(false)
const row = useTemplateRef<HTMLElement>('row')
const addButton = useTemplateRef<InstanceType<typeof DetailButton>>('addButton')

// A page that can no longer be changed (offline, another role) takes the dialog away, and does not open it again later.
watch(
  () => props.readOnly,
  (readOnly) => {
    if (readOnly) choosing.value = false
  },
)

/**
 * One request at a time, each sent after the last has been answered: the server applies them in that order too, so the
 * last answer is always the newest set. A refresh waits its turn as well, so it can never bring back an older set.
 */
let queue: Promise<unknown> = Promise.resolve()
function inTurn<T>(job: () => Promise<T>): Promise<T> {
  const run = queue.then(job, job)
  queue = run.catch(() => undefined)
  return run
}

function change(wanted: Change): Promise<void> {
  waiting.value = [...waiting.value, wanted]
  return inTurn(async () => {
    const body = 'remove' in wanted ? { remove: [wanted.remove] } : { add: [wanted.add.name] }
    try {
      current.value = await api<TagRef[]>('POST', `/api/pages/${props.pageId}/tags`, body)
    } catch (error) {
      notifications.post({
        type: 'error',
        code: error instanceof ApiError ? error.code : 'unknown',
      })
      // Whatever went wrong, the row may no longer match the server.
      await readAgain()
      return
    } finally {
      waiting.value = waiting.value.slice(1)
    }

    // The workspace list's suggestions and counts follow: a new tag is offered next time, another page's count changed.
    if (waiting.value.length === 0) void tagsStore.load().catch(() => undefined)
  })
}

function toggle(tag: { id: string | null; name: string }) {
  const has = tag.id !== null && shown.value.some(({ id }) => id === tag.id)
  void change(has ? { remove: tag.id! } : { add: tag })
}

async function removeTag(tag: TagRef, index: number) {
  await change({ remove: tag.id })
  // The button that had the focus is gone with its pill: the focus goes to the pill that took its place, or the one
  // before it, or "Add tag", unless the person has already moved it somewhere.
  await nextTick()
  if (document.activeElement && document.activeElement !== document.body) return
  const buttons = row.value?.querySelectorAll<HTMLButtonElement>('[data-remove-tag]') ?? []
  ;(buttons[index] ?? buttons[index - 1] ?? addButton.value)?.focus()
}

/** Reads the page's tags again, as the backlinks panel does for its own list: the server is the source of truth. */
async function readAgain(): Promise<boolean> {
  try {
    const detail = await tree.fetchPage(props.pageId)
    if (detail) current.value = detail.tags
    return true
  } catch {
    // A convenience refresh; the list already on screen stays.
    return false
  }
}

useOnTabVisible(() => void inTurn(readAgain))

// Tags changed somewhere, perhaps of this page on another device. The page was read before this row was there, so a change
// that came in between is caught up with.
const fresh = useKeepFresh(() => inTurn(readAgain))
watch(() => tagsStore.changes, fresh.ask)
onMounted(() => tagsStore.changedJustNow() && fresh.ask())
</script>

<template>
  <div
    v-if="current.length > 0 || !readOnly"
    ref="row"
    class="flex flex-wrap items-center gap-x-space-md gap-y-space-sm pointer-coarse:gap-y-0"
    role="list"
    :aria-label="t('tags.label')"
  >
    <!-- The pill is drawn 32 pixels high; for a finger its link and its button are 44, past its edge. -->
    <span
      v-for="(tag, index) in current"
      :key="tag.id"
      role="listitem"
      data-testid="tag-pill"
      class="relative isolate inline-flex min-h-8 items-center text-label-md text-on-surface before:absolute before:inset-0 before:-z-10 before:rounded-full before:bg-surface-container-high pointer-coarse:min-h-11 pointer-coarse:before:inset-y-1.5"
    >
      <RouterLink
        :to="{ name: 'tag', params: { tagId: tag.id } }"
        class="flex min-h-8 items-center rounded-full ps-space-md focus-visible:outline-2 focus-visible:outline-primary pointer-coarse:min-h-11"
        :class="readOnly ? 'pe-space-md' : 'pe-space-xs'"
      >
        <span class="before:content-['#']">{{ tag.name }}</span>
      </RouterLink>
      <button
        v-if="!readOnly"
        type="button"
        class="me-space-xs flex size-6 shrink-0 items-center justify-center rounded-full text-on-surface-variant hover:text-on-surface focus-visible:outline-2 focus-visible:outline-primary pointer-coarse:-ms-space-sm pointer-coarse:-me-space-sm pointer-coarse:size-11"
        :aria-label="t('tags.remove', { name: tag.name })"
        data-remove-tag
        @click="removeTag(tag, index)"
      >
        <AppIcon name="close" class="size-3" />
      </button>
    </span>

    <div v-if="!readOnly" role="listitem">
      <DetailButton
        ref="addButton"
        icon="tag"
        aria-haspopup="dialog"
        data-testid="add-tag-button"
        @click="choosing = true"
      >
        {{ t('tags.add') }}
      </DetailButton>
    </div>
  </div>
  <PageTagsDialog
    :open="choosing"
    :tags="shown"
    @toggle="toggle"
    @close="choosing = false"
    @closed.prevent="addButton?.focus()"
  />
</template>
