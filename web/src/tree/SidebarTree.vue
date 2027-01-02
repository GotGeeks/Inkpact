<script setup lang="ts">
import { computed, nextTick, onBeforeUnmount, ref, useTemplateRef, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import AppIcon from '../components/AppIcon.vue'
import AddMenu from '../layout/AddMenu.vue'
import { useLongPress } from '../composables/useLongPress'
import { useMediaQuery } from '../composables/useMediaQuery'
import { useTouchDrag } from '../composables/useTouchDrag'
import SharePageDialog from '../sharing/SharePageDialog.vue'
import { searchWords } from '../search/matchTitle'
import { useFavoritesStore } from '../stores/favorites'
import { useSearchStore } from '../stores/search'
import { useTreeStore } from '../stores/tree'
import MovePageDialog from './MovePageDialog.vue'
import PageIconDialog from './PageIconDialog.vue'
import { isDone } from '../todos/todo'
import { useNow } from '../todos/useNow'
import CompletedLine from './CompletedLine.vue'
import { indentClass } from './indent'
import TreeGuides from './TreeGuides.vue'
import TrashPageDialog from './TrashPageDialog.vue'
import TreeRow from './TreeRow.vue'
import { createTypeAhead, typesLetter } from './typeAhead'
import { useJustLeft } from '../layout/justLeft'
import { useSettling } from './useSettling'
import {
  ancestorIds,
  descendantIds,
  dropPosition,
  guidesOf,
  isCompletedRow,
  isFolder,
  keyboardMove,
  lineId,
  parentLine,
  treeLines,
  zoneAt,
  type DropZone,
  type MoveDirection,
  type Row,
  type TreeLine,
} from './treeModel'
import type { NewPageKind } from './types'

const props = defineProps<{
  selectedId: string | null
  /** The + is above the list; a phone has it in its bar. */
  withAdd?: boolean
  /** The list is out of sight: on a phone another screen is open. */
  away?: boolean
}>()
const emit = defineEmits<{
  open: [id: string]
  /** A page was just made, for the caller to show. In the sidebar its title is typed in the list; a phone shows the page only. */
  created: [id: string]
  /** Escape, with nothing left to undo here: back to where the person was. */
  leave: []
  /** Past the first or the last line that was found: to the search field, or to what else was found. */
  past: [edge: 'first' | 'last']
}>()

const { t } = useI18n()
const tree = useTreeStore()
const favorites = useFavoritesStore()
const search = useSearchStore()

const now = useNow()

// ---- the search: only what has this in its title, with the folders around it. The field is above all the lists -----------

const filtered = computed(() => search.titles)
const words = computed(() => (filtered.value ? searchWords(search.text) : []))
/** The first one that was found: the lines above it only say where it is. */
const firstFound = computed(
  () => filtered.value?.lines.find((line) => filtered.value?.found.has(line.page.id)) ?? null,
)

const scroller = useTemplateRef<HTMLElement>('scroller')
watch(
  () => search.text,
  (text, before) => {
    if (text) scroller.value?.scrollTo?.({ top: 0 })
    // The whole list is back: the page that is open would be somewhere in it, out of sight.
    else if (before) void nextTick(showOpenPage)
  },
)
function showOpenPage() {
  list.value
    ?.querySelector<HTMLElement>('[aria-current="page"]')
    ?.scrollIntoView?.({ block: 'nearest' })
}

const justLeft = useJustLeft()

/** The to-dos that were ticked with their box a moment ago, and are still on their way to or from Completed. */
const settling = useSettling((id) => {
  const page = tree.byId.get(id)
  return page?.isTodo ? isDone(page) : undefined
})
/** The box of a to-do is pressed. In a list that is filtered it stays where it is by itself. */
function onTick(id: string) {
  if (!filtered.value) settling.press(id)
}
/** Whether to-dos just went under the Completed line of this place: which arrival it was, or 0. */
function landedIn(parentId: string | null): number {
  const { round, ids } = settling.landed.value
  const here = [...ids].some((id) => {
    const page = tree.byId.get(id)
    return page !== undefined && page.parentId === parentId && isDone(page)
  })
  return here ? round : 0
}

/** What the list shows: the pages, and a line for the done to-dos of each place. */
const lines = computed<TreeLine[]>(
  () =>
    filtered.value?.lines ??
    treeLines(tree.pages, tree.expanded, (page) => settling.placeOf(page.id) ?? isDone(page)),
)
const guides = computed(() => guidesOf(lines.value))
/** The pages among them. */
const rows = computed(() => lines.value.filter((line): line is Row => !isCompletedRow(line)))

// Pages are dragged only once the person has unlocked the list: a thumb that scrolls would otherwise move one by accident, and
// with a mouse the lock shows that they can be moved at all. Each row then has a handle. A mouse or a pen may take the row
// anywhere; a finger would scroll there, and needs the handle.
// Not in a list that is filtered: what is between two rows there is not on the screen.
const mouse = useMediaQuery('(pointer: fine)')
const touch = useMediaQuery('(pointer: coarse)')
/** Whether there is anything here to drag, and so a lock to open. */
const canUnlock = computed(
  () =>
    (mouse.value || touch.value) &&
    !filtered.value &&
    rows.value.some((row) => canMovePage(row.page.id)),
)
/** Not kept anywhere: on a phone the list is locked again each time that one comes back to it. */
const unlocked = ref(false)
watch(
  () => props.away,
  (away) => away && (unlocked.value = false),
)
/** The column of the handles is there for the whole tree or not at all, so that the titles stay in line. */
const handles = computed(() => canUnlock.value && unlocked.value)
/** The browser drags the rows itself, for a mouse or a pen. */
const dragsRows = computed(() => handles.value && mouse.value)

// ---- focus: one row at a time can be reached with Tab; the arrow keys move between them -----------------------------

const focusedId = ref<string | null>(null)
const tabbableId = computed(() => {
  const ids = lines.value.map(lineId)
  if (focusedId.value && ids.includes(focusedId.value)) return focusedId.value
  if (tree.selectedFolder && ids.includes(tree.selectedFolder.id)) return tree.selectedFolder.id
  if (props.selectedId && ids.includes(props.selectedId)) return props.selectedId
  return ids[0] ?? null
})

const list = useTemplateRef<HTMLElement>('list')

function focusRow(id: string) {
  focusedId.value = id
  void nextTick(() =>
    [...(list.value?.querySelectorAll<HTMLElement>('[data-line-id]') ?? [])]
      .find((element) => element.dataset.lineId === id)
      ?.focus(),
  )
}

/** The line that has the focus, or that something in it has. */
const focusedLine = () =>
  list.value?.contains(document.activeElement)
    ? (document.activeElement?.closest<HTMLElement>('[data-line-id]')?.dataset.lineId ?? null)
    : null

/** The lines that take over the focus from this one: those below it, then those above, nearest first, without `except`. */
function successors(from: readonly TreeLine[], id: string, except: ReadonlySet<string>): string[] {
  const ids = from.map(lineId)
  const at = ids.indexOf(id)
  return [...ids.slice(at + 1), ...ids.slice(0, Math.max(at, 0)).reverse()].filter(
    (other) => !except.has(other),
  )
}

/** The first of these that is on the screen now. */
function firstShown(ids: readonly string[]): string | null {
  const shown = new Set(lines.value.map(lineId))
  return ids.find((id) => shown.has(id)) ?? null
}

// The line with the focus can go away or go to the other list, whoever did it: a to-do is ticked, its branch is closed with
// the mouse, someone else moves the page. The focus is not lost and does not jump.
watch(lines, (now, before) => {
  const id = focusedLine()
  const line = before.find((each) => lineId(each) === id)
  if (!id || !line) return
  const page = tree.byId.get(id)
  const after = successors(before, id, descendantIds(tree.pages, id))

  // Ticked or unticked: it stays at this place, on the next row, so that a list is ticked off from top to bottom.
  if (page && !isCompletedRow(line) && isDone(page) !== isDone(line.page)) {
    const next = firstShown([...after, ...now.map(lineId)])
    if (next) focusRow(next)
    return
  }
  if (now.some((each) => lineId(each) === id)) return
  // Gone from the screen: to the nearest branch it was in, or else to the row that took its place.
  const above = isCompletedRow(line) ? [] : ancestorIds(tree.pages, id)
  const next = firstShown([...above, ...after])
  void nextTick(() => {
    if (next && document.activeElement === document.body) focusRow(next)
  })
})

// ---- rename ------------------------------------------------------------------------------------------------------------

const renamingId = ref<string | null>(null)
const rowRefs = ref<Record<string, InstanceType<typeof TreeRow> | null>>({})

/** Whether a page can be taken out of where it is: moved or trashed (editor on its parent too, run 2.2). */
const canMovePage = (id: string) =>
  tree.canEditPage(id) && tree.canChangePlace(tree.byId.get(id)?.parentId ?? null)

function startRename(id: string) {
  if (!tree.canEditPage(id)) return
  // The row has no menu while its title is typed, so the menu cannot say itself that it closed.
  menuOpenId.value = null
  renamingId.value = id
  void nextTick(() => rowRefs.value[id]?.focusInput())
}

async function commitRename(id: string, title: string) {
  renamingId.value = null
  if (title.trim() !== (tree.byId.get(id)?.title ?? '')) await tree.rename(id, title)
  focusRow(id)
}

function cancelRename(id: string) {
  renamingId.value = null
  focusRow(id)
}

// ---- creating, moving, trashing ----------------------------------------------------------------------------------------

/** Makes something in this place, by itself in the selected folder. That one stays selected, for the next one. */
async function add(
  kind: NewPageKind = 'page',
  parentId: string | null = tree.selectedFolder?.id ?? null,
) {
  const change = await tree.create(
    '',
    { parentId },
    { isTodo: kind === 'todo', folder: kind === 'folder' },
  )
  if (!change) return
  const id = change.page.id
  search.clear()
  tree.reveal(id)
  // A folder has no page to open: the page that is open stays.
  if (kind !== 'folder') {
    emit('created', id)
    if (!props.withAdd) return
  }
  await nextTick()
  startRename(id)
}

// ---- folders (run 2.10c) -----------------------------------------------------------------------------------------------

/** Pressing a folder: it is the one that things go into from now on, and it opens or closes. The open page stays. */
function pressFolder(row: Row) {
  const id = row.page.id
  // Among what was found nothing can fold: there it leads to the folder in the whole list, with all that is in it.
  if (filtered.value) {
    search.clear()
    tree.showFolder(id)
    return
  }
  tree.selectFolder(id)
  tree.setExpanded(id, !row.expanded)
}

function openRow(row: Row) {
  if (isFolder(row.page)) {
    pressFolder(row)
    return
  }
  tree.selectFolder(null)
  emit('open', row.page.id)
}

function toggleRow(row: Row) {
  if (isFolder(row.page)) pressFolder(row)
  else if (!filtered.value) tree.setExpanded(row.page.id, !row.expanded)
}

// An address, a favourite or a search result of a folder leads here, as it has no page. Once the list is on the screen: what is
// out of sight does not get the focus.
watch(
  () => (props.away ? null : tree.folderToShow),
  (id) => {
    if (!id) return
    tree.folderToShow = null
    search.clear()
    // The focus brings it into view, and says to a screen reader where one is.
    focusRow(id)
  },
  { immediate: true, flush: 'post' },
)

async function moveWith(id: string, direction: MoveDirection) {
  const position = keyboardMove(tree.pages, id, direction)
  // The page and the place it goes to must both be the person's to change, as the server asks.
  if (!position || filtered.value || !canMovePage(id) || !tree.canChangePlace(position.parentId))
    return
  if (await tree.move(id, position)) focusRow(id)
}

/** The page that the question is about: whether it may go to the trash. */
const trashingId = ref<string | null>(null)
let afterTrash: { asked: string; next: string[] } | null = null

function askTrash(id: string) {
  // What is inside the page goes along with it, so none of that can be the next row.
  afterTrash = { asked: id, next: successors(lines.value, id, descendantIds(tree.pages, id)) }
  trashingId.value = id
}

/**
 * Focus goes to the row below, or above when it was the last, so that the keyboard does not lose its place. A page that
 * stayed keeps it.
 */
function onTrashQuestionClosed() {
  if (!afterTrash) return
  const { asked, next } = afterTrash
  afterTrash = null
  const id = tree.byId.has(asked) ? asked : firstShown(next)
  if (id) focusRow(id)
}

const movingId = ref<string | null>(null)
/** The page whose icon is being chosen. */
const iconId = ref<string | null>(null)
const iconPage = computed(() => (iconId.value ? (tree.byId.get(iconId.value) ?? null) : null))
const sharingId = ref<string | null>(null)
// The dialog is for a page of the tree: when it leaves (trashed here or by another client), the dialog goes with it.
watch(
  () => sharingId.value !== null && !tree.byId.has(sharingId.value),
  (gone) => {
    if (gone) sharingId.value = null
  },
)
// The question about the trash too, when someone else was first.
watch(
  () => trashingId.value !== null && !tree.byId.has(trashingId.value),
  (gone) => {
    if (gone) trashingId.value = null
  },
)

// ---- ticking -----------------------------------------------------------------------------------------------------------

/** By the space bar. The box in the row does it by itself. */
function tick(id: string) {
  const page = tree.byId.get(id)
  if (!page?.isTodo || !tree.canEditPage(id)) return
  void tree.setTodo(id, { completed: !isDone(page) })
}

// ---- the menu of a row -------------------------------------------------------------------------------------------------

const menuOpenId = ref<string | null>(null)
/** Where on its row it was asked for with a mouse or a finger. */
const menuX = ref<number | null>(null)

function openMenu(id: string, x: number | null = null) {
  menuOpenId.value = id
  menuX.value = x
}

/** The first of the row and the branches it is in that is on the screen: a page can be moved into a folder that is closed. */
function focusNear(id: string) {
  const near = firstShown([id, ...ancestorIds(tree.pages, id)]) ?? tabbableId.value
  if (near) focusRow(near)
}

/** What was chosen in the menu may have taken the focus: the title field, a dialog. Otherwise the row has it again. */
function onMenuClosed(id: string) {
  // Said while the menu is still there.
  setTimeout(() => {
    // The right button went to another row, whose menu is open by now.
    if (menuOpenId.value) return
    const active = document.activeElement
    if (!active || active === document.body || active.closest('[role="menu"]')) focusNear(id)
  })
}

/** A dialog that was opened from the menu of a row: its button is gone with the menu. */
let askedFrom: string | null = null
watch([iconId, movingId, sharingId], (ids) => {
  askedFrom = ids.find((id) => id !== null) ?? askedFrom
})
function onDialogClosed(event: Event) {
  if (!askedFrom) return
  event.preventDefault()
  focusNear(askedFrom)
}

/** The focus goes along to the new place, unless the person is somewhere else by now. */
function onMoved(id: string) {
  if (hasFocus() || document.activeElement === document.body) focusNear(id)
}

const pageIdAt = (element: Element | null) =>
  element?.closest<HTMLElement>('[data-page-id]')?.dataset.pageId ?? null

/** The page whose menu a press here opens. The title field has none: there it is about the text. */
function menuPageAt(pressed: Element): string | null {
  const id = pageIdAt(pressed)
  return id && tree.canEditPage(id) && !pressed.closest('input') ? id : null
}

/** A finger that rests on a row opens its menu. */
const longPress = useLongPress(
  (pressed, x) => {
    const id = menuPageAt(pressed)
    if (id) openMenu(id, x)
  },
  (pressed) => menuPageAt(pressed) !== null,
)

/** So does the right button of a mouse. A row without a menu leaves the browser's own. */
function onContextmenu(event: MouseEvent) {
  // It was the long press, which Android also says this way.
  if (event.defaultPrevented || !(event.target instanceof Element)) return
  const id = menuPageAt(event.target)
  if (!id) return
  event.preventDefault()
  openMenu(id, event.clientX)
}

// ---- keyboard ----------------------------------------------------------------------------------------------------------

const typeAhead = createTypeAhead()

const titleOf = (line: TreeLine) =>
  isCompletedRow(line) ? t('todos.sections.completed') : line.page.title || t('tree.untitled')

/** The keys that every line has: going to another one, and opening and closing. Returns whether the key was one of them. */
function walk(event: KeyboardEvent, line: TreeLine, index: number): boolean {
  if (event.altKey || event.ctrlKey || event.metaKey) return false
  const all = lines.value
  const id = lineId(line)
  const canOpen = isCompletedRow(line) || line.hasChildren
  const goTo = (to: TreeLine | null | undefined) => {
    if (to) focusRow(lineId(to))
  }

  switch (event.key) {
    case 'ArrowDown':
      if (filtered.value && index === all.length - 1) emit('past', 'last')
      else goTo(all[index + 1])
      break
    case 'ArrowUp':
      if (filtered.value && index === 0) emit('past', 'first')
      else goTo(all[index - 1])
      break
    case 'Home':
      goTo(all[0])
      break
    case 'End':
      goTo(all.at(-1))
      break
    case 'ArrowRight':
      if (canOpen && !line.expanded) {
        if (!filtered.value) tree.setExpanded(id, true)
      } else if (canOpen) goTo(all[index + 1])
      break
    case 'ArrowLeft':
      if (line.expanded && !filtered.value) tree.setExpanded(id, false)
      else goTo(parentLine(all, index))
      break
    case 'Enter':
    case ' ':
      if (!isCompletedRow(line)) return false
      tree.setExpanded(id, !line.expanded)
      break
    default: {
      if (!typesLetter(event)) return false
      goTo(all[typeAhead(event.key, all.map(titleOf), index)])
    }
  }
  event.preventDefault()
  return true
}

function onKeydown(event: KeyboardEvent, line: TreeLine, index: number) {
  // Keys typed in the title field or pressed on a button inside the row are theirs.
  if (event.target !== event.currentTarget) return
  if (walk(event, line, index) || isCompletedRow(line)) return
  const row = line
  const id = row.page.id

  if (event.altKey && !event.ctrlKey && !event.metaKey) {
    const direction: Partial<Record<string, MoveDirection>> = {
      ArrowUp: 'up',
      ArrowDown: 'down',
      ArrowRight: 'indent',
      ArrowLeft: 'outdent',
    }
    const move = direction[event.key]
    if (move && canMovePage(id)) {
      event.preventDefault()
      void moveWith(id, move)
    }
    return
  }
  if (event.ctrlKey || event.metaKey) return

  switch (event.key) {
    case 'Enter':
      event.preventDefault()
      openRow(row)
      break
    case ' ':
      event.preventDefault()
      if (row.page.isTodo) tick(id)
      else openRow(row)
      break
    case 'Escape':
      if (filtered.value) {
        event.preventDefault()
        event.stopPropagation()
        emit('past', 'first')
        break
      }
      event.preventDefault()
      event.stopPropagation()
      if (tree.selectedFolder) tree.selectFolder(null)
      else emit('leave')
      break
    case 'F2':
      event.preventDefault()
      startRename(id)
      break
    case 'Delete':
      if (canMovePage(id)) {
        event.preventDefault()
        askTrash(id)
      }
      break
    case 'ContextMenu':
      event.preventDefault()
      if (tree.canEditPage(id)) openMenu(id)
      break
    case 'F10':
      if (event.shiftKey && tree.canEditPage(id)) {
        event.preventDefault()
        openMenu(id)
      }
      break
  }
}

// ---- dragging ----------------------------------------------------------------------------------------------------------

const draggingId = ref<string | null>(null)
const hint = ref<{ id: string; zone: DropZone } | null>(null)
let openTimer: ReturnType<typeof setTimeout> | undefined

function clearDrag() {
  draggingId.value = null
  hint.value = null
  clearTimeout(openTimer)
}

onBeforeUnmount(() => clearTimeout(openTimer))

function onDragStart(event: DragEvent, row: Row) {
  draggingId.value = row.page.id
  if (event.dataTransfer) {
    event.dataTransfer.effectAllowed = 'move'
    // Some browsers do not start a drag without data. The page id is all there is to carry.
    event.dataTransfer.setData('text/plain', row.page.id)
  }
}

function noTarget() {
  hint.value = null
  clearTimeout(openTimer)
}

/** Shows where the page goes when it is let go at this height of a row. Returns whether it can go there. */
function dragOver(element: Element, clientY: number, row: Row): boolean {
  const dragged = draggingId.value
  if (!dragged) return false
  const box = element.getBoundingClientRect()
  const zone = zoneAt(clientY - box.top, box.height, isFolder(row.page))
  const target = dropPosition(tree.pages, dragged, row.page.id, zone)
  if (!target || !tree.canChangePlace(target.parentId)) {
    noTarget()
    return false
  }

  if (hint.value?.id !== row.page.id || hint.value.zone !== zone) {
    hint.value = { id: row.page.id, zone }
    clearTimeout(openTimer)
    // Held over a closed branch for a moment, it opens, so that a page can be dropped deep inside.
    if (zone === 'inside' && row.hasChildren && !row.expanded) {
      openTimer = setTimeout(() => tree.setExpanded(row.page.id, true), 700)
    }
  }
  return true
}

/** Lets the dragged page go where the hint says. */
async function drop() {
  const dragged = draggingId.value
  const target = hint.value
  clearDrag()
  if (!dragged || !target) return
  const position = dropPosition(tree.pages, dragged, target.id, target.zone)
  if (!position || !canMovePage(dragged) || !tree.canChangePlace(position.parentId)) return
  if (await tree.move(dragged, position)) focusRow(dragged)
}

function onDragOver(event: DragEvent, row: Row) {
  if (!dragOver(event.currentTarget as Element, event.clientY, row)) return
  event.preventDefault() // allows the drop
  if (event.dataTransfer) event.dataTransfer.dropEffect = 'move'
}

function onDrop(event: DragEvent, row: Row) {
  if (hint.value?.id !== row.page.id) {
    clearDrag()
    return
  }
  event.preventDefault()
  void drop()
}

// By its handle, with a finger, or with a mouse on a device that is mostly touched. The row under the finger is looked up, as
// the events of a touch all go to the handle.
const touchDrag = useTouchDrag({
  onMove(x, y) {
    const element = document.elementFromPoint(x, y)?.closest('[data-page-id]') ?? null
    const row = rows.value.find((item) => item.page.id === pageIdAt(element))
    if (element && row && list.value?.contains(element)) dragOver(element, y, row)
    else noTarget()
  },
  onDrop: () => void drop(),
  onCancel: clearDrag,
})

function onHandlePress(event: PointerEvent, row: Row) {
  if (draggingId.value || (dragsRows.value && event.pointerType !== 'touch')) return
  draggingId.value = row.page.id
  touchDrag.start(event)
}

const root = useTemplateRef<HTMLElement>('root')

/**
 * For the key that goes to the list (F6): to the page that is open, or on a phone the one that was, or else to the row that was
 * reached last.
 */
function focusOpenPage(open: string | null = props.selectedId): boolean {
  if (open && !filtered.value) tree.reveal(open)
  const id = lines.value.some((line) => lineId(line) === open) ? open : tabbableId.value
  if (id) {
    focusRow(id)
    return true
  }
  // Nothing in it yet, or nothing found: to what makes the first page.
  const button = root.value?.querySelector('button')
  button?.focus()
  return Boolean(button)
}
const hasFocus = () => root.value?.contains(document.activeElement) === true

/** From the search field, or from what else was found, into the list. False when there is no line in it. */
function focusEdge(edge: 'first' | 'last'): boolean {
  const line = lines.value.at(edge === 'first' ? 0 : -1)
  if (line) focusRow(lineId(line))
  return Boolean(line)
}

/** Enter in the search field: as a press on the first one that was found, and the focus goes there. */
function openFirst(): boolean {
  const row = firstFound.value
  if (!row) return false
  // A folder takes the focus itself, in the whole list.
  if (!isFolder(row.page)) focusRow(row.page.id)
  openRow(row)
  return true
}

defineExpose({ add, hasFocus, focusOpenPage, focusEdge, openFirst })
</script>

<template>
  <!-- In the sidebar the tree takes the room that is left and scrolls by itself. On a phone it is part of the one list that
       scrolls, and the + is in the bar below it. -->
  <div
    ref="root"
    class="flex flex-col gap-space-xs md:min-h-26 md:flex-1 md:gap-space-sm md:[@media(max-height:32rem)]:min-h-48"
    @click.self="tree.selectFolder(null)"
  >
    <div class="flex items-center justify-between gap-space-sm px-space-md md:px-space-sm">
      <h2
        id="pages-label"
        class="flex-1 text-label-xs font-semibold text-on-surface-variant uppercase"
      >
        {{ t('tree.label') }}
      </h2>
      <!-- The name stays the same; the state is said by aria-pressed. On a touch screen the margins keep most of the
           44 px of the button out of the height of the heading, and put it above the menus of the rows. -->
      <button
        v-if="canUnlock"
        type="button"
        :aria-label="t('tree.reorder')"
        :aria-pressed="unlocked"
        data-testid="reorder-toggle"
        :class="[
          '-my-space-sm -me-space-xs flex size-8 pointer-coarse:size-11 shrink-0 items-center justify-center rounded hover:bg-surface-elevated focus-visible:outline-2 focus-visible:-outline-offset-2 focus-visible:outline-primary md:me-0',
          unlocked ? 'text-primary' : 'text-on-surface-variant',
        ]"
        @click="unlocked = !unlocked"
      >
        <AppIcon :name="unlocked ? 'unlock' : 'lock'" />
      </button>
      <AddMenu
        v-if="withAdd && tree.canEdit"
        compact
        :into="tree.selectedFolder"
        @add="add($event)"
      />
    </div>

    <!-- What else a search finds comes below the list, and scrolls with it. -->
    <div
      ref="scroller"
      class="md:min-h-0 md:flex-1 md:overflow-y-auto"
      data-testid="tree-scroller"
      @click.self="tree.selectFolder(null)"
    >
      <!-- Only once the tree is read: until then nobody knows that there are none. -->
      <p
        v-if="rows.length === 0 && tree.treeRead"
        class="px-space-md text-body-sm break-words text-on-surface-variant md:px-space-sm"
        data-testid="tree-empty"
      >
        {{ filtered ? t('search.noTitles', { query: search.text }) : t('tree.empty') }}
      </p>

      <ul
        v-else-if="rows.length > 0"
        ref="list"
        role="tree"
        aria-labelledby="pages-label"
        aria-multiselectable="false"
        class="px-space-xs"
        v-bind="longPress"
        @contextmenu="onContextmenu"
        @click.self="tree.selectFolder(null)"
        @dragend="clearDrag"
      >
        <template v-for="(row, index) in lines" :key="lineId(row)">
          <CompletedLine
            v-if="isCompletedRow(row)"
            :row="row"
            :guides="guides[index]!"
            :tabbable="row.completed === tabbableId"
            :handles="handles"
            :landed="landedIn(row.parentId)"
            @focusin="focusedId = row.completed"
            @keydown="onKeydown($event, row, index)"
            @dragover="noTarget"
            @toggle="tree.setExpanded(row.completed, !row.expanded)"
          />
          <TreeRow
            v-else
            :ref="
              (component) =>
                (rowRefs[row.page.id] = component as InstanceType<typeof TreeRow> | null)
            "
            :row="row"
            :guides="guides[index]!"
            :now="now"
            :words="words"
            :around="filtered !== null && !filtered.found.has(row.page.id)"
            :enters="search.enterOpens && row === firstFound"
            :selected="row.page.id === selectedId"
            :marked="row.page.id === (tree.selectedFolder?.id ?? selectedId)"
            :tabbable="row.page.id === tabbableId"
            :renaming="renamingId === row.page.id"
            :menu-open="menuOpenId === row.page.id"
            :menu-x="menuOpenId === row.page.id ? menuX : null"
            :can-edit="tree.canEditPage(row.page.id)"
            :can-move="canMovePage(row.page.id)"
            :can-share="tree.canEdit"
            :drop-zone="hint?.id === row.page.id ? hint.zone : null"
            :dragging="draggingId === row.page.id"
            :folding="settling.isFolding(row.page.id)"
            :landed="settling.landed.value.ids.has(row.page.id)"
            :lit="row.page.id === justLeft"
            :draggable="dragsRows && canMovePage(row.page.id)"
            :favorite="favorites.has(row.page.id)"
            :handles="handles"
            @handle-press="onHandlePress($event, row)"
            @focusin="focusedId = row.page.id"
            @keydown="onKeydown($event, row, index)"
            @dragstart="onDragStart($event, row)"
            @dragover="onDragOver($event, row)"
            @drop="onDrop($event, row)"
            @open="openRow(row)"
            @toggle="toggleRow(row)"
            @tick="onTick(row.page.id)"
            @update:menu-open="$event ? openMenu(row.page.id) : (menuOpenId = null)"
            @rename-commit="commitRename(row.page.id, $event)"
            @rename-cancel="cancelRename(row.page.id)"
            @menu-closed="onMenuClosed(row.page.id)"
            @menu-rename="startRename(row.page.id)"
            @menu-add="add($event, row.page.id)"
            @menu-icon="iconId = row.page.id"
            @menu-move="movingId = row.page.id"
            @menu-share="sharingId = row.page.id"
            @menu-favorite="favorites.toggle(row.page.id)"
            @menu-todo="tree.setTodo(row.page.id, { isTodo: !row.page.isTodo })"
            @menu-trash="askTrash(row.page.id)"
          />
          <!-- Why nothing appears below a folder that opens. It is no line of the tree: the folder's own name says it too. -->
          <li
            v-if="!isCompletedRow(row) && row.empty && row.expanded"
            role="none"
            aria-hidden="true"
            data-testid="folder-empty"
            class="relative flex min-h-8 items-center text-body-sm text-on-surface-variant italic"
            :class="indentClass(row.level + 1, handles)"
          >
            <TreeGuides :guides="[...guides[index]!, false]" to="title" :handles="handles" />
            <span class="ms-13 pointer-coarse:ms-18" data-testid="tree-title">{{
              t('tree.emptyFolder')
            }}</span>
          </li>
        </template>
      </ul>
      <slot name="found" />
    </div>

    <PageIconDialog :page="iconPage" @close="iconId = null" @closed="onDialogClosed" />
    <MovePageDialog
      :page-id="movingId"
      @close="movingId = null"
      @closed="onDialogClosed"
      @moved="onMoved"
    />
    <SharePageDialog :page-id="sharingId" @close="sharingId = null" @closed="onDialogClosed" />
    <TrashPageDialog
      :page-id="trashingId"
      @close="trashingId = null"
      @closed.prevent="onTrashQuestionClosed"
    />
  </div>
</template>
