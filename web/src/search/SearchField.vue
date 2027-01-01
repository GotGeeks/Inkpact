<script setup lang="ts">
import { computed, nextTick, ref, useId, useTemplateRef, watchEffect } from 'vue'
import { useI18n } from 'vue-i18n'
import { RouterLink } from 'vue-router'
import AppIcon from '../components/AppIcon.vue'
import PageIcon from '../components/PageIcon.vue'
import { vRowKeys } from '../components/rowKeys'
import { useMediaQuery } from '../composables/useMediaQuery'
import { useRecentStore } from '../stores/recent'
import { useSearchStore, type SearchScope } from '../stores/search'
import { useTreeStore } from '../stores/tree'

/**
 * The one search, above the lists of the sidebar and of the phone's menu. What is typed filters the list of pages at once. Its
 * advanced part opens in the same box: it also looks in texts and tags, and finds tags and commands. What was found shows in
 * the place of the lists (PanelLists).
 */
const props = defineProps<{
  selectedId: string | null
  /** In the phone's menu, which closes with Escape when there is nothing left to undo here. */
  inMenu?: boolean
  /** What was found, for a screen reader. */
  said?: string
}>()
const emit = defineEmits<{
  /** Into what was found. */
  down: []
  /** Opens the first one that was found. */
  enter: []
  /** Escape, with nothing left to undo here: back to where the person was. */
  leave: []
  /** A page was opened from here. */
  navigate: []
}>()

const { t } = useI18n()
const search = useSearchStore()
const recent = useRecentStore()
const tree = useTreeStore()
const id = useId()

const field = useTemplateRef<HTMLInputElement>('field')
const recentList = useTemplateRef<HTMLElement>('recentList')

// The shortcut is written as the person's keyboard has it.
const isMac = /Mac|iPhone|iPad/.test(globalThis.navigator?.userAgent ?? '')

const scopes = computed<{ value: SearchScope; name: string; placeholder: string }[]>(() => [
  {
    value: 'pages',
    name: t('search.scopes.pages'),
    placeholder: search.advanced ? t('search.placeholders.texts') : t('search.placeholders.pages'),
  },
  { value: 'tags', name: t('search.scopes.tags'), placeholder: t('search.placeholders.tags') },
  {
    value: 'commands',
    name: t('search.scopes.commands'),
    placeholder: t('search.placeholders.commands'),
  },
])
const placeholder = computed(
  () => scopes.value.find(({ value }) => value === search.scope)!.placeholder,
)

// ---- the focus ---------------------------------------------------------------------------------------------------------

const inField = ref(false)
/** With a finger Enter does not open anything: it puts the phone's keyboard away, so that the list has the room. */
const mouse = useMediaQuery('(pointer: fine)')
watchEffect(() => (search.enterOpens = inField.value && mouse.value))

/** Back to the field, to go on with what was typed. */
function focus() {
  field.value?.focus()
  // Safari does not give the focus to a button that is pressed, so there this would look like someone who comes to the field.
  offers.value = false
}
/** To the field from elsewhere: typing replaces the last search. */
function start() {
  field.value?.focus()
  field.value?.select()
}
defineExpose({ focus, start })

// ---- the pages opened last: a quick way back, for someone who comes to the field and has not typed anything -------------

/** Until something is typed or taken away: who empties the field wants the list back, and not something over it. */
const offers = ref(false)
const recentPages = computed(() =>
  recent.items
    .flatMap((item) => tree.byId.get(item.pageId) ?? [])
    .filter((page) => page.id !== props.selectedId)
    .slice(0, 5),
)
const showsRecent = computed(
  () => offers.value && !search.query && search.scope === 'pages' && recentPages.value.length > 0,
)

