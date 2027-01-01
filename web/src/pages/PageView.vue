<script setup lang="ts">
import {
  computed,
  defineAsyncComponent,
  h,
  nextTick,
  onBeforeUnmount,
  ref,
  shallowRef,
  useTemplateRef,
  watch,
} from 'vue'
import { useI18n } from 'vue-i18n'
import { RouterLink, useRoute, useRouter } from 'vue-router'
import { ApiError } from '../api'
import AppButton from '../components/AppButton.vue'
import AppIcon from '../components/AppIcon.vue'
import DetailButton from '../components/DetailButton.vue'
import PageIcon from '../components/PageIcon.vue'
import { useOnline } from '../composables/useOnline'
import { loginRoute } from '../router'
import type { OfflineDocument } from '../offline/offlineDocument'
import type { CachedPage } from '../offline/types'
import { useAuthStore } from '../stores/auth'
import { useCurrentPageStore } from '../stores/currentPage'
import { useOfflineStore } from '../stores/offline'
import { useRecentStore } from '../stores/recent'
import { useSyncStore } from '../stores/sync'
import { useTreeStore } from '../stores/tree'
import type { Person } from '../presence/people'
import PagePresence from '../presence/PagePresence.vue'
import SyncStatus from '../sync/SyncStatus.vue'
import { useHistoryPanel } from '../history/useHistoryPanel'
import type { RestoreAnswer } from '../history/types'
import { useNotificationsStore } from '../stores/notifications'
import BacklinksPanel from './BacklinksPanel.vue'
import DeletedPage from './DeletedPage.vue'
import FavoriteButton from './FavoriteButton.vue'
import PageTags from './PageTags.vue'
import RefusedChangeNotice from './RefusedChangeNotice.vue'
import { shownPageIsCurrent } from './pageFreshness'
import TitleField from './TitleField.vue'
import LeaveShareDialog from '../layout/LeaveShareDialog.vue'
import { usePageBar } from '../layout/pageBar'
import SharePageDialog from '../sharing/SharePageDialog.vue'
import PageTodo from '../todos/PageTodo.vue'
import PageIconDialog from '../tree/PageIconDialog.vue'
import TodoButton from '../todos/TodoButton.vue'
import TodoCheckbox from '../todos/TodoCheckbox.vue'
import { withTodoFieldsOf } from '../todos/todo'
import { useSharedStore } from '../stores/shared'
import { isFolder, mayEdit } from '../tree/treeModel'
import type { PageChange, PageDetail, SharedPage } from '../tree/types'

type PageEditorComponent = typeof import('../editor/PageEditor.vue').default

// The title and the pill show at once; the editor (TipTap and the rest, the larger part of the page's chunk) follows.
// The placeholder has the editor's minimum height, so nothing jumps when it arrives.
const PageEditor = defineAsyncComponent({
  loader: () => import('../editor/PageEditor.vue'),
  loadingComponent: { render: () => h('div', { class: 'min-h-48', 'aria-busy': 'true' }) },
  delay: 0,
})

const { t } = useI18n()
const route = useRoute()
const router = useRouter()
const tree = useTreeStore()
const sync = useSyncStore()
const auth = useAuthStore()
const offline = useOfflineStore()
const recent = useRecentStore()
const current = useCurrentPageStore()
const notifications = useNotificationsStore()
// On a narrow screen the page's buttons are in the bar at the top, which the shell has.
const pageBar = usePageBar()
const titleField = useTemplateRef<InstanceType<typeof TitleField>>('titleField')

const pageId = computed(() => String(route.params.pageId))
const detail = ref<PageDetail | null>(null)
const cached = shallowRef<CachedPage | null>(null)
const document = shallowRef<OfflineDocument | null>(null)
const browserOnline = useOnline()
const editorReady = ref(false)
const storageFailed = ref(false)
const offlineMissing = ref(false)
const retryFailed = ref(false)
const loadFailed = ref(false)
const missing = ref(false)
// As in the shell: offline for real, not a socket that is reconnecting, so the title and tags do not come and go with it.
const localOnly = computed(() => auth.offline || !browserOnline.value)
/**
 * The page's to-do fields (run 2.5), from the tree, which every change to them updates at once (the list of pages, the
 * overview); from the page's own read when the tree does not have it.
 */
