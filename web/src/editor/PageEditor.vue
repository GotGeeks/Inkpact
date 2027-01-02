<script setup lang="ts">
import { EditorContent, useEditor } from '@tiptap/vue-3'
import type { Editor } from '@tiptap/core'
import type { EditorView } from '@tiptap/pm/view'
import { computed, nextTick, onBeforeUnmount, reactive, ref, watch, useTemplateRef } from 'vue'
import { useI18n } from 'vue-i18n'
import { useRouter } from 'vue-router'
import { ApiError } from '../api'
import type { OfflineDocument } from '../offline/offlineDocument'
import { useKeyboardInset } from '../composables/useKeyboardInset'
import { useBottomBar } from '../layout/pageBar'
import { useMediaQuery } from '../composables/useMediaQuery'
import { useActivity } from '../stores/activity'
import { useAuthStore } from '../stores/auth'
import { useNotificationsStore } from '../stores/notifications'
import { useSyncStore } from '../stores/sync'
import { useTreeStore } from '../stores/tree'
import { formatFileSize } from '../fileSize'
import { nameOf, type Person } from '../presence/people'
import { usePresence } from '../presence/usePresence'
import type { EditorSync, GuestEditorContext } from '../sharing/guestSync'
import { adoptAttachmentIds, uploadAttachment, uploadGuestAttachment } from './attachmentApi'
import { refreshBrokenLinks, type BrokenLinksOptions } from './brokenLinks'
import { pageIdOfLink } from './links'
import { editorClasses } from './editorClasses'
import { useContentOptions } from './contentOptions'
import { openPageMenu } from './blockCommands'
import { registerLinkShortcut } from './linkShortcutRegistry'
import { registerText } from './textFocusRegistry'
import { focusToolbar, isToolbarKey } from './toolbarKeys'
import { selectedRange } from './selectedRange'
import { linkableRange, type TextRange } from './linkRange'
import { placeAt, type Place } from './place'
import { closePageMenu, createPageMenuState } from './pageLinkExtension'
import { createExtensions } from './extensions'
import { applyFirstParagraph } from './firstParagraph'
import BlockHandle from './BlockHandle.vue'
import EditorToolbar from './EditorToolbar.vue'
import LinkMenu from './LinkMenu.vue'
import LinkPicker from './LinkPicker.vue'
import PageLinkMenu from './PageLinkMenu.vue'
import { sanitizePastedHtml } from './sanitize'
import SlashMenu from './SlashMenu.vue'
import { openLinkIn } from './linkOpening'
import { createSlashState } from './slashExtension'
import TableMenu from './TableMenu.vue'

const props = defineProps<{
  pageId: string
  readOnly: boolean
  document?: OfflineDocument | null
  /**
   * Someone who opened a share link (run 2.4): the page comes through the link's sync, files through the link's addresses,
   * and a link in the text opens only a page of the subtree. Fixed for the editor's life.
   */
  guest?: GuestEditorContext | null
}>()
/** Who else is on the page (run 2.7), for the avatars that the view around the editor shows. */
const emit = defineEmits<{ presence: [people: readonly Person[]] }>()

const { t, locale } = useI18n()
const guest = props.guest ?? null
const sync: EditorSync = guest ? guest.sync : useSyncStore()
const auth = useAuthStore()
const tree = useTreeStore()
const notifications = useNotificationsStore()
// Linking to a page needs the workspace tree, which a page reopened offline from local storage does not have. A tree read
// before the connection went keeps working: a link is only the page's id.
// A guest links to no page: the menu of pages would need the workspace's tree, which is not theirs.
const pagesAvailable = computed(() => !guest && !auth.offline)

// The sync client makes the document, so that it can keep it alive while changes are still on their way after the
// person left. The first paragraph is applied once, before the subscribe.
const handle = sync.open(props.pageId, {
  readOnly: props.readOnly,
  init: applyFirstParagraph,
  document: props.document ?? undefined,
})
watch(
  () => props.document,
  (document) => {
    if (!document || document.doc === handle.doc) return
    sync.open(props.pageId, {
      readOnly: props.readOnly,
      init: applyFirstParagraph,
      document,
    })
  },
)
const info = computed(() => sync.pages[props.pageId])

