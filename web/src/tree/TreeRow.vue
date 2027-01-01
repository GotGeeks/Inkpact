<script setup lang="ts">
import {
  DropdownMenuContent,
  DropdownMenuItem,
  DropdownMenuPortal,
  DropdownMenuRoot,
  DropdownMenuTrigger,
} from 'reka-ui'
import { computed, nextTick, onMounted, ref, useTemplateRef } from 'vue'
import { useI18n } from 'vue-i18n'
import AppIcon from '../components/AppIcon.vue'
import PageIcon from '../components/PageIcon.vue'
import TodoCheckbox from '../todos/TodoCheckbox.vue'
import { markClass } from '../search/markClass'
import { markTitle } from '../search/matchTitle'
import { dueDay, isDone, isOverdue } from '../todos/todo'
import { indentClass } from './indent'
import type { NewPageKind } from './types'
import { isFolder, type Row, type DropZone } from './treeModel'

const props = defineProps<{
  row: Row
  selected: boolean
  /** The one row that can be reached with the Tab key; the arrow keys move between the rows. */
  tabbable: boolean
  renaming: boolean
  menuOpen: boolean
  /** The person may change this page: rename it, and add something to a folder. Its menu is there for them. */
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
  /** The one row that the list has selected: the folder that was pressed, and else the page that is open. */
  marked: boolean
  /** While the list is filtered: the words that were searched for, to mark in the title. */
  words?: readonly string[]
  /** It was not found itself, and is there to say where the rows below it are. */
  around?: boolean
  /** Enter in the search field opens this one. */
  enters?: boolean
  /** A to-do that was ticked or unticked here, on its way to its new place: the row folds shut. */
  folding?: boolean
  /** It just arrived there: the row opens, and is lit for a moment. */
  landed?: boolean
  /** The time now, for what is overdue: the list has the clock, so that a hundred rows do not each have one. */
  now: Date
}>()

const emit = defineEmits<{
  open: []
  toggle: []
  /** The box of the to-do is pressed, and the page is about to change. */
  tick: []
  /** A finger is on the handle: the drag begins. */
  'handle-press': [event: PointerEvent]
  'update:menuOpen': [open: boolean]
  'rename-commit': [title: string]
  'rename-cancel': []
  /** The menu is gone from the screen, and the focus with it. */
  'menu-closed': []
  'menu-rename': []
  'menu-add': [kind: NewPageKind]
  'menu-move': []
  'menu-favorite': []
  'menu-todo': []
  'menu-icon': []
  'menu-share': []
  'menu-trash': []
}>()

const { t, locale } = useI18n()

const menuItem =
  'flex min-h-11 cursor-pointer items-center rounded px-space-md text-body-sm outline-none data-[highlighted]:bg-surface-container-high md:min-h-8'

const label = () => props.row.page.title || t('tree.untitled')
const done = () => isDone(props.row.page)
const folder = computed(() => isFolder(props.row.page))
/** The title in pieces, when something in it is marked. */
const pieces = computed(() =>
  props.words?.length && !props.around && props.row.page.title
    ? markTitle(props.row.page.title, props.words)
    : null,
)

/** The day that an open to-do is due, and whether its time has passed. */
const due = computed(() => {
  const { page } = props.row
  if (!page.isTodo || !page.dueAt || isDone(page)) return null
  return {
    day: dueDay(page.dueAt, props.now, locale.value),
    overdue: isOverdue(page, props.now),
  }
})

/**
 * The row's name, in one piece: its box and buttons have names of their own, which would be read as part of it. It begins with
 * the text that is on the screen, as someone who speaks to their computer says what they see (WCAG 2.5.3).
 */