const todoPage = computed(() =>
  detail.value ? (tree.byId.get(detail.value.page.id) ?? detail.value.page) : null,
)
/** A change to the to-do fields of a page the tree does not hold: the page's own read takes the answer. */
function todoChanged(change: PageChange) {
  const shown = detail.value
  if (!shown || shown.page.id !== change.page.id || tree.byId.has(shown.page.id)) return
  detail.value = { ...shown, page: withTodoFieldsOf(shown.page, change.page) }
}
/** The page's icon (issue 54) was changed: as for the to-do fields, the page's own read takes it when the tree does not hold the page. */
function iconChanged(change: PageChange) {
  const shown = detail.value
  if (!shown || shown.page.id !== change.page.id || tree.byId.has(shown.page.id)) return
  const { icon, version } = change.page
  detail.value = { ...shown, page: { ...shown.page, icon, version } }
}
const canReachApi = computed(() => browserOnline.value && !auth.offline)
const retryCount = ref(0)
/**
 * The page was deleted for good (run 2.9b). The server says the same of a page that is not the person's to see, so it is
 * worked out here: a page this device had, in a workspace the person is still a member of, can only be gone. Someone who
 * had it through a share is told that it is not there, as before.
 */
const gone = shallowRef<{ pageId: string; title: string; unsaved: boolean } | null>(null)
/** The document of a page that is gone, when it holds something that did not reach the server. */
const goneDocument = shallowRef<OfflineDocument | null>(null)
/** While that is worked out, the page that is open stays as it is (nobody can type in it), rather than two messages in a row. */
const checkingGone = ref(false)
/** A refused change is being discarded (run B.10): no load starts meanwhile. */
const discarding = ref(false)
let loadGeneration = 0
let loadedId = ''
// Nothing to show yet: a placeholder, but only once the wait is long enough to notice, so a quick load does not flash.
const slow = ref(false)
let slowTimer: ReturnType<typeof setTimeout> | undefined
function startSlowTimer(mine: number) {
  clearTimeout(slowTimer)
  slow.value = false
  slowTimer = setTimeout(() => {
    if (mine === loadGeneration) slow.value = true
  }, 150)
}

function discardIfUnused(session: OfflineDocument, id: string) {
  if (id === pageId.value || sync.ownsDocument(session)) return
  offline.release(session)
  session.doc.destroy()
}

async function openCached(id: string, userId: string | null, mine: number) {
  if (!userId) {
    if (mine === loadGeneration) offlineMissing.value = true
    return
  }
  try {
    const repository = await offline.repository()
    const saved = await repository.findPage(userId, id)
    if (mine !== loadGeneration) return
    if (!saved?.ready) {
      offlineMissing.value = true
      return
    }
    const session = await offline.prepare(saved, false)
    if (mine !== loadGeneration) {
      discardIfUnused(session, id)
      return
    }
    cached.value = saved
    document.value = session
    editorReady.value = true
    loadedId = id
  } catch (error) {
    if (mine !== loadGeneration) return
    console.error('The offline page could not be opened', error)
    storageFailed.value = true
  }
}

async function prepareOnline(found: PageDetail, userId: string, mine: number) {
  const id = found.page.id
  try {
    const repository = await offline.repository()
    const previous = await repository.findPage(userId, id)
    const metadata: CachedPage = {
      userId,
      workspaceId: found.workspaceId,
      pageId: id,
      title: found.page.title,
      inTrash: found.inTrash,
      ownTrash: found.page.deletedAt !== undefined,
      // The person's role on this page, from the server: it counts shares, which the workspace role does not (run 2.3).
      canEdit: mayEdit(found.role),
      ready: previous?.workspaceId === found.workspaceId && previous.ready,
      lastOpened: Date.now(),
    }
    const session = await offline.prepare(metadata, true)
    if (mine !== loadGeneration) {
      discardIfUnused(session, id)
      return
    }
    session.refreshMetadata({ ...metadata, canEdit: session.metadata.canEdit })
    document.value = session
  } catch (error) {
    if (mine !== loadGeneration) return
    console.error('The page could not be saved for offline use', error)
    storageFailed.value = true
  }
  if (mine !== loadGeneration) return
  detail.value = found
  cached.value = null
  editorReady.value = true
  loadedId = id
}

/**
 * The address is a folder's (run 2.10c), or the page that was open has become one: the list shows it, and the start page is
 * beside it. A folder in the trash is in the list of the trash.
 */
async function leaveForFolder(id: string, inTrash: boolean) {
  loadGeneration++
  // The editor first: it holds the document that the store may have to keep edits from.
  editorReady.value = false
  detail.value = null
  cached.value = null
  document.value = null
  loadedId = ''
  await nextTick()
  void sync.keepEditsOfFolder(id)
  if (id !== pageId.value) return
  await router.replace({ name: inTrash ? 'trash' : 'home' })
  if (!inTrash) tree.showFolder(id)
}