const presence = usePresence({
  awareness: handle.awareness,
  state: () => info.value?.state,
  userId: () => (guest ? null : (auth.user?.id ?? null)),
})
watch(presence.people, (people) => emit('presence', people), { immediate: true })
/** Someone's caret, with the name to show on it. */
function lookUpCaret(clientId: number) {
  const person = presence.personOf(clientId)
  return person && { name: nameOf(person, guest !== null, t), colour: person.colour }
}

// A page that has not been in step with the server yet may be empty only because its content has not arrived: typing
// then would land in the first paragraph. Once it has been in step, or its content was saved on this device after a complete
// Sync (B.6), typing is fine; a page never in step is not editable offline, as it would start from an empty document.
const everSynced = ref(info.value?.state === 'synced' || !!props.document?.metadata.ready)
watch(
  () => info.value?.state,
  (state) => {
    if (state === 'synced') everSynced.value = true
  },
)
/**
 * There is something to show: the content, or a page that is known to be empty. The page may be out of step with the server
 * and still have text, also text that is nowhere else: someone typed without a connection, left the page and came back.
 */
const contentHere = computed(
  () =>
    everSynced.value || info.value?.hasContent === true || props.document?.metadata.ready === true,
)
/**
 * The connection failed before the content came (a proxy that stops WebSockets, say): the editor is empty then, and the page
 * is not. It stays during the next tries, until the content is there. A guest's own view says it when the link cannot connect.
 */
const notLoaded = ref(false)
watch(
  [contentHere, () => sync.connection],
  ([here, connection]) => {
    if (here) notLoaded.value = false
    else if (connection === 'offline' && !guest) notLoaded.value = true
  },
  { immediate: true },
)
/** The limit on files is the owner's (run 2.9c): they can make room, and anyone else can only ask them to. */
function uploadErrorCode(error: unknown): string {
  const code = error instanceof ApiError ? error.code : 'unknown'
  return code === 'quota_reached' && !guest && tree.openRoles[props.pageId] === 'owner'
    ? 'quota_reached_own'
    : code
}
/** A page whose state is this large may be slow to open and to edit (run 1.16d): an imported note is where one comes from. */
const LARGE_PAGE_BYTES = 5 * 1024 * 1024
/** The size of the page as the server sent it the first time (the sync client counts it), so the document is not encoded again. */
const pageBytes = computed(() => info.value?.firstSyncBytes ?? 0)
/** The page came from a newer version of the app than this tab runs. */
const contentError = ref(false)

const editable = computed(() => {
  const page = info.value
  if (!page || props.readOnly || page.readOnly || contentError.value) return false
  // A guest's edits are never offline (there is no copy on the device to keep them in): only while the socket is open.
  if (guest && sync.connection !== 'open') return false
  if (
    page.state === 'missing' ||
    page.state === 'tooLarge' ||
    page.state === 'full' ||
    page.state === 'blocked'
  )
    return false
  return everSynced.value
})

const slashState = createSlashState()
const pageMenuState = createPageMenuState()

/** Whether the link picker is open, and whether the text it is about is a link already (it can then take it away). */
const picker = reactive({ open: false, hasLink: false })
/**
 * The text the picker is about, kept as Yjs relative positions: the picker can stay open a while, and a change from another
 * client meanwhile moves the text (it replaces the blocks it touched, so ProseMirror's own mapping would lose it).
 */
let pickerText: { from: Place; to: Place } | null = null

/** What the picker would be about now (`linkableRange`), or null when there is nothing to link or the page cannot be edited. */
function linkPickerRange(): TextRange | null {
  const current = editor.value
  if (!current || !editable.value) return null
  return linkableRange(current.state, selectedRange(current.view))
}

/**
 * Opens the picker for the selected text, or for the whole link when the caret or the selection is in one (to change it).
 * False when there is nothing to link.
 */
function openLinkPicker(): boolean {
  const current = editor.value
  const range = linkPickerRange()
  if (!current || !range) return false
  pickerText = { from: placeAt(current, range.from), to: placeAt(current, range.to) }
  picker.hasLink = current.state.doc.rangeHasMark(range.from, range.to, current.schema.marks.link!)
  picker.open = true
  return true
}

/** Where the picker's text is now; null when it was deleted meanwhile, or the page can no longer be edited. */
function pickerRange(): TextRange | null {
  const from = pickerText?.from.resolve()
  const to = pickerText?.to.resolve()
  if (from == null || to == null || from >= to || !editable.value) return null
  return { from, to }
}

/**
 * Back to the text: with what was selected selected again, or the caret after the link that was made. The focus goes back to
 * the editor also when the text is gone.
 */
