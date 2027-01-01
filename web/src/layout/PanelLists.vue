<script setup lang="ts">
import { computed, ref, useTemplateRef, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import AppIcon from '../components/AppIcon.vue'
import type { PaletteCommandId } from '../palette/commands'
import SearchCommands from '../search/SearchCommands.vue'
import SearchHits from '../search/SearchHits.vue'
import SearchTags from '../search/SearchTags.vue'
import { MIN_SEARCH_LENGTH, useSearchStore } from '../stores/search'
import SidebarTree from '../tree/SidebarTree.vue'
import type { NewPageKind } from '../tree/types'
import FavoritesList from './FavoritesList.vue'
import SharedWithMe from './SharedWithMe.vue'

/**
 * What is below the search field, in the sidebar and in the phone's menu: the favorites, the pages and what others shared. A
 * search filters them in their place, and shows below the pages what it found in texts and tags. Tags and commands come
 * instead of them. To the keyboard it is one list: Up and Down go from one part into the next, and Up from the first row goes
 * to the field.
 */
defineProps<{ selectedId: string | null; withAdd?: boolean }>()
const emit = defineEmits<{
  open: [id: string]
  created: [id: string]
  /** Another view was chosen. */
  navigate: []
  /** One of the pages that were found was opened by its own link. */
  found: []
  command: [id: PaletteCommandId]
  leave: []
  /** To the search field. */
  field: []
}>()

const { t, n } = useI18n()
const search = useSearchStore()

const pages = useTemplateRef('pages')
const hits = useTemplateRef<HTMLElement>('hits')
const shared = useTemplateRef('shared')
const others = useTemplateRef<HTMLElement>('others')
const tags = useTemplateRef('tags')
const commands = useTemplateRef('commands')

const ofPages = computed(() => search.scope === 'pages')
const noTitles = computed(() => search.titles?.found.size === 0)

// ---- the keyboard ------------------------------------------------------------------------------------------------------

type Edge = 'first' | 'last'
/** What can be pressed in a list, one for each row. */
const rowsIn = (part: HTMLElement | null) =>
  [...(part?.querySelectorAll('li') ?? [])].flatMap(
    (row) => row.querySelector<HTMLElement>('a[href], button') ?? [],
  )
function focusIn(part: HTMLElement | null, edge: Edge): boolean {
  const row = rowsIn(part).at(edge === 'first' ? 0 : -1)
  row?.focus()
  return row !== undefined
}

/** The parts from top to bottom, each with how the focus gets into it. */
const parts = [
  (edge: Edge) => pages.value?.focusEdge(edge) ?? false,
  (edge: Edge) => focusIn(hits.value, edge),
  (edge: Edge) => focusIn(shared.value?.list ?? null, edge),
]
/** From this part into the nearest one below it that has a row; or above it, and else to the field. */
function leavePart(part: number, edge: Edge) {
  if (edge === 'last') parts.slice(part + 1).some((enter) => enter('first'))
  else if (
    !parts
      .slice(0, part)
      .reverse()
      .some((enter) => enter('last'))
  )
    emit('field')
}

/** The keys of a list of results, before its own: past its ends, and back to the field. */
function onResultKey(event: KeyboardEvent, part: number | null) {
  if (event.altKey || event.ctrlKey || event.metaKey || event.shiftKey) return
  const rows = [...(event.currentTarget as HTMLElement).querySelectorAll('li')]
  const row = (event.target as HTMLElement).closest('li')
  if (!row) return
  if (event.key === 'Escape') emit('field')
  else if (event.key === 'ArrowUp' && row === rows[0])
    if (part === null) emit('field')
    else leavePart(part, 'first')
  else if (event.key === 'ArrowDown' && row === rows.at(-1) && part !== null)
    leavePart(part, 'last')
  else return
  event.preventDefault()
  event.stopPropagation()
}

/** Down from the field. */
function focusFirst() {
  if (ofPages.value) parts.some((enter) => enter('first'))
  else focusIn(others.value, 'first')
}

/** Enter was pressed for this text before the server answered. */
const waitingFor = ref<string | null>(null)
watch(
  () => [search.answered, search.text, search.state] as const,
  ([answered, text, state]) => {
    if (waitingFor.value === null) return
    if (text !== waitingFor.value || state === 'error') waitingFor.value = null
    else if (answered) {
      waitingFor.value = null
      openFirst()
    }
  },
  { flush: 'post' },
)

/**
 * Enter in the field: the first title, else the first text, else what others shared. Nothing by title is a reason to look
 * further, which the advanced part does.
 */
function openFirst() {
  if (!ofPages.value) {
    press(others.value)
    return
  }
  if (!search.text || pages.value?.openFirst()) return
  if (search.deep && !search.answered && search.state !== 'error') {
    waitingFor.value = search.text
    search.flush()
  } else if (!press(hits.value) && !press(shared.value?.list ?? null)) lookFurther()
}
function press(part: HTMLElement | null): boolean {
  const row = rowsIn(part)[0]
  row?.focus()
  row?.click()
  return row !== undefined
}

const canLookFurther = computed(
  () => ofPages.value && !search.advanced && search.text.length >= MIN_SEARCH_LENGTH,
)
function lookFurther() {
  if (!canLookFurther.value) return
  search.setAdvanced(true)
  emit('field')
}

/** A tag was opened: its pages are beside the list, which comes back. The link is gone then, so the focus goes to the page. */
function onTag() {
  search.clear()
  emit('navigate')
  emit('leave')
}

// ---- for the key that goes to the list of pages (F6) ---------------------------------------------------------------------

const hasFocus = () =>
  pages.value?.hasFocus() === true ||
  others.value?.contains(document.activeElement) === true ||
  shared.value?.list?.contains(document.activeElement) === true
function focusOpenPage(): boolean {
  if (!ofPages.value) search.clear()
  return pages.value?.focusOpenPage() ?? false
}
const add = (kind: NewPageKind) => pages.value?.add(kind)

// ---- what is said about it -----------------------------------------------------------------------------------------------

/** For a screen reader, by the field: the lists change while the focus stays there. */
const said = computed(() => {
  const found = (count: number) => t('search.found', { count: n(count) }, count)
  if (search.scope === 'tags') return search.text ? found(tags.value?.count ?? 0) : ''
  if (search.scope === 'commands') return search.text ? found(commands.value?.count ?? 0) : ''
  if (!search.titles) return ''
  const byTitle = found(search.titles.found.size)
  if (!search.deep || !search.answered) return byTitle
  const count = search.textHits.length
  return `${byTitle} ${t('search.foundInTexts', { count: n(count) }, count)}`
})

defineExpose({ hasFocus, focusOpenPage, focusFirst, openFirst, add, said })
</script>

<template>
  <FavoritesList
    v-if="ofPages && !search.titles"
    :selected-id="selectedId"
    @navigate="emit('navigate')"
  />
  <SidebarTree
    v-show="ofPages"
    ref="pages"
    :with-add="withAdd"
    :selected-id="selectedId"
    @open="emit('open', $event)"
    @created="emit('created', $event)"
    @leave="emit('leave')"
    @past="leavePart(0, $event)"
  >
    <template #found>
      <div
        v-if="search.titles && search.advanced"
        ref="hits"
        @keydown.capture="onResultKey($event, 1)"
      >
        <SearchHits
          :selected-id="selectedId"
          :enters="search.enterOpens && noTitles"
          @found="emit('found')"
        />
      </div>
      <div v-else-if="canLookFurther" class="px-space-xs pt-space-xs">
        <button
          type="button"
          class="flex min-h-11 w-full items-center gap-space-sm rounded px-space-sm text-start text-body-sm text-primary hover:bg-surface-elevated focus-visible:outline-2 focus-visible:-outline-offset-2 focus-visible:outline-primary md:min-h-8 md:pointer-coarse:min-h-11"
          :class="search.enterOpens && noTitles ? 'bg-surface-elevated' : ''"
          data-testid="search-further"
          @click="lookFurther"
        >
          <AppIcon name="search" />
          <span class="min-w-0 flex-1">{{ t('search.further') }}</span>
          <AppIcon v-if="search.enterOpens && noTitles" name="enter" data-testid="enter-hint" />
        </button>
      </div>
    </template>
  </SidebarTree>
  <SharedWithMe
    v-if="ofPages"
    ref="shared"
    :selected-id="selectedId"
    @navigate="emit('navigate')"
    @row-key="search.titles && onResultKey($event, 2)"
  />
  <div
    v-else
    ref="others"
    class="md:min-h-26 md:flex-1 md:overflow-y-auto"
    @keydown.capture="onResultKey($event, null)"
  >
    <SearchTags v-if="search.scope === 'tags'" ref="tags" @navigate="onTag" />
    <SearchCommands v-else ref="commands" @command="emit('command', $event)" />
  </div>
</template>