const name = computed(() => {
  const { page } = props.row
  if (folder.value)
    return label() + (props.row.empty ? t('tree.isEmptyFolder') : t('tree.isFolder'))
  if (!page.isTodo) return label()
  const day = due.value ? ` ${due.value.day}` : ''
  // Late is said in words too, not by its colour alone.
  const late = due.value?.overdue ? `, ${t('todos.sections.overdue')}` : ''
  return `${label()}${day}${t('todos.stateOpen')}${late}`
})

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
    :aria-selected="marked"
    :aria-current="selected ? 'page' : undefined"
    :aria-label="name"
    :aria-checked="row.page.isTodo ? done() : undefined"
    :tabindex="tabbable ? 0 : -1"
    :draggable="draggable && !renaming"
    :data-page-id="row.page.id"
    :data-line-id="row.page.id"
    :class="[
      'group relative flex min-h-11 cursor-pointer items-center gap-space-xs rounded pe-space-xs text-body-sm md:min-h-8',
      indentClass(row.level, handles),
      // The page that is open: a bar at the edge of its row. The focus ring is there in the same colour, and takes its place.
      selected
        ? 'bg-surface-container-high font-semibold text-on-surface before:absolute before:inset-y-1 before:start-0 before:w-1 before:rounded-full before:bg-primary focus-visible:before:hidden'
        : // The folder that new pages go into. The two marks differ, as both can be there at once.
          folder && marked
          ? 'bg-primary-container/20 text-on-surface'
          : [
              around ? 'text-on-surface-variant' : 'text-on-surface',
              enters ? 'bg-surface-elevated' : 'hover:bg-surface-elevated',
            ],
      'focus-visible:outline-2 focus-visible:-outline-offset-2 focus-visible:outline-primary',
      dragging ? 'opacity-40' : '',
      folding ? 'overflow-hidden motion-safe:animate-row-out' : '',
      landed ? 'animate-landed overflow-hidden motion-safe:animate-row-in' : '',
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
      :class="selected ? 'text-on-surface' : 'text-outline'"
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
    <span
      v-else-if="!row.page.isTodo"
      class="size-6 pointer-coarse:size-11 shrink-0"
      aria-hidden="true"
    />
    <!-- In the place of the arrow, so that the titles stay in line. All of it is the box's: a finger beside the box ticks it
         and does not open the page. -->
    <TodoCheckbox
      v-if="row.page.isTodo"
      :page="row.page"
      :read-only="!canEdit"
      in-tree
      @press="emit('tick')"
      @click.stop
      @dblclick.stop
    />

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
      <PageIcon :icon="row.page.icon" :kind="row.page.kind" :open="row.expanded" />
      <span
        class="min-w-0 flex-1 truncate"
        :class="[
          row.page.title ? '' : 'text-on-surface-variant italic',
          done() ? 'line-through' : '',
          // Not while it is lit: the lighter text would be hard to read on that.
          done() && !selected && !landed ? 'text-outline' : '',
        ]"
        ><template v-if="pieces"
          ><template v-for="(piece, i) in pieces" :key="i"
            ><mark v-if="piece.match" :class="markClass">{{ piece.text }}</mark
            ><template v-else>{{ piece.text }}</template></template
          ></template
        ><template v-else>{{ label() }}</template></span
      >
      <AppIcon
        v-if="enters"
        name="enter"
        class="text-on-surface-variant"
        :class="canEdit && !selected && !due ? 'group-hover:invisible pointer-fine:-me-6' : ''"
        data-testid="enter-hint"
      />
      <!-- With a mouse the menu's button comes over it when the row is pointed at, so that the title keeps the room.
           The space parts it from the title in the text of the row, as in its name; it is not drawn. -->
      <span
        v-if="due"
        aria-hidden="true"
        data-testid="tree-due"
        class="shrink-0 text-label-md"
        :class="[
          due.overdue ? 'text-error' : 'text-on-surface-variant',
          canEdit && !selected && !menuOpen
            ? 'pointer-fine:-me-7 pointer-fine:group-hover:invisible'
            : '',
        ]"
        >{{ ` ${due.day}` }}</span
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
              : 'opacity-0 group-hover:opacity-100 pointer-coarse:opacity-100',
            // The due date is in its place: a row that the arrow keys come to keeps that.
            due ? '' : 'group-focus-within:opacity-100',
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
          @close-auto-focus.prevent="emit('menu-closed')"
        >
          <!-- First what it is for: putting things in it. -->
          <template v-if="folder">
            <DropdownMenuItem :class="menuItem" @select="emit('menu-add', 'page')">{{
              t('tree.addPageIn')
            }}</DropdownMenuItem>
            <DropdownMenuItem :class="menuItem" @select="emit('menu-add', 'todo')">{{
              t('tree.addTodoIn')
            }}</DropdownMenuItem>
            <DropdownMenuItem :class="menuItem" @select="emit('menu-add', 'folder')">{{
              t('tree.addFolderIn')
            }}</DropdownMenuItem>
          </template>
          <DropdownMenuItem :class="menuItem" @select="emit('menu-rename')">{{
            t('tree.rename')
          }}</DropdownMenuItem>
          <DropdownMenuItem :class="menuItem" @select="emit('menu-icon')">{{
            t('icon.menu')
          }}</DropdownMenuItem>
          <DropdownMenuItem v-if="canMove" :class="menuItem" @select="emit('menu-move')">{{
            t('tree.moveTo')
          }}</DropdownMenuItem>
          <DropdownMenuItem :class="menuItem" @select="emit('menu-favorite')">{{
            favorite ? t('favorites.remove') : t('favorites.add')
          }}</DropdownMenuItem>
          <DropdownMenuItem v-if="!folder" :class="menuItem" @select="emit('menu-todo')">{{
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