function closePicker(caretAfter: boolean) {
  const range = pickerRange()
  picker.open = false
  pickerText = null
  const current = editor.value
  if (!current || current.isDestroyed) return
  const chain = current.chain().focus()
  // After a link that was made or changed, what is typed next is not part of it (see `insertPageLink`).
  if (range && caretAfter) chain.setTextSelection(range.to).unsetMark('link')
  else if (range) chain.setTextSelection(range)
  chain.run()
  // TipTap gives the focus back in the next frame, and that frame can be a late one, with the blur behind the dialog to clear.
  // A shortcut pressed right after the picker is for this text, so the focus comes back as soon as the picker is gone.
  void nextTick(() => {
    if (!current.isDestroyed) current.view.focus()
  })
}

/** Changes the link with `change`, on the picker's text where it is now; nothing when it is gone or the page became read-only. */
function changePickerText(change: (chain: ReturnType<Editor['chain']>) => void) {
  const current = editor.value
  const range = pickerRange()
  if (current && range) {
    const chain = current.chain().focus().setTextSelection(range)
    change(chain)
    chain.run()
  }
  closePicker(true)
}

const chooseLink = (href: string) => changePickerText((chain) => chain.setLink({ href }))
const removeLink = () => changePickerText((chain) => chain.unsetLink())

// A page that stops being editable while the picker is open (it went to the trash, the role changed) gets no link.
watch(editable, (can) => {
  if (!can && picker.open) closePicker(false)
})

/** The link button of the toolbar: the picker for selected text, otherwise `[[`, which opens the menu of pages. */
function toolbarLink() {
  const current = editor.value
  if (!current || !editable.value) return
  if (!openLinkPicker() && pagesAvailable.value) openPageMenu(current)
}

// Ctrl+K: the editor takes it, and not search, when there is text to link (the app asks before it opens search). The same
// question as the one the picker asks when it opens, so the two never disagree: if they did, neither would act on the key.
const stopLinkShortcut = registerLinkShortcut(
  () => !!editor.value?.view.hasFocus() && linkPickerRange() !== null,
)
const root = useTemplateRef<HTMLElement>('root')
/** Alt+F10: from the text to the buttons of the table or the link that the caret is in. */
function onKeydown(event: KeyboardEvent) {
  if (isToolbarKey(event) && root.value && focusToolbar(root.value)) event.preventDefault()
}

// F6: back from the list of pages to the caret.
const stopText = registerText({
  element: () => editor.value?.view.dom ?? null,
  focus: () => editor.value?.view.focus(),
})

// The drag handle: the extension moves this element next to the block under the mouse, and BlockHandle fills it. Only
// with a mouse; on a touch screen the toolbar and the slash menu do this.
const handleElement = document.createElement('div')
handleElement.className =
  'hidden opacity-20 transition-opacity hover:opacity-100 focus-within:opacity-100 pointer-fine:block'
let hoveredBlock = -1

// The toolbar is the phone's way to undo, redo and insert blocks: on a touch screen or a narrow window, while the
// editor (or the toolbar itself, reached with the keyboard) has the focus.
const TOOLBAR_HEIGHT = 56
const touch = useMediaQuery('(pointer: coarse)')
const wide = useMediaQuery('(min-width: 48rem)', true)
const toolbarWanted = computed(() => (touch.value || !wide.value) && editable.value)
const focusWithin = ref(false)
const showToolbar = computed(() => toolbarWanted.value && focusWithin.value)
const bottomBar = useBottomBar()
const covered = useKeyboardInset(showToolbar, 'editor', bottomBar)
const aboveKeyboard = computed(() => covered.value > bottomBar())
/** The room below the text for the toolbar. The page has room for the app's bar itself, so only a keyboard counts. */
const roomBelow = computed(() => {
  if (!showToolbar.value) return ''
  return aboveKeyboard.value ? 'pb-[calc(3.5rem+var(--keyboard-inset,0px))]' : 'pb-14'
})
/** The buttons slide with the app's bar. Above a keyboard they follow it at once. */
const slides = computed(() =>
  aboveKeyboard.value ? '' : 'motion-safe:transition-[bottom] motion-safe:duration-200',
)

/**
 * Focus moves from the editor to the toolbar through a moment where neither has it, so a loss is only believed once
 * the focus has settled; otherwise the toolbar would go away under the finger that reaches for it.
 */