function onFocusIn(event: FocusEvent) {
  inField.value = event.target === field.value
  const before = event.relatedTarget
  const here = (event.currentTarget as HTMLElement).contains(before as Node | null)
  if (!inField.value || here) return
  offers.value = true
  if (!search.query) void recent.load()
}
function onFocusOut(event: FocusEvent) {
  inField.value = false
  if (!(event.currentTarget as HTMLElement).contains(event.relatedTarget as Node | null))
    offers.value = false
}

function openRecent() {
  offers.value = false
  emit('navigate')
}

function onRecentKey(event: KeyboardEvent) {
  const first = recentList.value?.querySelector('a')
  if (event.key !== 'Escape' && !(event.key === 'ArrowUp' && event.target === first)) return
  event.preventDefault()
  event.stopPropagation()
  field.value?.focus()
}

// ---- typing ------------------------------------------------------------------------------------------------------------

function onInput(event: Event) {
  offers.value = false
  search.setQuery((event.target as HTMLInputElement).value)
}

function empty() {
  search.setQuery('')
  focus()
}

function onKeydown(event: KeyboardEvent) {
  // Enter and the arrows are for what is being composed (Japanese, Chinese).
  if (event.isComposing || event.altKey || event.ctrlKey || event.metaKey || event.shiftKey) return
  if (event.key === 'ArrowDown') {
    event.preventDefault()
    const first = showsRecent.value ? recentList.value?.querySelector('a') : null
    if (first) first.focus()
    else emit('down')
  } else if (event.key === 'Enter') {
    event.preventDefault()
    if (mouse.value) emit('enter')
    else emit('down')
  }
}

/** One step back at a time: what was typed, then tags or commands, and then the field itself. */
function onEscape(event: KeyboardEvent) {
  if (event.isComposing) return
  if (search.query) {
    event.preventDefault()
    event.stopPropagation()
    empty()
    return
  }
  // The phone's menu closes with this key.
  if (props.inMenu) return
  event.preventDefault()
  event.stopPropagation()
  search.clear()
  emit('leave')
}

// ---- the advanced part --------------------------------------------------------------------------------------------------

function toggleAdvanced() {
  search.setAdvanced(!search.advanced)
}

function choose(scope: SearchScope, event: MouseEvent) {
  search.setScope(scope)
  // With the mouse the next thing is typing. The arrow keys, which also click, stay on the choice.
  if (event.detail > 0) void nextTick(focus)
}

const button =
  'flex size-11 shrink-0 items-center justify-center rounded hover:bg-surface-elevated focus-visible:outline-2 focus-visible:-outline-offset-2 focus-visible:outline-primary disabled:opacity-50 md:size-8 md:pointer-coarse:size-11'
</script>

