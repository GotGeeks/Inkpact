<script setup lang="ts">
import { computed, nextTick, ref, useTemplateRef, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import AppIcon from '../components/AppIcon.vue'
import { fold } from '../editor/pageSearch'
import { useTreeStore } from '../stores/tree'
import { keepFocus } from '../todos/keepFocus'
import { isDone } from '../todos/todo'
import { useNow } from '../todos/useNow'
import { groupByParent } from '../tree/treeModel'
import type { PageNode } from '../tree/types'
import ChildPageRow from './ChildPageRow.vue'

const props = defineProps<{ pageId: string }>()

const { t, n } = useI18n()
const tree = useTreeStore()
const now = useNow()

// What the sidebar shows, so the list follows every change to the tree at once.
const groups = computed(() => groupByParent(tree.pages))
/** The live pages right under this one, in the sidebar's order: a notebook's notes, or a page's sub-pages. */
const children = computed(() => groups.value.get(props.pageId) ?? [])
const countOf = (id: string) => groups.value.get(id)?.length ?? 0

/** From this many pages on, the list can be searched: a shorter one is seen at a glance. */
const SEARCH_FROM = 10
const searching = ref(false)
const query = ref('')
/** What is searched for, word by word: "tomato can" also finds "Can of tomatoes". Case and accents are ignored. */
const words = computed(() => fold(query.value).split(/\s+/).filter(Boolean))
const filtering = computed(() => searching.value && words.value.length > 0)
const found = computed(() => {
  if (!filtering.value) return children.value
  return children.value.filter((page) => {
    const title = fold(page.title)
    return words.value.every((word) => title.includes(word))
  })
})

/**
 * Done to-dos stand apart, below the rest, so a long list shows what is left. Both keep the sidebar's order. A search looks
 * through both, so that something done before is found and can be unticked again.
 */
const open = computed(() => found.value.filter((page) => !isDone(page)))
const completed = computed(() => found.value.filter(isDone))

/** Whether the done ones are shown: one choice for every list, kept on this device. */
const storageKey = 'inkpact.completed-subpages'
function readShown(): boolean {
  try {
    return localStorage.getItem(storageKey) === '1'
  } catch {
    // Storage can be blocked: start folded.
    return false
  }
}
const showCompleted = ref(readShown())
function toggleCompleted() {
  showCompleted.value = !showCompleted.value
  try {
    if (showCompleted.value) localStorage.setItem(storageKey, '1')
    else localStorage.removeItem(storageKey)
  } catch {
    // Not remembered, which is fine.
  }
}

const searchField = useTemplateRef<HTMLInputElement>('searchField')
const searchButton = useTemplateRef<HTMLButtonElement>('searchButton')
async function startSearch() {
  searching.value = true
  await nextTick()
  searchField.value?.focus()
}
async function stopSearch() {
  searching.value = false
  query.value = ''
  await nextTick()
  searchButton.value?.focus()
}
// The list stays when another page opens; what was searched for belongs to the page before.
watch(
  () => props.pageId,
  () => {
    searching.value = false
    query.value = ''
  },
)

const nav = ref<HTMLElement | null>(null)
const toggle = ref<HTMLElement | null>(null)

/**
 * The box of a to-do in the list of open ones. The focus goes there when the last done one is unticked, not to the
 * heading: a heading that can have the focus takes the taps of a finger just above the first box (Chrome on Android).
 */
const openBox = (page: PageNode) =>
  nav.value?.querySelectorAll<HTMLElement>('[data-testid="todo-checkbox"]')[
    open.value.filter((other) => other.isTodo).findIndex((other) => other.id === page.id)
  ]

/** The row went to the other list. `index` is its place among the rows, of which only the to-dos have a box. */
function moved(list: 'open' | 'completed', pages: PageNode[], index: number, page: PageNode) {
  const box = pages.slice(0, index).filter((page) => page.isTodo).length
  void keepFocus(
    `child-pages-${list}`,
    box,
    () => toggle.value ?? openBox(page) ?? searchField.value,
  )
}

const iconButton =
  'flex size-11 shrink-0 items-center justify-center rounded text-on-surface-variant hover:bg-surface-elevated focus-visible:outline-2 focus-visible:outline-primary md:size-9'
</script>

<template>
  <nav
    v-if="children.length > 0"
    ref="nav"
    :aria-labelledby="`children-${pageId}`"
    data-testid="child-pages"
  >
    <div class="mb-space-xs flex items-center gap-space-xs">
      <h2
        :id="`children-${pageId}`"
        class="flex-1 text-label-md text-on-surface-variant uppercase"
        :class="searching ? 'sr-only' : ''"
      >
        {{ t('page.children') }}
      </h2>
      <template v-if="searching">
        <!-- Enter puts a phone's keyboard away, so that the list has the room. -->
        <input
          ref="searchField"
          v-model="query"
          type="text"
          enterkeyhint="search"
          autocomplete="off"
          spellcheck="false"
          :aria-label="t('page.listSearch')"
          :placeholder="t('page.listSearch')"
          class="min-h-11 min-w-0 flex-1 rounded border border-outline bg-surface-canvas px-space-md text-body-lg text-on-surface placeholder:text-on-surface-variant focus:border-primary focus-visible:outline-2 focus-visible:outline-primary md:min-h-9"
          data-testid="child-pages-search"
          @keydown.enter="searchField?.blur()"
          @keydown.esc.stop="stopSearch"
        />
        <button
          type="button"
          :aria-label="t('page.listSearchClose')"
          :class="iconButton"
          data-testid="child-pages-search-close"
          @click="stopSearch"
        >
          <AppIcon name="close" class="size-5" />
        </button>
      </template>
      <button
        v-else-if="children.length >= SEARCH_FROM"
        ref="searchButton"
        type="button"
        :aria-label="t('page.listSearch')"
        :class="iconButton"
        data-testid="child-pages-search-open"
        @click="startSearch"
      >
        <AppIcon name="search" class="size-5" />
      </button>
    </div>
    <!-- How many were found is said to a screen reader; on the screen only that there are none. -->
    <p
      v-if="searching"
      role="status"
      :class="
        filtering && found.length === 0
          ? 'py-space-sm text-body-sm text-on-surface-variant'
          : 'sr-only'
      "
      data-testid="child-pages-found"
    >
      <template v-if="filtering">{{
        found.length === 0
          ? t('page.listNothing', { query: query.trim() })
          : t('page.listFound', { count: n(found.length) }, found.length)
      }}</template>
    </p>
    <ul v-if="open.length > 0" class="flex flex-col" data-testid="child-pages-open">
      <ChildPageRow
        v-for="(child, index) in open"
        :key="child.id"
        :page="child"
        :count="countOf(child.id)"
        :now="now"
        @toggled="moved('open', open, index, child)"
      />
    </ul>
    <template v-if="completed.length > 0">
      <h3 class="text-label-md text-on-surface-variant uppercase">
        <!-- A search shows the done ones it finds, folded away or not. -->
        <span v-if="filtering" class="flex min-h-11 items-center md:min-h-8">{{
          t('todos.sections.completed')
        }}</span>
        <button
          v-else
          ref="toggle"
          type="button"
          :aria-expanded="showCompleted"
          :aria-controls="`children-completed-${pageId}`"
          class="flex min-h-11 items-center gap-space-xs rounded uppercase focus-visible:outline-2 focus-visible:outline-primary md:min-h-8"
          data-testid="child-pages-completed-toggle"
          @click="toggleCompleted"
        >
          <AppIcon name="chevron" :class="showCompleted ? 'rotate-90' : ''" />
          {{ t('todos.sections.completed') }}
          <span class="rounded-full bg-surface-container-high px-space-sm text-label-xs">{{
            n(completed.length)
          }}</span>
        </button>
      </h3>
      <ul
        v-if="showCompleted || filtering"
        :id="`children-completed-${pageId}`"
        class="flex flex-col"
        data-testid="child-pages-completed"
      >
        <ChildPageRow
          v-for="(child, index) in completed"
          :key="child.id"
          :page="child"
          :count="countOf(child.id)"
          :now="now"
          @toggled="moved('completed', completed, index, child)"
        />
      </ul>
    </template>
  </nav>
</template>