// Read again when the page changes and when anything in the tree does, so a rename or a trash shows here at once.
watch(
  [pageId, () => tree.treeVersion, localOnly, canReachApi, retryCount],
  async ([id, version, isLocal, hasApi, retry], previous) => {
    // A change somewhere else in the tree (another page renamed, a new page) says nothing about this page: the tree
    // has it at the version on the screen, so it is not fetched again.
    if (isFolder(tree.byId.get(id))) {
      await leaveForFolder(id, false)
      return
    }
    const onlyTheTreeChanged =
      previous !== undefined &&
      version !== previous[1] &&
      id === previous[0] &&
      isLocal === previous[2] &&
      hasApi === previous[3] &&
      retry === previous[4]
    if (
      onlyTheTreeChanged &&
      loadedId === id &&
      editorReady.value &&
      shownPageIsCurrent(detail.value, tree.byId.get(id))
    ) {
      return
    }
    // Opened again once the discard is done (it bumps retryCount).
    if (discarding.value) return
    // Gone for good: its id is never used again, so there is nothing to read.
    if (gone.value?.pageId === id) return
    const mine = ++loadGeneration
    if (loadedId !== id) {
      startSlowTimer(mine)
      detail.value = null
      cached.value = null
      document.value = null
      editorReady.value = false
    }
    missing.value = false
    offlineMissing.value = false
    loadFailed.value = false
    if (!hasApi && isLocal && loadedId === id && editorReady.value) return
    const userId = auth.user?.id ?? auth.offlineUserId
    if (!hasApi) {
      await openCached(id, userId, mine)
      return
    }
    let found: PageDetail | null
    try {
      found = await tree.fetchPage(id)
    } catch (error) {
      if (mine !== loadGeneration) return
      if (error instanceof ApiError && error.code === 'network_error') {
        await openCached(id, userId, mine)
      } else if (error instanceof ApiError && (error.status === 403 || error.status === 404)) {
        missing.value = true
      } else {
        console.error('The page could not be loaded', error)
        loadFailed.value = true
      }
      return
    }
    if (mine !== loadGeneration) return
    // A link to a page of another workspace the person is in opens that workspace (run 2.1), so the role is known. Only
    // for a page that is opening: one that is open stays put when the person switches. When the switch changes the tree
    // version this watches, a newer run has started and this one stops.
    if (found && loadedId !== id && found.workspaceId !== tree.workspace?.id)
      await tree.select(found.workspaceId)
    if (mine !== loadGeneration) return
    if (found && isFolder(found.page)) {
      await leaveForFolder(id, found.inTrash)
      return
    }
    missing.value = found === null
    if (!found || !userId) return
    storageFailed.value = false
    await prepareOnline(found, userId, mine)
    if (mine !== loadGeneration) return
    if (found && current.consumeTitleFocus(id)) {
      await nextTick()
      titleField.value?.focus()
    }
  },
  { immediate: true },
)

// Once when a page opens, not when its tree or tags are read again. A failure is ignored.
watch(
  () => (localOnly.value ? null : detail.value?.page.id),
  (id) => {
    if (id) void recent.visit(id)
  },
  { immediate: true },
)

// The editor opens the page's content over the tab's one socket; the view only reads what the socket says about it.
const syncState = computed(() => sync.pages[pageId.value]?.state)
// Remembered: showing the not-found message unmounts the editor, which leaves the page and clears its state, and the
// editor would come back to ask again.
const missingOnSocket = ref(false)
watch(pageId, () => (missingOnSocket.value = false))
watch(syncState, (state) => {
  if (state === 'missing') missingOnSocket.value = true
  else if (state === 'synced') {
    missingOnSocket.value = false
    // The saved copy was opened because the server did not answer, and now it does: read the page itself, which says
    // whether it can be edited.
    if (cached.value && !detail.value && canReachApi.value) retryCount.value++
  }
})
const notFound = computed(() => missing.value || missingOnSocket.value)

/** How long after a failed try it is worked out again, while the page says that it is not found. */
const GONE_RETRY_MS = 3000
let goneRetry: ReturnType<typeof setTimeout> | undefined
watch(pageId, () => {
  clearTimeout(goneRetry)
  gone.value = null
  goneDocument.value = null
  checkingGone.value = false
  storageFailed.value = false
})
watch(notFound, (isNotFound) => isNotFound && void checkGone(pageId.value), { immediate: true })
onBeforeUnmount(() => clearTimeout(goneRetry))

async function checkGone(id: string) {
  clearTimeout(goneRetry)
  if (gone.value || checkingGone.value) return
  checkingGone.value = true
  try {
    await findOutWhetherDeleted(id)
  } catch (error) {
    if (id !== pageId.value) return
    // The connection that is just back can fail once more, and what was typed must not stay out of sight for that.
    if (error instanceof ApiError && error.code === 'network_error')
      goneRetry = setTimeout(() => {
        if (notFound.value) void checkGone(id)
      }, GONE_RETRY_MS)
    else console.error('Whether the page was deleted could not be worked out', error)
  } finally {
    if (id === pageId.value) checkingGone.value = false
  }
}

