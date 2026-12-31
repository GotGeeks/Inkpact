<script setup lang="ts">
import {
  DropdownMenuContent,
  DropdownMenuItem,
  DropdownMenuPortal,
  DropdownMenuRoot,
  DropdownMenuTrigger,
} from 'reka-ui'
import { nextTick, onMounted, ref, useTemplateRef } from 'vue'
import { useI18n } from 'vue-i18n'
import AppIcon from '../components/AppIcon.vue'
import PageIcon from '../components/PageIcon.vue'
import { isDone } from '../todos/todo'
import type { Row, DropZone } from './treeModel'

const props = defineProps<{
  row: Row
  selected: boolean
  /** The one row that can be reached with the Tab key; the arrow keys move between the rows. */
  tabbable: boolean
  renaming: boolean
  menuOpen: boolean
  /** The person may change this page: rename it, add a page inside it. Its menu is there for them. */
  canEdit: boolean
  /** The person may also take it out of its place: move it, put it in the trash (editor on its parent too). */
  canMove: boolean
  /** The person may share it: a member of the workspace who is editor or owner (run 2.3). */
  canShare: boolean
  dropZone: DropZone | null
  dragging: boolean
  draggable: boolean
  /** On a touch screen, while the list is unlocked: the rows have a column for the handle they are dragged by. */
  handles?: boolean
  /** Whether the person starred this page, for the menu item. */
  favorite?: boolean
}>()

const emit = defineEmits<{
  open: []
  toggle: []
  /** A finger is on the handle: the drag begins. */
  'handle-press': [event: PointerEvent]
  'update:menuOpen': [open: boolean]
  'rename-commit': [title: string]
  'rename-cancel': []
  'menu-rename': []
  'menu-add-subpage': []
  'menu-move': []
  'menu-favorite': []
  'menu-todo': []
  'menu-icon': []
  'menu-share': []
  'menu-trash': []
}>()

const { t } = useI18n()

// Deeper levels are indented with classes that exist in the stylesheet; no style attribute is set. On a touch screen
// the steps are smaller (12 instead of 16 px), since the expand and actions buttons are 44 px wide there and a deep
// row on a narrow phone would otherwise keep no room for its title.
const indent = [
  'ps-2',
  'ps-6 pointer-coarse:ps-5',
  'ps-10 pointer-coarse:ps-8',
  'ps-14 pointer-coarse:ps-11',
  'ps-18 pointer-coarse:ps-14',
  'ps-22 pointer-coarse:ps-17',
  'ps-26 pointer-coarse:ps-20',
  'ps-30 pointer-coarse:ps-23',
  'ps-34 pointer-coarse:ps-26',
  'ps-38 pointer-coarse:ps-29',
] as const
// The same steps past the column of the handles, which stays at the edge at every level.
const indentPastHandle = [
  'ps-10',
  'ps-13',
  'ps-16',
  'ps-19',
  'ps-22',
  'ps-25',
  'ps-28',
  'ps-31',
  'ps-34',
  'ps-37',
] as const
const indentClass = () =>
  (props.handles ? indentPastHandle : indent)[Math.min(props.row.level - 1, indent.length - 1)]

const menuItem =
  'flex min-h-11 cursor-pointer items-center rounded px-space-md text-body-sm outline-none data-[highlighted]:bg-surface-container-high md:min-h-8'

const label = () => props.row.page.title || t('tree.untitled')
const done = () => isDone(props.row.page)

const input = useTemplateRef<HTMLInputElement>('input')
const draft = ref(props.row.page.title)
let finished = false

onMounted(() => {
  if (props.renaming) focusInput()
})

function focusInput() {
  finished = false
  draft.value = props.row.page.title
  void nextTick(() => {
    input.value?.focus()
    input.value?.select()
  })
}

defineExpose({ focusInput })

function commit() {
  if (finished) return
  finished = true
  emit('rename-commit', draft.value)
}

function cancel() {
  if (finished) return
  finished = true
  emit('rename-cancel')
}
</script>

