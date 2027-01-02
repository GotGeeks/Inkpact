<script setup lang="ts">
import { DropdownMenuRoot, DropdownMenuSeparator, DropdownMenuTrigger } from 'reka-ui'
import { computed, nextTick, onMounted, ref, useTemplateRef } from 'vue'
import { useI18n } from 'vue-i18n'
import AppIcon from '../components/AppIcon.vue'
import AppMenu from '../components/AppMenu.vue'
import AppMenuItem from '../components/AppMenuItem.vue'
import { menuSeparator } from '../components/menu'
import PageIcon from '../components/PageIcon.vue'
import TodoCheckbox from '../todos/TodoCheckbox.vue'
import { markClass } from '../search/markClass'
import { markTitle } from '../search/matchTitle'
import { dueDay, isDone, isOverdue } from '../todos/todo'
import { indentClass } from './indent'
import TreeGuides from './TreeGuides.vue'
import type { NewPageKind } from './types'
import { isFolder, type Row, type DropZone } from './treeModel'

const props = defineProps<{
  row: Row
  /** The lines from the folders that it is in (`guidesOf`). */
  guides: readonly boolean[]
  selected: boolean
  /** The one row that can be reached with the Tab key; the arrow keys move between the rows. */
  tabbable: boolean
  renaming: boolean
  menuOpen: boolean
  /** Where on the row it was asked for, from the left of the screen. Null: with a key, or by a screen reader. */
  menuX?: number | null
  /** The person may change this page: rename it, and add something to a folder. Its menu is there for them. */
  canEdit: boolean
  /** The person may also take it out of its place: move it, put it in the trash (editor on its parent too). */
  canMove: boolean
  /** The person may share it: a member of the workspace who is editor or owner (run 2.3). */
  canShare: boolean
  dropZone: DropZone | null
  dragging: boolean
  draggable: boolean
  /** While the list is unlocked: the rows have a column for the handle they are dragged by. */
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
  /** The person just came back from this page: the row is lit as well. */
  lit?: boolean
  /** The time now, for what is overdue: the list has the clock, so that a hundred rows do not each have one. */
  now: Date
}>()