async function findOutWhetherDeleted(id: string) {
  const userId = auth.user?.id ?? auth.offlineUserId
  if (!userId) return
  const open = detail.value?.page.id === id ? detail.value : null
  let known =
    open !== null
      ? { workspaceId: open.workspaceId, title: open.page.title }
      : cached.value?.pageId === id
        ? cached.value
        : null
  let saved: CachedPage | null = null
  if (!known) {
    // Not open here, but opened before: with changes of then that never reached the server, perhaps.
    saved = await (await offline.repository()).findPage(userId, id)
    known = saved
  }
  if (!known || id !== pageId.value) return
  const { workspaceId, title } = known
  // The page itself is asked for again: the socket says the same when only the access to it changed for a moment.
  const [there] = await Promise.all([tree.fetchPage(id), tree.refreshWorkspaces()])
  if (id !== pageId.value) return
  if (there && isFolder(there.page)) {
    await leaveForFolder(id, there.inTrash)
    return
  }
  if (there) return
  if (!tree.workspaces.some((item) => item.id === workspaceId && !item.shared)) return

  let session = document.value?.metadata.pageId === id ? document.value : null
  // The document knows of changes from an earlier visit also before the editor has given it to the sync store.
  let unsaved = sync.pages[id]?.unsent === true || session?.unconfirmed === true
  if (saved?.ready) {
    try {
      session = await offline.prepare(saved, false)
    } catch (error) {
      if (id !== pageId.value) return
      // Not "not found": the changes can be there, and the person can make room and try again.
      console.error('What this device has of a deleted page could not be opened', error)
      storageFailed.value = true
      return
    }
    if (id !== pageId.value) {
      discardIfUnused(session, id)
      return
    }
    unsaved ||= session.unconfirmed
    if (!unsaved && !sync.ownsDocument(session)) {
      offline.release(session)
      session.doc.destroy()
    }
  }
  goneDocument.value = unsaved ? session : null
  gone.value = { pageId: id, title, unsaved }
  // The tree of this tab can still have it, when it went to the trash and out of it since it was read.
  void tree.refresh()
}

/** What this device had of a deleted page is being removed. */
const removingGone = ref(false)
/** The person has what they need of it, or needs nothing: what this device had of the page goes too. */
async function forgetGone() {
  const page = gone.value
  if (!page) return
  // The sync store has the document once the editor is there, and lets go of it below. Before that it is only here.
  const session = goneDocument.value
  const onlyHere = session !== null && !sync.ownsDocument(session)
  // The editor first: it holds the document.
  gone.value = { ...page, unsaved: false }
  goneDocument.value = null
  document.value = null
  removingGone.value = true
  await nextTick()
  try {
    await sync.discardUnsaved(page.pageId)
    if (onlyHere) {
      await offline.discard(session)
      session.doc.destroy()
    }
  } catch (error) {
    console.error('What was left of a deleted page could not be removed', error)
    notifications.post({ type: 'error', code: 'discard_failed' })
  } finally {
    removingGone.value = false
  }
}

// What is on the screen, for the tab's title and the announcement: the page as fetched, in the trash or not.
watch(
  [pageId, detail, cached, notFound, checkingGone, gone],
  ([id, found, saved, isNotFound, isChecking, isGone]) => {
    if (isGone) current.show(id, '', true, false, true)
    else if (isNotFound && isChecking) return
    else if (isNotFound) current.show(id, '', true)
    else if (found && found.page.id === id) current.show(id, found.page.title, false, found.inTrash)
    else if (saved && saved.pageId === id) current.show(id, saved.title, false, saved.inTrash)
  },
  { immediate: true },
)
onBeforeUnmount(() => {
  clearTimeout(slowTimer)
  current.clear()
})

const ownTrash = computed(() => detail.value?.page.deletedAt !== undefined)
const shownId = computed(() => detail.value?.page.id ?? cached.value?.pageId)
const shownTitle = computed(() => detail.value?.page.title ?? cached.value?.title ?? '')
const shownInTrash = computed(() => detail.value?.inTrash ?? cached.value?.inTrash ?? false)
/**
 * Whether this page can be changed: the person's role on it (run 2.3), not their role in the workspace. The server's answer
 * when the page was opened, and what it says since when access changed while the page was open (the sync store reads it
 * again then). Offline, what the device kept with the page.
 */