function refreshFocus() {
  // A blur that came just before the person left the page is looked at after the editor is gone: nothing to ask then.
  if (editor.value?.isDestroyed) return
  const active = document.activeElement
  focusWithin.value =
    !!active &&
    (editor.value?.view.dom.contains(active) === true ||
      active.closest('[data-editor-chrome]') !== null)
}
function focusChanged() {
  setTimeout(refreshFocus, 0)
}

// Alt+Arrow moves a block with no sign on the screen that a screen reader could follow, so it is said.
const announcement = ref('')
async function announceMove(direction: -1 | 1) {
  announcement.value = ''
  await nextTick()
  announcement.value = direction < 0 ? t('editor.movedUp') : t('editor.movedDown')
}

/** What the toolbar takes of the part of the screen that is in sight, with the app's bar below it while there is no keyboard. */
function toolbarRoom(): number {
  if (!showToolbar.value) return 0
  const screen = window.visualViewport
  const inSight = screen ? screen.offsetTop + screen.height : window.innerHeight
  const below =
    covered.value > 0 ? inSight - (document.documentElement.clientHeight - covered.value) : 0
  return TOOLBAR_HEIGHT + Math.max(0, below)
}

/**
 * Keeps the caret above the toolbar, and so above the keyboard, when ProseMirror scrolls it into view. The browser does
 * not know about the toolbar, and ProseMirror's own margin did not move the page's scroller. Returns false when
 * nothing needs to be done, which leaves it to ProseMirror.
 */
function keepCaretAboveToolbar(view: EditorView): boolean {
  if (!showToolbar.value) return false
  const caret = view.coordsAtPos(view.state.selection.head)
  const screen = window.visualViewport
  const limit = (screen ? screen.offsetTop + screen.height : window.innerHeight) - toolbarRoom() - 8
  const hidden = caret.bottom - limit
  if (hidden <= 0) return false
  let scroller: HTMLElement | null = view.dom.parentElement
  while (scroller && !/(auto|scroll)/.test(getComputedStyle(scroller).overflowY)) {
    scroller = scroller.parentElement
  }
  if (!scroller) return false
  scroller.scrollTop += hidden
  return true
}

/** Files on their way to the server; they go into the page once they are there. */
const uploading = ref(0)
useActivity(() => uploading.value > 0)
const router = useRouter()
const openAnyLink = openLinkIn(router)
/** A guest's link to a page opens it in the guest view when it is in the subtree; any other page is not theirs. */
const openLink = guest
  ? (href: string, newTab: boolean) => {
      const pageId = pageIdOfLink(href)
      if (!pageId) openAnyLink(href, newTab)
      else if (guest.pageIds.includes(pageId)) guest.openPage(pageId, newTab)
      // A page made in the subtree since it was read may be there after all.
      else
        void guest.lookFor?.(pageId).then(() => {
          if (guest.pageIds.includes(pageId)) guest.openPage(pageId, newTab)
        })
    }
  : openAnyLink

// The labels, the files and the links to pages that are gone: the same as in a version's preview (the history).
const content = useContentOptions()
/** For a guest, a link to a page outside the subtree is marked as not available, whatever the page is. */
const brokenLinks: BrokenLinksOptions = guest
  ? {
      ...content.brokenLinks,
      stateOf: (pageId) => {
        if (guest.pageIds.includes(pageId)) return 'live'
        // Looked for once; when the subtree has it after all, the links are looked at again (below).
        void guest.lookFor?.(pageId)
        return 'unavailable'
      },
      iconOf: (pageId) => guest.iconOf?.(pageId),
    }
  : content.brokenLinks

function attributes() {
  return {
    role: 'textbox',
    'aria-multiline': 'true',
    'aria-label': t('editor.label'),
    class: editorClasses,
  }
}