const emit = defineEmits<{
  open: []
  toggle: []
  /** The box of the to-do is pressed, and the page is about to change. */
  tick: []
  /** The handle is pressed: with a finger the drag begins. */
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

const label = () => props.row.page.title || t('tree.untitled')
const done = () => isDone(props.row.page)
const folder = computed(() => isFolder(props.row.page))
/**
 * A row has a column for the arrow, one for the icon and one for the title, and leaves one empty rather than move the title. A
 * to-do's box has the column of the icon, or that of the arrow when the to-do has an icon too.
 */
const boxAt = computed(() => (props.row.page.icon ? 'arrow' : 'icon'))
const first = computed(() => {
  const { page, hasChildren } = props.row
  if (hasChildren) return 'arrow'
  if (page.isTodo && page.icon) return 'box'
  return page.isTodo || page.icon ? 'icon' : 'title'
})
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

const line = useTemplateRef<HTMLElement>('line')

/** So far from the ends of the row the menu's arrow still fits under it, whichever way the menu had to move. */
const ARROW_ROOM = 32

/** What the menu opens at, and its arrow points to: the row, at the place that was pressed. */
const menuAnchor = computed(() => {
  const element = line.value
  const x = props.menuX ?? null
  if (!element || x === null) return element ?? undefined
  return {
    // The menu goes along when the list scrolls.
    contextElement: element,
    getBoundingClientRect() {
      const { left, right, top, bottom, height } = element.getBoundingClientRect()
      const at = Math.max(left + ARROW_ROOM, Math.min(x, right - ARROW_ROOM))
      return { x: at, left: at, right: at, width: 0, y: top, top, bottom, height }
    },
  }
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
    ref="line"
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
      'relative flex min-h-11 cursor-pointer items-center gap-space-xs rounded pe-space-sm text-body-sm md:min-h-8',
      indentClass(row.level, handles),
      // The page that is open: a bar at the edge of its row. The focus ring is there in the same colour, and takes its place.
      selected
        ? 'bg-surface-container-high font-semibold text-on-surface before:absolute before:inset-y-1 before:start-0 before:w-1 before:rounded-full before:bg-primary focus-visible:before:hidden'
        : // The folder that new pages go into. The two marks differ, as both can be there at once.
          folder && marked
          ? 'bg-primary-container/20 text-on-surface'
          : [
              around ? 'text-on-surface-variant' : 'text-on-surface',
              enters || menuOpen ? 'bg-surface-elevated' : 'hover:bg-surface-elevated',
            ],
      'focus-visible:outline-2 focus-visible:-outline-offset-2 focus-visible:outline-primary',
      dragging ? 'opacity-40' : '',
      folding ? 'overflow-hidden motion-safe:animate-row-out' : '',
      landed ? 'animate-landed overflow-hidden motion-safe:animate-row-in' : '',
      lit && !landed ? 'animate-landed' : '',
      // A long press opens the menu, and on a Mac the right button, and both would select the title as well.
      renaming ? '' : 'select-none',
      dropZone === 'inside'
        ? 'bg-primary-container/30 outline-2 -outline-offset-2 outline-primary'
        : '',
      dropZone === 'before' ? 'border-t-2 border-primary' : '',
      dropZone === 'after' ? 'border-b-2 border-primary' : '',
    ]"
    @click="emit('open')"
    @dblclick.prevent="canEdit && $emit('menu-rename')"
  >
    <TreeGuides
      :guides="guides"
      :to="first"
      :open="row.hasChildren && row.expanded"
      :handles="handles"
    />
    <!-- For a finger or a mouse, and so hidden for a screen reader: "Move to…" in the menu does the same. The touch is the drag's:
         Chrome takes a finger that lifts while it moves for a flick, and then drops a tap in the next half second. -->
    <span
      v-if="handles && canMove && !renaming"
      aria-hidden="true"
      data-testid="drag-handle"
      class="absolute inset-y-0 start-0 flex w-6 cursor-grab touch-none items-center justify-center pointer-coarse:w-10"
      :class="selected ? 'text-on-surface' : 'text-outline'"
      @pointerdown.stop="emit('handle-press', $event)"
      @touchstart.prevent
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
      <AppIcon
        name="chevron"
        class="motion-safe:transition-transform motion-safe:duration-200"
        :class="row.expanded ? 'rotate-90' : ''"
      />
    </button>
    <span
      v-else-if="!row.page.isTodo"
      class="size-6 pointer-coarse:size-11 shrink-0"
      aria-hidden="true"
    />
    <!-- All of its column is the box's: a finger beside the box ticks it and does not open the page. -->
    <TodoCheckbox
      v-if="row.page.isTodo"
      :page="row.page"
      :read-only="!canEdit"
      :in-tree="boxAt"
      @press="emit('tick')"
      @click.stop
      @dblclick.stop
    />

    <span v-if="row.page.icon || !row.page.isTodo" class="flex w-5 shrink-0 justify-center">
      <PageIcon :icon="row.page.icon" :kind="row.page.kind" :open="row.expanded" />
    </span>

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
      <span
        data-testid="tree-title"
        class="min-w-0 flex-1 truncate"
        :class="[
          row.page.title ? '' : 'text-on-surface-variant italic',
          done() ? 'line-through' : '',
          // Not while it is lit: the lighter text would be hard to read on that.
          done() && !selected && !landed && !lit ? 'text-outline' : '',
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
        data-testid="enter-hint"
      />
      <!-- The space parts it from the title in the text of the row, as in its name; it is not drawn. -->
      <span
        v-if="due"
        aria-hidden="true"
        data-testid="tree-due"
        class="shrink-0 text-label-md"
        :class="due.overdue ? 'text-error' : 'text-on-surface-variant'"
        >{{ ` ${due.day}` }}</span
      >
    </template>

    <!-- The menu opens with the right button of a mouse, a finger that rests on the row, or a key. None of those is something
         that a screen reader can point out, so for that there is a button too. -->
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
          class="sr-only"
          @click.stop
        />
      </DropdownMenuTrigger>
      <AppMenu :reference="menuAnchor" @close-auto-focus.prevent="emit('menu-closed')">
        <!-- First what it is for: putting things in it. -->
        <template v-if="folder">
          <AppMenuItem icon="page" @select="emit('menu-add', 'page')">{{
            t('tree.addPageIn')
          }}</AppMenuItem>
          <AppMenuItem icon="todo" @select="emit('menu-add', 'todo')">{{
            t('tree.addTodoIn')
          }}</AppMenuItem>
          <AppMenuItem icon="folder" @select="emit('menu-add', 'folder')">{{
            t('tree.addFolderIn')
          }}</AppMenuItem>
          <DropdownMenuSeparator :class="menuSeparator" />
        </template>
        <AppMenuItem icon="pencil" @select="emit('menu-rename')">{{
          t('tree.rename')
        }}</AppMenuItem>
        <AppMenuItem icon="smile" @select="emit('menu-icon')">{{ t('icon.menu') }}</AppMenuItem>
        <AppMenuItem v-if="canMove" icon="moveTo" @select="emit('menu-move')">{{
          t('tree.moveTo')
        }}</AppMenuItem>
        <AppMenuItem icon="star" @select="emit('menu-favorite')">{{
          favorite ? t('favorites.remove') : t('favorites.add')
        }}</AppMenuItem>
        <AppMenuItem
          v-if="!folder"
          :icon="row.page.isTodo ? 'page' : 'todoDone'"
          @select="emit('menu-todo')"
          >{{ row.page.isTodo ? t('todos.makeNormal') : t('todos.make') }}</AppMenuItem
        >
        <AppMenuItem v-if="canShare" icon="share" @select="emit('menu-share')">{{
          t('tree.share')
        }}</AppMenuItem>
        <template v-if="canMove">
          <DropdownMenuSeparator :class="menuSeparator" />
          <AppMenuItem icon="trash" danger @select="emit('menu-trash')">{{
            t('tree.moveToTrash')
          }}</AppMenuItem>
        </template>
      </AppMenu>
    </DropdownMenuRoot>
  </li>
</template>