const canEdit = computed(() => {
  if (auth.offline) return cached.value?.canEdit ?? false
  const found = detail.value
  return mayEdit((found && tree.openRoles[found.page.id]) || found?.role)
})
// The share this page was given by, when it is the page itself that was shared with the person: "Leave" is there.
const shared = useSharedStore()
const sharedRoot = computed(() => (detail.value ? shared.forPage(detail.value.page.id) : undefined))
const leaving = ref<SharedPage | null>(null)
// Sharing is for the members of the workspace who are editor or owner (run 2.3), whatever a share gives them on this page.
const sharing = ref(false)
watch(shownId, () => (sharing.value = false))
// The icon's dialog, from the icon before the title, or from "Add icon" below it.
const choosingIcon = ref(false)
watch(shownId, () => (choosingIcon.value = false))
const iconButton = useTemplateRef<HTMLButtonElement>('iconButton')
const addIconButton = useTemplateRef<InstanceType<typeof DetailButton>>('addIconButton')
const focusIcon = () => (iconButton.value ?? addIconButton.value)?.focus()
/** An icon takes the place of "Add icon", and the other way round, and the button that had the focus is gone with that. */
async function iconSet(change: PageChange) {
  iconChanged(change)
  await nextTick()
  const { activeElement, body } = window.document
  if (!activeElement || activeElement === body) focusIcon()
}
const maySetIcon = computed(
  () => !localOnly.value && canEdit.value && detail.value !== null && !detail.value.inTrash,
)
/** The title and the details under it can be read, not changed: offline, without the role for it, or in the trash. */
const detailsReadOnly = computed(
  () => localOnly.value || !canEdit.value || detail.value?.inTrash === true,
)
const maySharePage = computed(
  () =>
    !!detail.value &&
    !detail.value.inTrash &&
    tree.canEdit &&
    detail.value.workspaceId === tree.workspace?.id,
)
async function leftShare() {
  await router.push({ name: 'home' })
  await tree.refreshWorkspaces().catch(() => undefined)
}
const localStatus = computed(() => (shownId.value ? sync.localStatus(shownId.value) : null))
/** Whether what a deleted page still holds is saved on this device: then a reload does not lose it. */
const goneIsKept = computed(() => {
  const status =
    gone.value &&
    (sync.localStatus(gone.value.pageId) ??
      // Before the editor is there, the sync store does not know the document.
      (goneDocument.value && offline.statusFor(goneDocument.value.metadata)))
  return !!status && !status.pending && !status.error
})
const saveError = computed(() => storageFailed.value || !!localStatus.value?.error)
function retryStorage() {
  if (document.value) offline.retry(document.value.metadata)
  else retryCount.value++
}
async function retryUnavailable() {
  try {
    await auth.load()
    if (!auth.user) {
      await router.replace(loginRoute(route.fullPath))
      return
    }
    if (!tree.loaded) await tree.init()
    retryCount.value++
  } catch (error) {
    if (!(error instanceof ApiError) || error.code !== 'network_error')
      console.error('The unavailable page could not be retried', error)
    retryFailed.value = true
  }
}
const editor = useTemplateRef<InstanceType<PageEditorComponent>>('editor')
/** Who else has this page open (run 2.7), as the editor hears it; nobody once the editor is gone. */
const alsoHere = shallowRef<readonly Person[]>([])

// The history panel (run B.5b): its code is fetched when it is first asked for, and it is open for the page it was opened
// on. Another page closes it, and so does anything that takes the page away (the panel goes with it, see the template).
const {
  component: historyPanel,
  open: historyOpen,
  loading: historyLoading,
  show: showHistory,
  hide: hideHistory,
} = useHistoryPanel(pageId)
const historyButton = useTemplateRef<HTMLButtonElement>('historyButton')
/**
 * The focus goes back to the button, also where a tap does not focus a button (Safari on an iPhone): the dialog would
 * otherwise give it back to what had it before, which there is nothing.
 */
async function closeHistory() {
  hideHistory()
  await nextTick()
  historyButton.value?.focus()
}
watch(localOnly, (isLocal) => {
  if (isLocal) hideHistory()
})

/**
 * A version was restored: the panel closes, the content arrives through sync (the server relays the replacement), and the
 * tree is read again for the title, which this page reads from it. The notice says where what was there went.
 */
async function restoredVersion(answer: RestoreAnswer) {
  notifications.post({ type: 'versionRestored', pageId: pageId.value, title: answer.title })
  await closeHistory()
  await tree.load().catch(() => undefined)
}

/**
 * The person discarded a change the server will not take (run B.10). The editor goes first, since it holds the document
 * being forgotten, and no load runs meanwhile, which could open the page's copy before it is removed. Then the page and
 * its copy on this device are forgotten, and the page is opened again from the server.
 */