<template>
  <div
    role="search"
    class="relative"
    data-testid="search"
    @focusin="onFocusIn"
    @focusout="onFocusOut"
    @keydown.esc="onEscape"
  >
    <div
      class="rounded border bg-surface-canvas"
      :class="
        inField
          ? 'border-primary outline-2 -outline-offset-1 outline-primary'
          : 'border-border-subtle hover:border-border-strong'
      "
      data-testid="search-box"
    >
      <div class="flex items-center ps-space-sm pe-0.5">
        <AppIcon
          name="search"
          :class="inField || search.query ? 'text-primary' : 'text-on-surface-variant'"
        />
        <!-- 16 px on a phone: Safari zooms in on a field with smaller text. -->
        <input
          ref="field"
          type="text"
          :value="search.query"
          :disabled="!search.available"
          :aria-label="placeholder"
          :aria-describedby="`${id}-help`"
          :placeholder="placeholder"
          autocomplete="off"
          autocapitalize="off"
          spellcheck="false"
          enterkeyhint="search"
          maxlength="500"
          class="min-h-11 min-w-0 flex-1 bg-transparent px-space-sm text-body-lg text-on-surface outline-none placeholder:text-on-surface-variant disabled:opacity-50 md:min-h-9 md:text-body-sm md:pointer-coarse:min-h-11"
          data-testid="search-input"
          @input="onInput"
          @keydown="onKeydown"
        />
        <kbd
          v-if="!search.query && !inField && !inMenu"
          class="shrink-0 pe-space-xs text-label-xs text-on-surface-variant pointer-coarse:hidden"
          aria-hidden="true"
          >{{ isMac ? t('search.shortcutMac') : t('search.shortcutOther') }}</kbd
        >
        <button
          v-if="search.query"
          type="button"
          :aria-label="t('search.clear')"
          :class="[button, 'text-on-surface-variant']"
          data-testid="search-clear"
          @click="empty"
        >
          <AppIcon name="close" />
        </button>
        <button
          type="button"
          :aria-label="t('search.advanced')"
          :title="t('search.advanced')"
          :aria-expanded="search.advanced"
          :aria-controls="`${id}-advanced`"
          :disabled="!search.available"
          :class="[button, search.advanced ? 'text-primary' : 'text-on-surface-variant']"
          data-testid="search-advanced"
          @click="toggleAdvanced"
        >
          <AppIcon name="sliders" />
        </button>
      </div>

      <div
        v-if="search.advanced"
        :id="`${id}-advanced`"
        role="radiogroup"
        :aria-label="t('search.scopeLabel')"
        class="flex gap-space-xs border-t border-border-subtle p-space-xs"
        data-testid="search-scopes"
      >
        <label
          v-for="scope in scopes"
          :key="scope.value"
          class="relative flex min-h-11 flex-1 cursor-pointer items-center justify-center rounded px-space-xs text-label-md text-on-surface-variant hover:bg-surface-elevated has-checked:bg-surface-container-high has-checked:text-on-surface has-focus-visible:outline-2 has-focus-visible:-outline-offset-2 has-focus-visible:outline-primary md:min-h-7 md:pointer-coarse:min-h-11"
        >
          <input
            type="radio"
            :name="`${id}-scope`"
            :value="scope.value"
            :checked="search.scope === scope.value"
            class="absolute inset-0 cursor-pointer appearance-none rounded outline-none"
            :data-testid="`search-scope-${scope.value}`"
            @click="choose(scope.value, $event)"
          />
          {{ scope.name }}
        </label>
      </div>
    </div>
    <p :id="`${id}-help`" class="sr-only">{{ t('search.help') }}</p>
    <p class="sr-only" role="status" data-testid="search-status">{{ said }}</p>

    <!-- Over the lists, which stay where they are. A press in it does not take the focus from the field: this would be gone
         before the click. -->
    <div
      v-if="showsRecent"
      class="absolute inset-x-0 top-full z-20 mt-space-xs rounded-lg border border-border-subtle bg-surface-elevated p-space-xs shadow-lg"
      data-testid="search-recent"
      @mousedown.prevent
      @keydown.capture="onRecentKey"
    >
      <h2
        :id="`${id}-recent`"
        class="px-space-sm py-space-xs text-label-xs text-on-surface-variant uppercase"
      >
        {{ t('search.recent') }}
      </h2>
      <ul ref="recentList" v-row-keys :aria-labelledby="`${id}-recent`">
        <li v-for="page in recentPages" :key="page.id">
          <RouterLink
            :to="{ name: 'page', params: { pageId: page.id } }"
            class="flex min-h-11 items-center gap-space-sm rounded px-space-sm text-body-sm text-on-surface hover:bg-surface-container-high focus-visible:bg-surface-container-high focus-visible:outline-2 focus-visible:-outline-offset-2 focus-visible:outline-primary md:min-h-8 md:pointer-coarse:min-h-11"
            :data-page-id="page.id"
            @click="openRecent"
          >
            <PageIcon :icon="page.icon" :kind="page.kind" fallback />
            <span class="min-w-0 flex-1 truncate">{{ page.title || t('tree.untitled') }}</span>
          </RouterLink>
        </li>
      </ul>
    </div>
  </div>
</template>