<template>
  <li
    role="treeitem"
    :aria-level="row.level"
    :aria-setsize="row.setSize"
    :aria-posinset="row.position"
    :aria-expanded="row.hasChildren ? row.expanded : undefined"
    :aria-selected="selected"
    :tabindex="tabbable ? 0 : -1"
    :draggable="draggable && !renaming"
    :data-page-id="row.page.id"
    :class="[
      'group relative flex min-h-11 cursor-pointer items-center gap-space-xs rounded pe-space-xs text-body-sm md:min-h-8',
      indentClass(),
      selected
        ? 'bg-primary-container text-on-primary-container'
        : 'text-on-surface hover:bg-surface-elevated',
      'focus-visible:outline-2 focus-visible:-outline-offset-2 focus-visible:outline-primary',
      dragging ? 'opacity-40' : '',
      // A long press opens the menu, and would select the title as well.
      'pointer-coarse:select-none',
      dropZone === 'inside'
        ? 'bg-primary-container/30 outline-2 -outline-offset-2 outline-primary'
        : '',
      dropZone === 'before' ? 'border-t-2 border-primary' : '',
      dropZone === 'after' ? 'border-b-2 border-primary' : '',
    ]"
    @click="emit('open')"
    @dblclick.prevent="canEdit && $emit('menu-rename')"
  >
    <!-- For a finger only, and so hidden for a screen reader: "Move to…" in the menu does the same. -->
    <span
      v-if="handles && canMove && !renaming"
      aria-hidden="true"
      data-testid="drag-handle"
      class="absolute inset-y-0 start-0 flex w-10 touch-none items-center justify-center"
      :class="selected ? '' : 'text-outline'"
      @pointerdown.stop="emit('handle-press', $event)"
      @click.stop
      @contextmenu.prevent.stop
    >
      <AppIcon name="grip" />
    </span>
    <button
      v-if="row.hasChildren"
      type="button"
      tabindex="-1"
      :aria-label="
        row.expanded ? t('tree.collapse', { title: label() }) : t('tree.expand', { title: label() })
      "
      class="flex size-6 pointer-coarse:size-11 shrink-0 items-center justify-center rounded text-on-surface-variant hover:bg-surface-container-high"
      @click.stop="emit('toggle')"
    >
      <AppIcon name="chevron" :class="row.expanded ? 'rotate-90' : ''" />
    </button>
    <span v-else class="size-6 pointer-coarse:size-11 shrink-0" aria-hidden="true" />

    <input
      v-if="renaming"
      ref="input"
      v-model="draft"
      type="text"
      maxlength="500"
      :aria-label="t('tree.renameLabel')"
      :placeholder="t('tree.untitled')"
      class="min-w-0 flex-1 rounded border border-primary bg-surface-canvas px-space-sm py-space-xs text-body-sm text-on-surface outline-none"
      @click.stop
      @dblclick.stop
      @keydown.enter.prevent.stop="commit"
      @keydown.esc.prevent.stop="cancel"
      @keydown.stop
      @blur="commit"
    />
    <template v-else>
      <!-- A to-do's state, not a control (run 2.5): a row is a drag target walked with the arrow keys, and a tap meant to
           open the page must not tick it. Ticking is in the list of pages, on the page and in the overview. -->
      <AppIcon
        v-if="row.page.isTodo"
        :name="done() ? 'todoDone' : 'todo'"
        :class="selected ? '' : 'text-on-surface-variant'"
        data-testid="todo-state"
      />
      <PageIcon :icon="row.page.icon" />
      <span
        class="min-w-0 flex-1 truncate"
        :class="[
          row.page.title ? '' : 'text-on-surface-variant italic',
          done() && !selected ? 'text-outline line-through' : done() ? 'line-through' : '',
        ]"
        >{{ label()
        }}<span v-if="row.page.isTodo" class="sr-only">{{
          done() ? t('todos.stateDone') : t('todos.stateOpen')
        }}</span></span
      >
    </template>

    <DropdownMenuRoot
      v-if="canEdit && !renaming"
      :open="menuOpen"
      @update:open="emit('update:menuOpen', $event)"
    >
      <DropdownMenuTrigger as-child>
        <button
          type="button"
          tabindex="-1"
          :aria-label="t('tree.actions', { title: label() })"
          :class="[
            'flex size-6 pointer-coarse:size-11 shrink-0 items-center justify-center rounded text-on-surface-variant hover:bg-surface-container-high focus-visible:opacity-100',
            menuOpen || selected
              ? 'opacity-100'
              : 'opacity-0 group-hover:opacity-100 group-focus-within:opacity-100 pointer-coarse:opacity-100',
          ]"
          @click.stop
        >
          <AppIcon name="dots" />
        </button>
      </DropdownMenuTrigger>
      <DropdownMenuPortal>
        <DropdownMenuContent
          align="end"
          :side-offset="4"
          class="z-50 max-h-(--reka-dropdown-menu-content-available-height) min-w-48 overflow-y-auto rounded-md border border-border-subtle bg-surface-elevated p-space-xs text-body-sm text-on-surface shadow-lg"
          @close-auto-focus.prevent
        >
          <DropdownMenuItem :class="menuItem" @select="emit('menu-rename')">{{
            t('tree.rename')
          }}</DropdownMenuItem>
          <DropdownMenuItem :class="menuItem" @select="emit('menu-icon')">{{
            t('icon.menu')
          }}</DropdownMenuItem>
          <DropdownMenuItem :class="menuItem" @select="emit('menu-add-subpage')">{{
            t('tree.addSubpage')
          }}</DropdownMenuItem>
          <DropdownMenuItem v-if="canMove" :class="menuItem" @select="emit('menu-move')">{{
            t('tree.moveTo')
          }}</DropdownMenuItem>
          <DropdownMenuItem :class="menuItem" @select="emit('menu-favorite')">{{
            favorite ? t('favorites.remove') : t('favorites.add')
          }}</DropdownMenuItem>
          <DropdownMenuItem :class="menuItem" @select="emit('menu-todo')">{{
            row.page.isTodo ? t('todos.makeNormal') : t('todos.make')
          }}</DropdownMenuItem>
          <DropdownMenuItem v-if="canShare" :class="menuItem" @select="emit('menu-share')">{{
            t('tree.share')
          }}</DropdownMenuItem>
          <DropdownMenuItem
            v-if="canMove"
            :class="[menuItem, 'text-error']"
            @select="emit('menu-trash')"
            >{{ t('tree.moveToTrash') }}</DropdownMenuItem
          >
        </DropdownMenuContent>
      </DropdownMenuPortal>
    </DropdownMenuRoot>
  </li>
</template>