const editor = useEditor({
  extensions: createExtensions({
    doc: handle.doc,
    presence: { awareness: handle.awareness, look: lookUpCaret },
    placeholder: t('editor.placeholder'),
    checkboxLabel: content.checkboxLabel,
    slash: {
      state: slashState,
      translate: (key) => t(key),
      available: (command) => pagesAvailable.value || command.id !== 'pageLink',
    },
    pageLinks: {
      state: pageMenuState,
      pages: () => tree.pages,
      currentPageId: () => props.pageId,
      untitled: () => t('tree.untitled'),
      available: () => pagesAvailable.value,
    },
    linkShortcut: { open: openLinkPicker },
    // A page with something in it that this schema does not know (made by a newer version of the app, with a block this
    // tab has never heard of) cannot be shown. y-tiptap keeps it and stops writing the editor's changes to the page, so
    // nothing is deleted. TipTap's own `contentError` covers the other way in: a change from another client that makes
    // the document invalid.
    onInvalidContent: () => (contentError.value = true),
    openLink,
    brokenLinks,
    onBlockMoved: announceMove,
    dragHandle: {
      element: handleElement, // Leaving the block for the handle reports no block; the handle still belongs to the one it was next to.
      onHover: (pos) => {
        if (pos >= 0) hoveredBlock = pos
      },
    },
    files: guest ? { ...content.files, base: `${guest.base}/attachments` } : content.files,
    upload: {
      upload: (file) =>
        sync.connection !== 'open'
          ? Promise.reject(new ApiError(0, 'offline_upload'))
          : guest
            ? uploadGuestAttachment(guest.base, props.pageId, file)
            : uploadAttachment(props.pageId, file),
      onError: (error) =>
        notifications.post({
          type: 'error',
          code: uploadErrorCode(error),
        }),
      onBusyChange: (count) => (uploading.value = count),
    },
    // Files that come from other pages get a row of their own here (run 2.3); asked only while the server can answer. Not
    // for a guest: every page of the subtree is theirs to read, so a file pasted from one to another still shows.
    adopt: guest
      ? undefined
      : {
          adopt: (ids) =>
            sync.connection === 'open'
              ? adoptAttachmentIds(props.pageId, ids)
              : Promise.reject(new ApiError(0, 'offline_upload')),
          onNoRoom: () => notifications.post({ type: 'error', code: 'paste_no_room' }),
        },
  }),
  editable: editable.value,
  // TipTap would add its stylesheet as a <style> element, which the strict policy blocks (see style.css).
  injectCSS: false,
  // A tab that runs an older bundle drops nodes it does not know, and its next edit would delete them from the page for
  // everybody. With the check it stops syncing this page instead.
  enableContentCheck: true,
  onContentError: ({ disableCollaboration }) => {
    disableCollaboration()
    contentError.value = true
  },
  onFocus: refreshFocus,
  onBlur: focusChanged,
  editorProps: {
    attributes: attributes(),
    transformPastedHTML: sanitizePastedHtml,
    handleScrollToSelection: keepCaretAboveToolbar,
  },
})

const inTable = computed(
  () => editable.value && focusWithin.value && editor.value?.isActive('table') === true,
)

const inLink = computed(
  () => editable.value && focusWithin.value && editor.value?.isActive('link') === true,
)

/**
 * A request for the focus (Enter in the title) that came before the page could be typed into: a page that is still being
 * read from the server is not editable, and the request would be dropped, with the person's next keystrokes going nowhere.
 * It is kept for a moment and carried out the moment the editor can be typed into. Anything the person does meanwhile (a
 * key, a click or a tap anywhere) means they went on without the editor, and the request is dropped: the focus is never
 * taken from where they are typing. After a few seconds it is dropped too.
 */
const FOCUS_REQUEST_LIFETIME_MS = 5000
let focusRequestedAt = 0

function dropFocusRequest() {
  focusRequestedAt = 0
  document.removeEventListener('keydown', dropFocusRequest, true)
  document.removeEventListener('pointerdown', dropFocusRequest, true)
}

function focusAtStart() {
  dropFocusRequest()
  if (editable.value) {
    editor.value?.commands.focus('start')
    return
  }
  focusRequestedAt = Date.now()
  // Added while the key that asked (Enter) is being handled, so that key itself does not drop it.
  document.addEventListener('keydown', dropFocusRequest, true)
  document.addEventListener('pointerdown', dropFocusRequest, true)
}

watch(
  [editor, editable],
  ([current, can]) => {
    current?.setEditable(can, false)
    handleElement.toggleAttribute('hidden', !can)
    if (can && focusRequestedAt > 0) {
      const fresh = Date.now() - focusRequestedAt < FOCUS_REQUEST_LIFETIME_MS
      dropFocusRequest()
      if (fresh) current?.commands.focus('start')
    }
  },
  { immediate: true },
)
watch(locale, () => editor.value?.setOptions({ editorProps: { attributes: attributes() } }))
watch(pagesAvailable, (available) => {
  if (!available) {
    if (pageMenuState.open && editor.value) closePageMenu(editor.value)
    slashState.items = slashState.items.filter((command) => command.id !== 'pageLink')
  }
})