async function discardUnsaved() {
  const id = shownId.value
  // The page is opened again from the server, which needs the connection (the notice says so).
  if (!id || discarding.value || localOnly.value) return
  discarding.value = true
  focusAfterDiscard = true
  loadGeneration++
  loadedId = ''
  editorReady.value = false
  document.value = null
  await nextTick()
  try {
    await sync.discardUnsaved(id)
  } catch (error) {
    // The copy on this device may still hold the change: it comes back with the page, and can be discarded again.
    console.error('The unsaved change could not be discarded', error)
    notifications.post({ type: 'error', code: 'discard_failed' })
  } finally {
    discarding.value = false
  }
  retryCount.value++
}

// After a discard the notice and the editor are gone: the focus goes to the new editor once it is there, not to the page.
let focusAfterDiscard = false
watch(editor, async (current) => {
  if (!current || !focusAfterDiscard) return
  focusAfterDiscard = false
  await nextTick()
  current.focus()
})

// Another tab discarded the same refused change: this view discards it too, editor first, as when the person does.
watch(
  () => gone.value?.pageId ?? shownId.value,
  (id, _old, onCleanup) => {
    if (id)
      onCleanup(
        sync.onDiscardRequest(id, () => {
          // A deleted page asks for itself in every tab: this one keeps what it shows, and saves it again.
          if (gone.value) goneDocument.value?.saveAgain()
          else void discardUnsaved()
        }),
      )
  },
  { immediate: true },
)
</script>

