<script setup lang="ts">
import { computed, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { RouterLink, useRoute, useRouter } from 'vue-router'
import PageIcon from '../components/PageIcon.vue'
import { focusPlace, placeIn, vRowKeys, type Place } from '../components/rowKeys'
import { hasWords, searchWords } from '../search/matchTitle'
import { useSearchStore } from '../stores/search'
import { useSharedStore } from '../stores/shared'
import { useTreeStore } from '../stores/tree'
import type { SharedPage } from '../tree/types'
import { useJustLeft } from './justLeft'
import LeaveShareDialog from './LeaveShareDialog.vue'

/**
 * "Shared with me" (run 2.3): the pages other people shared with the person, in workspaces they are not a member of, in
 * every workspace's sidebar. A row opens the page, which opens its workspace; "Leave" gives the share up. Nothing shows
 * when nothing is shared with them, and only what has it in its title while the lists are filtered.
 */
defineProps<{ selectedId: string | null }>()
const emit = defineEmits<{
  /** A key in the list, before the list does anything with it. */
  rowKey: [event: KeyboardEvent]
}>()

const { t } = useI18n()
const shared = useSharedStore()
const justLeft = useJustLeft()
const tree = useTreeStore()
const search = useSearchStore()
const route = useRoute()
const router = useRouter()

const items = computed(() => {
  const words = search.titles ? searchWords(search.text) : []
  return words.length > 0
    ? shared.items.filter((item) => hasWords(item.title, words))
    : shared.items
})

const leaving = ref<SharedPage | null>(null)
const list = ref<HTMLElement | null>(null)
defineExpose({ list })
const mainOfPage = () => document.getElementById('main')

/** The button that asked, and where it was: it goes with the page that was left. */
let asker: { button: HTMLElement; place: Place | null } | null = null
function ask(item: SharedPage, event: MouseEvent) {
  const button = event.currentTarget as HTMLElement
  asker = { button, place: list.value && placeIn(list.value, button) }
  leaving.value = item
}
/** The focus goes back to the button that asked, or else to the row that took its place. */
function focusAfter() {
  const from = asker
  asker = null
  if (from?.button.isConnected) from.button.focus()
  else if (!from?.place || !list.value || !focusPlace(list.value, from.place)) mainOfPage()?.focus()
}

const roleName = (role: SharedPage['role']) => t(`workspaces.role.${role}`)

/** The page that was left may be open: the person goes to the start, and the workspace list is read again. */
async function left(item: SharedPage) {
  if (route.name === 'page' && route.params.pageId === item.pageId) {
    await router.push({ name: 'home' })
  }
  await tree.refreshWorkspaces().catch(() => undefined)
}
</script>

<template>
  <nav
    v-if="items.length > 0"
    :aria-label="t('shared.label')"
    data-testid="shared-with-me"
    @keydown.capture="emit('rowKey', $event)"
  >
    <h2 class="px-space-md pb-space-xs text-label-xs text-on-surface-variant uppercase">
      {{ t('shared.label') }}
    </h2>
    <ul ref="list" v-row-keys="mainOfPage" class="px-space-xs md:max-h-48 md:overflow-y-auto">
      <li v-for="item in items" :key="item.shareId" class="group flex items-center">
        <RouterLink
          :to="{ name: 'page', params: { pageId: item.pageId } }"
          :aria-current="item.pageId === selectedId ? 'page' : undefined"
          :aria-label="t('shared.open', { title: item.title || t('tree.untitled') })"
          class="flex min-h-11 min-w-0 flex-1 items-center gap-space-sm rounded px-space-md text-body-sm text-on-surface hover:bg-surface-elevated aria-[current=page]:bg-primary-container aria-[current=page]:text-on-primary-container focus-visible:outline-2 focus-visible:-outline-offset-2 focus-visible:outline-primary md:min-h-8"
          :class="item.pageId === justLeft ? 'animate-landed' : ''"
        >
          <PageIcon :icon="item.icon" :kind="item.kind" fallback />
          <span class="flex min-w-0 flex-1 flex-col">
            <span class="truncate">{{ item.title || t('tree.untitled') }}</span>
            <span class="truncate text-label-xs text-on-surface-variant">{{
              t('shared.sharedBy', { name: item.sharedBy, role: roleName(item.role) })
            }}</span>
          </span>
        </RouterLink>
        <button
          type="button"
          :aria-label="t('shared.leaveLabel', { title: item.title || t('tree.untitled') })"
          class="flex min-h-11 shrink-0 items-center rounded px-space-sm text-label-md text-on-surface-variant hover:bg-surface-container-high focus-visible:outline-2 focus-visible:outline-primary md:min-h-8"
          data-testid="shared-leave"
          @click="ask(item, $event)"
        >
          {{ t('shared.leave') }}
        </button>
      </li>
    </ul>
  </nav>
  <!-- Outside the section: it goes when the last page is left, and the dialog still has to say that it was. -->
  <LeaveShareDialog
    :item="leaving"
    @close="leaving = null"
    @closed.prevent="focusAfter"
    @left="left"
  />
</template>