content.keepLinksCurrent(editor)
if (guest)
  watch(
    () => guest.pageIds,
    () => {
      if (editor.value && !editor.value.isDestroyed) refreshBrokenLinks(editor.value.view)
    },
  )

// A person who can edit the page, with the page up to date and the server there: once per opening, every file in the page
// is given an id of the page's own. It repairs a paste that was made offline or on another device, and the pages pasted
// into before sharing existed. A viewer's page is not editable, so nothing is asked of the server (it would refuse).
let repaired = false
watch(
  [editor, editable, () => info.value?.state, () => sync.connection],
  async ([current, can, state, connection]) => {
    if (guest || repaired || !current || !can || state !== 'synced' || connection !== 'open') return
    repaired = true
    // The editor shows what the sync brought in a moment after the state says so.
    await nextTick()
    // A refusal or a dropped connection leaves the repair to be tried again when the connection comes back.
    if (!current.isDestroyed && !(await current.storage.attachmentAdopt.adoptAll()))
      repaired = false
  },
  { immediate: true },
)

onBeforeUnmount(() => {
  stopLinkShortcut()
  stopText()
  dropFocusRequest()
  editor.value?.destroy()
  emit('presence', [])
  sync.close(props.pageId)
})

/**
 * Copies the whole page as if the person had selected it, with its formatting; it stays selected. False when the browser
 * does not let the app copy: then the person can. Not through `navigator.clipboard`, which is not there over plain http.
 */
function copyAll(): boolean {
  const current = editor.value
  if (!current) return false
  current.commands.selectAll()
  window.getSelection()?.selectAllChildren(current.view.dom)
  try {
    return document.execCommand('copy')
  } catch {
    return false
  }
}

defineExpose({ focus: focusAtStart, copyAll })
</script>

<template>
  <div ref="root" class="flex flex-col gap-space-md" :class="roomBelow">
    <p
      v-if="contentError"
      role="alert"
      class="rounded border border-error p-space-md text-body-sm text-error"
    >
      {{ t('editor.newerVersion') }}
    </p>
    <p
      v-if="pageBytes > LARGE_PAGE_BYTES"
      role="status"
      data-testid="large-page"
      class="rounded border border-border-subtle bg-surface-subtle p-space-md text-body-sm text-on-surface-variant"
    >
      {{ t('editor.largePage', { size: formatFileSize(pageBytes, locale) }) }}
    </p>
    <p
      v-if="notLoaded"
      role="alert"
      data-testid="page-not-loaded"
      class="rounded border border-error p-space-md text-body-sm text-error"
    >
      {{ t('editor.notLoaded') }}
    </p>
    <EditorContent v-show="!notLoaded" :editor="editor" data-testid="editor" @keydown="onKeydown" />
    <BlockHandle
      v-if="editor"
      :editor="editor"
      :element="handleElement"
      :hovered="() => hoveredBlock"
    />
    <p aria-live="polite" aria-atomic="true" class="sr-only" data-testid="editor-announcer">
      {{ announcement }}
    </p>
    <p
      v-if="uploading > 0"
      role="status"
      data-testid="attachment-uploading"
      class="text-body-sm text-on-surface-variant"
    >
      {{ t('editor.attachment.uploading', { count: uploading }, uploading) }}
    </p>
    <SlashMenu :state="slashState" :reserve-bottom="toolbarRoom()" />
    <PageLinkMenu :state="pageMenuState" :reserve-bottom="toolbarRoom()" />
    <LinkPicker
      :open="picker.open"
      :page-id="pageId"
      :has-link="picker.hasLink"
      :pages-available="pagesAvailable"
      @choose="chooseLink"
      @remove="removeLink"
      @cancel="closePicker(false)"
    />
    <LinkMenu
      v-if="editor && inLink"
      :editor="editor"
      :open="openLink"
      @change="openLinkPicker"
      @focusin="refreshFocus"
      @focusout="focusChanged"
    />
    <TableMenu
      v-if="editor && inTable"
      :editor="editor"
      :compact="showToolbar"
      :class="showToolbar ? slides : ''"
      @focusin="refreshFocus"
      @focusout="focusChanged"
    />
    <EditorToolbar
      v-if="editor && showToolbar"
      :editor="editor"
      :class="slides"
      @link="toolbarLink"
      @focusin="refreshFocus"
      @focusout="focusChanged"
    />
  </div>
</template>