<template>
  <DeletedPage
    v-if="gone"
    :page-id="gone.pageId"
    :title="gone.title"
    :unsaved="gone.unsaved"
    :kept="goneIsKept"
    :removing="removingGone"
    :document="goneDocument"
    @discard="forgetGone"
  />

  <section
    v-else-if="offlineMissing"
    class="mx-auto flex max-w-2xl flex-col gap-space-md p-margin md:p-margin-desktop"
  >
    <h1 class="text-headline-xl-mobile md:text-headline-xl">{{ t('offline.unavailableTitle') }}</h1>
    <p>{{ t('offline.unavailable') }}</p>
    <p v-if="retryFailed" role="alert">{{ t('offline.retryFailed') }}</p>
    <AppButton class="self-start" @click="retryUnavailable">
      {{ t('offline.retry') }}
    </AppButton>
  </section>

  <section
    v-else-if="loadFailed"
    class="mx-auto flex max-w-2xl flex-col gap-space-md p-margin md:p-margin-desktop"
  >
    <h1 class="text-headline-xl-mobile md:text-headline-xl">{{ t('page.loadFailedTitle') }}</h1>
    <p role="alert">{{ t('offline.pageLoadFailed') }}</p>
    <AppButton class="self-start" @click="retryCount++">
      {{ t('offline.retry') }}
    </AppButton>
    <RouterLink :to="{ name: 'home' }" class="self-start text-primary underline">{{
      t('page.backToStart')
    }}</RouterLink>
  </section>

  <section
    v-else-if="storageFailed && !editorReady"
    role="alert"
    class="mx-auto flex max-w-2xl flex-col gap-space-md p-margin md:p-margin-desktop"
  >
    <p>{{ t('offline.storageFailed') }}</p>
    <AppButton class="self-start" @click="retryStorage">
      {{ t('offline.retry') }}
    </AppButton>
  </section>

  <section
    v-else-if="notFound && !checkingGone"
    class="mx-auto flex max-w-2xl flex-col gap-space-md p-margin md:p-margin-desktop"
  >
    <h1 class="text-headline-xl-mobile md:text-headline-xl">{{ t('page.notFound') }}</h1>
    <p
      v-if="sync.pages[pageId]?.unsent && localStatus && !localStatus.pending && !localStatus.error"
      role="alert"
    >
      {{ t('offline.accessRevokedPending') }}
    </p>
    <p v-else-if="sync.pages[pageId]?.unsent" role="alert">
      {{ t('offline.accessRevokedUnsafe') }}
    </p>
    <RouterLink :to="{ name: 'home' }" class="self-start text-primary underline">{{
      t('page.backToStart')
    }}</RouterLink>
  </section>

  <article
    v-else-if="shownId && editorReady"
    class="mx-auto flex max-w-3xl flex-col gap-space-lg p-margin md:p-margin-desktop"
  >
    <div
      v-if="shownInTrash"
      role="status"
      class="flex flex-wrap items-center gap-space-md rounded border border-border-strong bg-surface-elevated p-space-md text-body-sm"
    >
      <p class="flex-1">
        {{
          (detail ? ownTrash : cached?.ownTrash)
            ? t('page.inTrash')
            : t('page.inTrashThroughParent')
        }}
      </p>
      <button
        v-if="!localOnly && ownTrash && canEdit && detail"
        type="button"
        class="min-h-11 rounded border border-border-strong px-space-lg text-label-md hover:bg-surface-container-high focus-visible:outline-2 focus-visible:outline-primary md:min-h-9"
        @click="tree.restore(detail.page.id)"
      >
        {{ t('trash.restore') }}
      </button>
    </div>

    <!-- One line above the title, or in the bar of a narrow screen, where it takes nothing from the page. The buttons keep
         their size and the row never wraps: it would move the page down and up again each time the status changes while
         someone types. -->
    <Teleport :to="pageBar" :disabled="!pageBar">
      <div
        class="flex items-center justify-end"
        :class="pageBar ? '' : 'gap-0 min-[360px]:gap-space-sm'"
        data-testid="page-buttons"
      >
        <PagePresence v-if="!localOnly" :people="alsoHere" />
        <FavoriteButton
          v-if="!localOnly && detail"
          :page-id="detail.page.id"
          :in-trash="detail.inTrash"
        />
        <TodoButton
          v-if="!localOnly && todoPage && canEdit && !detail?.inTrash"
          :page-id="todoPage.id"
          :is-todo="todoPage.isTodo === true"
          @changed="todoChanged"
        />
        <!-- Every member can look at a page's history, also of a page in the trash; it needs the server. -->
        <button
          v-if="!localOnly && detail"
          ref="historyButton"
          type="button"
          :aria-label="t('history.open')"
          aria-haspopup="dialog"
          :aria-busy="historyLoading || undefined"
          data-testid="history-open"
          class="flex size-11 shrink-0 items-center justify-center rounded text-on-surface-variant hover:bg-surface-elevated focus-visible:outline-2 focus-visible:outline-primary md:size-9"
          @click="showHistory"
        >
          <AppIcon name="history" class="size-5" />
        </button>
        <button
          v-if="!localOnly && maySharePage"
          type="button"
          aria-haspopup="dialog"
          :aria-label="t('sharing.shareLabel', { title: shownTitle || t('tree.untitled') })"
          data-testid="page-share"
          class="flex min-h-11 shrink-0 items-center justify-center rounded text-label-md text-on-surface-variant hover:bg-surface-elevated focus-visible:outline-2 focus-visible:outline-primary md:min-h-9"
          :class="pageBar ? 'min-w-11' : 'px-space-md'"
          @click="sharing = true"
        >
          <AppIcon v-if="pageBar" name="share" class="size-5" />
          <template v-else>{{ t('sharing.share') }}</template>
        </button>
        <!-- A page that was shared with the person can be given up from here (run 2.3); on a narrow screen beside the tags,
             as the bar has no room for one more. -->
        <button
          v-if="!localOnly && detail && sharedRoot && !pageBar"
          type="button"
          class="min-h-11 shrink-0 rounded px-space-md text-label-md text-on-surface-variant hover:bg-surface-elevated focus-visible:outline-2 focus-visible:outline-primary md:min-h-9"
          data-testid="page-leave"
          @click="leaving = sharedRoot"
        >
          {{ t('shared.leave') }}
        </button>
        <SyncStatus
          :page-id="shownId"
          :dot-only="!!pageBar"
          :class="pageBar ? 'order-first me-auto' : ''"
        />
      </div>
    </Teleport>
    <LeaveShareDialog :item="leaving" @close="leaving = null" @left="leftShare" />
    <SharePageDialog
      v-if="maySharePage && detail"
      :page-id="sharing ? detail.page.id : null"
      @close="sharing = false"
    />

    <div
      v-if="saveError"
      role="alert"
      class="rounded border border-error p-space-md text-body-sm text-error"
    >
      <p>{{ t('offline.storageFailed') }}</p>
      <button
        type="button"
        class="min-h-11 rounded border border-error px-space-md disabled:opacity-50"
        @click="retryStorage"
      >
        {{ t('offline.retry') }}
      </button>
    </div>

    <p
      v-if="syncState === 'blocked'"
      role="alert"
      class="rounded border border-error p-space-md text-body-sm text-error"
    >
      {{ t('offline.accessChanged') }}
    </p>

    <RefusedChangeNotice
      v-if="syncState === 'tooLarge' || syncState === 'full'"
      :reason="syncState"
      :offline="localOnly"
      @discard="discardUnsaved"
    />

    <!-- The title is metadata of the page tree, not part of the document. The content of a page in the trash stays editable.
         Offline it stays on the screen, read-only, so a title still being typed is kept and saved when the network is back.
         Under it, close by, is one row of details: the due date, the tags, and what can be added. -->
    <div v-if="detail" class="flex flex-col gap-space-sm pointer-coarse:gap-space-xs">
      <div class="flex items-start gap-space-xs">
        <TodoCheckbox
          v-if="todoPage?.isTodo"
          :page="todoPage"
          :read-only="detailsReadOnly"
          on-page
          @changed="todoChanged"
        />
        <button
          v-if="todoPage?.icon && maySetIcon"
          ref="iconButton"
          type="button"
          aria-haspopup="dialog"
          :aria-label="t('icon.change', { icon: todoPage.icon })"
          data-testid="page-icon-button"
          class="flex min-h-9 min-w-11 shrink-0 items-center justify-center rounded text-headline-xl-mobile hover:bg-surface-elevated focus-visible:outline-2 focus-visible:outline-primary md:min-h-10 md:text-headline-xl pointer-coarse:min-h-11"
          @click="choosingIcon = true"
        >
          <PageIcon :icon="todoPage.icon" />
        </button>
        <span
          v-else-if="todoPage?.icon"
          class="flex min-h-9 shrink-0 items-center text-headline-xl-mobile md:min-h-10 md:text-headline-xl pointer-coarse:min-h-11"
        >
          <PageIcon :icon="todoPage.icon" />
        </span>
        <TitleField
          ref="titleField"
          :key="`title-${detail.page.id}`"
          class="min-w-0 flex-1"
          :page-id="detail.page.id"
          :title="detail.page.title"
          :read-only="detailsReadOnly"
          :done="todoPage?.isTodo === true && todoPage.completedAt !== undefined"
          @enter="editor?.focus()"
        />
      </div>
      <div
        class="flex flex-wrap items-center gap-x-space-md gap-y-space-sm empty:hidden pointer-coarse:gap-y-0"
        data-testid="page-details"
      >
        <PageTodo
          v-if="todoPage?.isTodo"
          :key="`todo-${detail.page.id}`"
          :page="todoPage"
          :read-only="detailsReadOnly"
          :remindable="!localOnly && !detail.inTrash && tree.byId.has(detail.page.id)"
          @changed="todoChanged"
        />
        <PageTags
          :key="`tags-${detail.page.id}`"
          :page-id="detail.page.id"
          :tags="detail.tags"
          :read-only="detailsReadOnly"
        />
        <!-- A page that has an icon changes it by pressing it, before the title. -->
        <DetailButton
          v-if="maySetIcon && !todoPage?.icon"
          ref="addIconButton"
          icon="smile"
          aria-haspopup="dialog"
          data-testid="add-icon-button"
          @click="choosingIcon = true"
        >
          {{ t('icon.add') }}
        </DetailButton>
        <DetailButton
          v-if="pageBar && !localOnly && sharedRoot"
          data-testid="page-leave"
          @click="leaving = sharedRoot"
        >
          {{ t('shared.leave') }}
        </DetailButton>
      </div>
    </div>
    <h1 v-else class="text-headline-xl-mobile md:text-headline-xl">
      {{ shownTitle || t('tree.untitled') }}
    </h1>
    <PageIconDialog
      v-if="detail"
      :page="choosingIcon ? todoPage : null"
      @close="choosingIcon = false"
      @closed.prevent="focusIcon"
      @changed="iconSet"
    />
    <PageEditor
      :key="shownId"
      ref="editor"
      :page-id="shownId"
      :read-only="!canEdit"
      :document="document"
      @presence="alsoHere = $event"
    />
    <BacklinksPanel v-if="detail" :key="`backlinks-${detail.page.id}`" :page-id="detail.page.id" />
    <!-- When the page goes (not found, failed, offline), the panel goes with it: it must not come back by itself with the
         page, so its state is cleared when it is unmounted, whatever the reason. -->
    <component
      :is="historyPanel"
      v-if="historyOpen && historyPanel && detail"
      :page-id="detail.page.id"
      :page-title="detail.page.title"
      :can-edit="!localOnly && canEdit"
      :in-trash="detail.inTrash"
      @close="closeHistory"
      @restored="restoredVersion"
      @vue:unmounted="hideHistory"
    />
  </article>

  <section
    v-else-if="slow"
    role="status"
    aria-busy="true"
    class="mx-auto flex max-w-3xl flex-col gap-space-lg p-margin md:p-margin-desktop"
  >
    <span class="sr-only">{{ t('page.loading') }}</span>
    <div aria-hidden="true" class="h-10 w-2/3 animate-pulse rounded bg-surface-container-high" />
    <div aria-hidden="true" class="h-4 w-full animate-pulse rounded bg-surface-container" />
    <div aria-hidden="true" class="h-4 w-5/6 animate-pulse rounded bg-surface-container" />
    <div aria-hidden="true" class="h-4 w-3/4 animate-pulse rounded bg-surface-container" />
  </section>
</template>
