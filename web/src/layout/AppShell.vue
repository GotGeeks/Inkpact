<script setup lang="ts">
import {
  computed,
  nextTick,
  onBeforeUnmount,
  onMounted,
  provide,
  ref,
  useTemplateRef,
  watch,
} from 'vue'
import { useI18n } from 'vue-i18n'
import { RouterView, useRoute, useRouter } from 'vue-router'
import { ApiError } from '../api'
import AppButton from '../components/AppButton.vue'
import AppIcon from '../components/AppIcon.vue'
import AppNotice from '../components/AppNotice.vue'
import BrandLogo from '../components/BrandLogo.vue'
import ShortcutHelpDialog from '../search/ShortcutHelpDialog.vue'
import { editorTakesSearchShortcut } from '../editor/linkShortcutRegistry'
import { availableCommands, type PaletteCommandId } from '../palette/commands'
import { isSearchShortcut } from '../search/shortcut'
import { isCommandPaletteShortcut, isNewPageShortcut } from '../search/commandShortcuts'
import { useMediaQuery } from '../composables/useMediaQuery'
import { useOnline } from '../composables/useOnline'
import { loginRoute } from '../router'
import { useAccountMailStore } from '../stores/accountMail'
import { useAuthStore } from '../stores/auth'
import { useCurrentPageStore } from '../stores/currentPage'
import { useFavoritesStore } from '../stores/favorites'
import { useNotificationsStore } from '../stores/notifications'
import { useOfflineStore } from '../stores/offline'
import { useRecentStore } from '../stores/recent'
import { useSharedStore } from '../stores/shared'
import { useSearchStore, type SearchScope } from '../stores/search'
import { useSyncStore } from '../stores/sync'
import { useTagsStore } from '../stores/tags'
import { useTreeStore } from '../stores/tree'
import { isOfflineIdentityEvent, readOfflineIdentity } from '../offline/identity'
import BottomBar from './BottomBar.vue'
import HomeList from './HomeList.vue'
import SidebarContent from './SidebarContent.vue'
import NoticeToaster from './NoticeToaster.vue'
import { justLeftKey, useLight } from './justLeft'
import { bottomBarKey, pageBarKey } from './pageBar'
import { useBarAway } from './useBarAway'
import { isListKey, useListKey } from './useListKey'
import { useWayBack } from './wayBack'
import { useKeepLostEdits } from '../sync/useKeepLostEdits'
import { isFolder } from '../tree/treeModel'
import type { NewPageKind } from '../tree/types'

const { t, locale } = useI18n()
const route = useRoute()
const router = useRouter()
const tree = useTreeStore()
const notifications = useNotificationsStore()
const search = useSearchStore()
const sync = useSyncStore()
const auth = useAuthStore()
const offline = useOfflineStore()
const tags = useTagsStore()
const favorites = useFavoritesStore()
const recent = useRecentStore()
const shared = useSharedStore()
useKeepLostEdits()

const accountMail = useAccountMailStore()
watch(locale, (language) => void accountMail.followLanguage(language))

// From the md breakpoint (48 rem) the sidebar stays beside the page. Below it the list of pages is the home screen, and a bar
// at the bottom is on every screen.
const wide = useMediaQuery('(min-width: 48rem)', true)
const failed = ref(false)
const browserOnline = useOnline((online) => {
  if (online && auth.offline) void revalidateSession()
})
// Offline for real: the app started without the server, or the browser has no network. Not a socket that is reconnecting
// (a server restart, a phone waking up): the tree, search and the header stay while the sync client tries again.
const localOnly = computed(() => auth.offline || !browserOnline.value)
const narrow = computed(() => !wide.value && !localOnly.value)
const routeReady = ref(auth.offline || tree.loaded)
let starting: Promise<void> | null = null

const selectedId = computed(() => (route.name === 'page' ? String(route.params.pageId) : null))

const main = useTemplateRef<HTMLElement>('main')
// The open page puts its buttons in the bar of a narrow screen, and the list its search field.
provide(pageBarKey, useTemplateRef<HTMLElement>('pageBar'))
// Said once when a page opens, with the focus left where it was: a keyboard user walking the tree keeps their place. The
// page is the one the view fetched, so a page in the trash is said too. The text is cleared first, so that opening a
// second page with the same title ("Untitled") changes the region and is said again.
const current = useCurrentPageStore()
const announcement = ref('')
watch(
  () => (current.id && !current.missing ? current.id : null),
  async (id) => {
    announcement.value = ''
    if (!id) return
    await nextTick()
    announcement.value = t('a11y.opened', { title: current.title || t('tree.untitled') })
  },
)

/** The skip link: past the sidebar to the page, without an address change. */
function skipToPage() {
  main.value?.focus()
}

async function revalidateSession() {
  try {
    await auth.load()
    if (!auth.user) sync.identityChanged()
  } catch (error) {
    if (!(error instanceof ApiError) || error.code !== 'network_error')
      console.error('The offline session could not be revalidated', error)
  }
}

function onStorage(event: StorageEvent) {
  if (!isOfflineIdentityEvent(event)) return
  const expected = auth.user?.id ?? auth.offlineUserId
  if (expected && readOfflineIdentity() !== expected) sync.identityChanged()
}

/** The person left, perhaps while the tree was read: no socket is opened then, as nobody would close it. */
let unmounted = false

function start(): Promise<void> {
  if (starting) return starting
  starting = startOnce().finally(() => (starting = null))
  return starting
}

async function startOnce() {
  failed.value = false
  try {
    await tree.init()
    routeReady.value = tree.loaded
    if (!unmounted) sync.start()
    void favorites.load()
    void shared.load()
  } catch (error) {
    if (error instanceof ApiError && error.code === 'network_error' && route.name === 'page') {
      auth.enterOffline()
      routeReady.value = true
    } else {
      console.error('The page tree could not be loaded', error)
      failed.value = true
    }
  }
}

onMounted(() => {
  if (!auth.offline) void start()
  const userId = auth.user?.id ?? auth.offlineUserId
  if (userId) void sync.loadRecoveries(userId)
  tree.watchFocus()
  favorites.watchFocus()
  shared.watchFocus()
  window.addEventListener('storage', onStorage)
  // Capturing, so that the editor does not take the key first; the browser would otherwise use it for its own search.
  window.addEventListener('keydown', onShortcut, true)
})
onBeforeUnmount(() => {
  unmounted = true
  window.removeEventListener('keydown', onShortcut, true)
  window.removeEventListener('storage', onStorage)
  search.reset()
  tree.reset()
  tags.reset()
  favorites.reset()
  recent.reset()
  shared.reset()
  sync.destroy()
})

watch(
  () => auth.offline,
  (isOffline) => {
    if (isOffline) routeReady.value = true
    else if (!tree.loaded) void start()
  },
)

// Back after an outage (a server restart, a phone waking up): others may have changed the tree meanwhile. The server says so
// itself when the socket opens, but only of what gives the tree a new version, which a share does not. The first
// connection is not one of those; the tree is read as the app starts.
let connectedBefore = false
watch(
  () => sync.connection,
  (status) => {
    if (status !== 'open') return
    if (connectedBefore) tree.readAgain()
    connectedBefore = true
  },
  { immediate: true },
)

// The server ended the session (or connecting kept failing and the sign-in state says so): back to the login page, and
// to this page again afterwards. Not when the person signs out: whoever asked for that goes to the login page, without this
// page, as the next one to sign in may be someone else. If signing out fails after all, this looks again.
watch(
  () => sync.sessionEnded && !auth.signingOut,
  async (ended) => {
    if (!ended) return
    if (sync.unsent || sync.unsafeToLeave || sync.lostEdits.length > 0) {
      sync.identityChanged()
      return
    }
    if (auth.user) {
      // Still signed in after all: start over with a new socket.
      window.location.reload()
      return
    }
    sync.destroy()
    await router.replace(loginRoute(route.fullPath))
  },
)

// Another workspace (run 2.1): what was read for the last one goes. The views read theirs again because they are made
// anew (see `viewKey`); the favorites live in the sidebar, so they are read here.
watch(
  () => tree.workspace?.id,
  (id, previous) => {
    if (!id || !previous || id === previous) return
    if (showsList.value) leftPath = leftPage = null
    search.reset()
    tags.reset()
    recent.reset()
    favorites.reset()
    favorites.watchFocus()
    void favorites.load()
  },
)

// The device's copy of a workspace the person is no longer in goes (run 2.1), except changes the server does not have
// yet. Only by a list the server gave, and only when its workspaces differ from the last one: never by one this tab
// changed itself, which may lack a workspace joined in another tab.
watch(
  () => tree.listedIds,
  (ids) => {
    const userId = auth.user?.id
    if (!userId || auth.offline || !ids || ids.length === 0) return
    offline.forgetWorkspacesLeft(userId, ids).catch((error: unknown) => {
      console.error('The copies of workspaces left could not be removed', error)
    })
  },
  { immediate: true },
)

/**
 * The routed view is made anew in another workspace, so each one reads what it shows for the workspace that is open.
 * Not the page view: it follows its page into that page's workspace itself, and is kept while it does.
 */
function viewKey(name: unknown): string {
  return name === 'page' ? 'page' : `workspace:${tree.workspace?.id ?? ''}`
}

// A page is only found in the tree when the branches above it are open. Also one that was left for the list of a narrow screen
// before the tree was there.
watch([selectedId, () => tree.loaded], ([id, loaded], [, before]) => {
  const page = id ?? (before ? null : leftPage)
  if (page && loaded) tree.reveal(page)
})

const sidebar = useTemplateRef('sidebar')
const listKey = useListKey({ main, list: () => sidebar.value?.pages, wide, switchScreen })

// ---- the home screen of a narrow screen ----------------------------------------------------------------------------------

const wayBack = useWayBack()
const homeList = useTemplateRef('homeList')
const showsList = computed(() => narrow.value && route.name === 'home')
/** Made when it is first asked for, and then kept behind the other screens, so that it is there at once. */
const listMade = ref(false)
watch(showsList, (shown) => shown && (listMade.value = true), { immediate: true, flush: 'sync' })

/** The search has the top bar, in the list only: on another screen the button goes to it. */
const searching = computed(() => showsList.value && search.open)
const searchButton = useTemplateRef<HTMLButtonElement>('searchButton')
watch(showsList, (shown) => !shown && search.leave())

/** The whole list again, with the focus on the button that the search came from. */
async function endSearch() {
  search.clear()
  await nextTick()
  searchButton.value?.focus()
}

const bottomBar = useTemplateRef('bottomBar')
const barElement = () => bottomBar.value?.$el as HTMLElement | undefined
const { away: barAway, onScroll, show: showBar } = useBarAway(barElement, showsList)
watch(() => route.fullPath, showBar)
// The editor's buttons lie above the bar, so that a person who put the keyboard away can press both, and go down with it. In a
// low window (a phone on its side, a page that is zoomed in) they take its place: the text would have no room left.
const LOW_WINDOW = 480
provide(bottomBarKey, () =>
  !barAway.value && window.innerHeight > LOW_WINDOW ? (barElement()?.offsetHeight ?? 0) : 0,
)

/** The screens that the bar goes to: there is no way back from those to show. */
const hasBack = computed(() => !['home', 'todos', 'tags'].includes(String(route.name)))

/** The screen that the person left for the list, and the page on it. */
let leftPath: string | null = null
let leftPage: string | null = null
watch(
  () => route.fullPath,
  () => {
    if (route.name === 'home') return
    leftPath = route.fullPath
    leftPage = selectedId.value
  },
  { immediate: true },
)

/** What the person goes to the list for, which gets the focus there. */
let listFor: 'search' | 'page' | null = null

// The eye finds the page again that it came from. Not on the way to the search: the person goes on to something else.
const { page: justLeft, light } = useLight()
provide(justLeftKey, justLeft)
watch(showsList, (shown) => {
  if (shown && leftPage && listFor !== 'search') light(leftPage)
})

/** F6: to the list, on the page that was open, and back to that page. */
function switchScreen() {
  if (!showsList.value) {
    listFor = 'page'
    wayBack.toList()
  } else if (leftPath) void router.push(leftPath)
  else homeList.value?.focusPage(null)
}

/** Pages in the bar: to the list as it was left. In the list, to its start. */
function pressPages() {
  if (showsList.value) homeList.value?.reset()
  else wayBack.toList()
}

// What had the focus went out of sight with its screen. The next Tab starts at the screen that came, and not at the top of the
// app, and a screen reader goes on there.
watch(
  showsList,
  async (shown) => {
    const reason = shown ? listFor : null
    if (shown) listFor = null
    await nextTick()
    // Another screen came meanwhile, or the window became a wide one.
    if (!narrow.value || shown !== showsList.value) return
    if (reason === 'search') homeList.value?.startSearch()
    else if (reason === 'page') homeList.value?.focusPage(leftPage)
    else {
      const active = document.activeElement
      const list = homeList.value?.$el as HTMLElement | undefined
      if (!active || active === document.body || (!shown && list?.contains(active)))
        main.value?.focus({ preventScroll: true })
    }
  },
  { flush: 'post' },
)

/** Where the + of the bar puts something: in the folder that is selected in the list, or beside the page that is open. */
const into = computed(() => {
  if (route.name === 'home') return tree.selectedFolder
  const parentId = selectedId.value ? tree.byId.get(selectedId.value)?.parentId : null
  return parentId && tree.canChangePlace(parentId) ? (tree.byId.get(parentId) ?? null) : null
})

/** A page or a to-do opens, and its title is typed there. A folder has no page: it gets its name in the list. */
async function add(kind: NewPageKind) {
  const parentId = into.value?.id ?? null
  if (kind !== 'folder') {
    await createPage({ parentId, isTodo: kind === 'todo' })
    return
  }
  if (!showsList.value) {
    await router.push({ name: 'home' })
    await nextTick()
  }
  await homeList.value?.add(kind, parentId)
}

/** Made from the menu of a folder in the list. */
function openNew(id: string) {
  current.requestTitleFocus(id)
  show(id)
}

// ---- folders (run 2.10c) -----------------------------------------------------------------------------------------------

// A folder has no page. A link, a favourite or a search result that leads to one shows it in the list, and the page that is
// open stays. An address the app starts with, or a folder of another workspace, is the page view's to find out.
const stopFolderGuard = router.beforeEach((to) => {
  if (to.name !== 'page') return
  const page = tree.byId.get(String(to.params.pageId))
  if (!page || !isFolder(page)) return
  void sync.keepEditsOfFolder(page.id)
  tree.showFolder(page.id)
  return false
})
onBeforeUnmount(stopFolderGuard)

// On a narrow screen the list is a screen of its own. A step back leads to the page with the link.
watch(
  () => tree.folderToShow,
  (id) => {
    if (id && narrow.value && !showsList.value) void router.push({ name: 'home' })
  },
)

watch(selectedId, (id) => id && tree.pageOpened(id))

// ---- the search --------------------------------------------------------------------------------------------------------

/** From a shortcut or the button of a narrow screen: to the one search field, which comes in the top bar there. */
async function goToSearch(scope: SearchScope = 'pages') {
  if (!search.available) return
  search.begin(scope)
  if (wide.value) sidebar.value?.startSearch()
  else if (showsList.value) {
    // Right after the press, or Safari does not open the phone's keyboard.
    await nextTick()
    homeList.value?.startSearch()
  } else {
    listFor = 'search'
    wayBack.toList()
  }
}

/** Ctrl+K, or Cmd+K on a Mac, from anywhere in the app, also inside the editor. */
function onShortcut(event: KeyboardEvent) {
  if (localOnly.value) return
  if (isSearchShortcut(event)) {
    // In the editor, with text selected or the caret in a link, it makes a link (run B.1b): the editor takes the key itself.
    if (editorTakesSearchShortcut()) return
    // A dialog or a menu keeps the focus.
    if (hasOpenDialogOrMenu()) return
    event.preventDefault()
    event.stopPropagation()
    void goToSearch()
    return
  }

  if (isListKey(event)) {
    // A dialog or a menu keeps the focus.
    if (hasOpenDialogOrMenu()) return
    event.preventDefault()
    event.stopPropagation()
    listKey.press()
    return
  }

  const inText = isEditableTarget(event.target)
  // From the editor and from fields too, the search field included: there it switches to the commands.
  if (isCommandPaletteShortcut(event, inText)) {
    if (hasOpenDialogOrMenu()) return
    event.preventDefault()
    event.stopPropagation()
    void goToSearch('commands')
    return
  }

  if (isNewPageShortcut(event, inText)) {
    if (inText || hasOpenDialogOrMenu() || !tree.workspace || !tree.canEdit) {
      return
    }
    event.preventDefault()
    event.stopPropagation()
    void createPage()
  }
}

function isEditableTarget(target: EventTarget | null): boolean {
  return (
    target instanceof HTMLElement &&
    (target.isContentEditable ||
      target.closest(
        'input, textarea, select, [contenteditable]:not([contenteditable="false"])',
      ) !== null)
  )
}

function hasOpenDialogOrMenu(): boolean {
  return document.querySelector('[role="dialog"], [role="alertdialog"], [role="menu"]') !== null
}

interface NewPlace {
  parentId: string | null
  isTodo: boolean
}
let pageCreation: Promise<void> | null = null

/** In this place, or else in the selected folder or at the top level. */
function createPage(place?: NewPlace): Promise<void> {
  if (pageCreation) return pageCreation
  const request = createPageOnce(place)
  pageCreation = request
  void request.then(
    () => {
      if (pageCreation === request) pageCreation = null
    },
    () => {
      if (pageCreation === request) pageCreation = null
    },
  )
  return request
}

async function createPageOnce(place?: NewPlace): Promise<void> {
  if (!tree.workspace || !tree.canEdit) return
  const routeBefore = route.fullPath
  // The new page would not be in a list that is filtered.
  search.clear()
  await nextTick()
  // When a menu closed for this, its focus restoration comes first.
  await nextTick()
  const focusBefore = document.activeElement

  const result = await tree.create(
    '',
    { parentId: place ? place.parentId : (tree.selectedFolder?.id ?? null) },
    { isTodo: place?.isTodo },
  )
  if (!result) return

  const pageId = result.page.id
  // The menu of the + leaves the focus nowhere when it closes, a moment after this began.
  const wentOn = document.activeElement !== focusBefore && (!place || !focusIsNowhere())
  if (route.fullPath !== routeBefore || wentOn) {
    notifications.post({ type: 'pageCreated', pageId, title: result.page.title })
    return
  }

  current.requestTitleFocus(pageId)
  await router.push({ name: 'page', params: { pageId } })
  if (route.name !== 'page' || route.params.pageId !== pageId) {
    current.cancelTitleFocus(pageId)
    notifications.post({ type: 'pageCreated', pageId, title: result.page.title })
  }
}

function focusIsNowhere(): boolean {
  const active = document.activeElement
  return !active || active === document.body || active.closest('[role="menu"]') !== null
}

function commandIsAvailable(id: PaletteCommandId): boolean {
  const currentId = current.id
  return availableCommands({
    canEdit: tree.canEdit,
    hasWorkspace: tree.workspace !== null,
    hasLiveCurrentPage:
      currentId !== null && !current.missing && !current.inTrash && tree.byId.has(currentId),
    favoritesReady: favorites.loaded && favorites.loadError === null,
    currentPageIsFavorite: currentId !== null && favorites.has(currentId),
  }).some((command) => command.id === id)
}

async function dispatchCommand(id: PaletteCommandId) {
  if (!commandIsAvailable(id)) return
  search.clear()
  await nextTick()
  // The button that was pressed is gone with the commands.
  if (wide.value) listKey.goBack()
  switch (id) {
    case 'newPage':
      await createPage()
      break
    case 'toggleFavorite':
      if (current.id && !current.inTrash && !current.missing && tree.byId.has(current.id))
        await favorites.toggle(current.id)
      break
    case 'home':
      await router.push({ name: 'home' })
      break
    case 'tags':
      await router.push({ name: 'tags' })
      break
    case 'trash':
      await router.push({ name: 'trash' })
      break
    case 'import':
      await router.push({ name: 'import' })
      break
    case 'shortcuts':
      search.showHelp()
      break
  }
}

function show(id: string) {
  void router.push({ name: 'page', params: { pageId: id } })
}

function reloadAfterAccountChange() {
  if (!sync.unsafeToLeave) window.location.reload()
}

function retryOfflineStorage() {
  void offline.retryAll()
  sync.retryRecoveries()
  const userId = auth.user?.id ?? auth.offlineUserId
  if (userId) void sync.loadRecoveries(userId)
}
</script>

<template>
  <main
    v-if="sync.accountChanged"
    class="mx-auto flex max-w-2xl flex-col items-start gap-space-md p-margin text-on-surface md:p-margin-desktop"
  >
    <h1 class="text-headline-xl-mobile md:text-headline-xl">
      {{ t('offline.accountChangedTitle') }}
    </h1>
    <p role="alert">{{ t('offline.accountChanged') }}</p>
    <p v-if="sync.unsafeToLeave">{{ t('offline.accountUnsafe') }}</p>
    <AppButton v-if="sync.unsafeToLeave" @click="retryOfflineStorage">
      {{ t('offline.retry') }}
    </AppButton>
    <AppButton :disabled="sync.unsafeToLeave" @click="reloadAfterAccountChange">
      {{ t('offline.continue') }}
    </AppButton>
  </main>
  <div v-else class="flex h-dvh bg-surface-canvas text-on-surface">
    <a
      href="#main"
      class="sr-only focus:not-sr-only focus:fixed focus:start-space-md focus:top-space-md focus:z-[70] focus:rounded focus:bg-primary-container focus:px-space-lg focus:py-space-sm focus:text-label-md focus:text-on-primary-container focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-primary"
      data-testid="skip-link"
      @click.prevent="skipToPage"
      >{{ t('a11y.skip') }}</a
    >
    <p class="sr-only" aria-live="polite" aria-atomic="true" data-testid="announcer">
      {{ announcement }}
    </p>
    <aside
      v-if="wide && !localOnly"
      class="w-80 shrink-0 border-e border-border-subtle"
      :aria-label="t('shell.sidebar')"
    >
      <SidebarContent
        ref="sidebar"
        :selected-id="selectedId"
        @open="show"
        @created="show"
        @leave="listKey.goBack"
        @command="dispatchCommand"
      />
    </aside>

    <!-- Clipped for the bar at the bottom, which slides out of it. -->
    <div class="relative flex min-w-0 flex-1 flex-col overflow-clip">
      <!-- In the list the name of the app; on another screen the way back and the page's buttons. The search is at the end of
           it everywhere, and in the list its field takes the whole bar. On the narrowest phones the buttons go to the edges, so
           that they all fit. -->
      <header
        v-if="narrow"
        class="relative flex min-h-14 shrink-0 border-b border-border-subtle bg-surface-panel min-[360px]:px-space-sm"
        :class="searching ? 'items-start py-space-xs pe-space-xs' : 'items-center'"
      >
        <button
          v-if="searching"
          type="button"
          :aria-label="t('search.close')"
          class="flex size-11 shrink-0 items-center justify-center rounded text-on-surface hover:bg-surface-elevated focus-visible:outline-2 focus-visible:outline-primary"
          data-testid="search-close"
          @click="endSearch"
        >
          <AppIcon name="chevron" class="size-6 rotate-180" />
        </button>
        <button
          v-else-if="hasBack"
          type="button"
          :aria-label="t('shell.back')"
          class="flex size-11 shrink-0 items-center justify-center rounded text-on-surface hover:bg-surface-elevated focus-visible:outline-2 focus-visible:outline-primary"
          data-testid="back"
          @click="wayBack.back"
        >
          <AppIcon name="chevron" class="size-6 rotate-180" />
        </button>
        <p v-else class="flex shrink-0 px-space-sm"><BrandLogo /></p>
        <div ref="pageBar" class="min-w-0 flex-1" data-testid="page-bar" />
        <button
          v-if="!searching"
          ref="searchButton"
          type="button"
          :aria-label="t('search.open')"
          class="flex size-11 shrink-0 items-center justify-center rounded text-on-surface hover:bg-surface-elevated focus-visible:outline-2 focus-visible:outline-primary disabled:opacity-50"
          data-testid="search-open"
          :disabled="!search.available"
          @click="goToSearch()"
        >
          <AppIcon name="search" class="size-6" />
        </button>
      </header>

      <!-- `relative` keeps the texts for screen readers of a long page inside it: they would make the whole window scroll. The
           padding for scrolling keeps the ring of what gets the focus at the edge on the screen, and above the bar, which lies over
           the end of the page. -->
      <main
        id="main"
        ref="main"
        class="relative min-h-0 flex-1 scroll-p-space-sm overflow-y-auto outline-none"
        :class="[showsList ? 'flex flex-col' : '', narrow ? 'scroll-pb-16.25 pb-14.25' : '']"
        tabindex="-1"
        @focusin="listKey.onMainFocus"
        @scroll="onScroll"
      >
        <AppNotice v-if="auth.demo" data-testid="demo-notice">{{ t('demo.notice') }}</AppNotice>
        <AppNotice v-if="localOnly">{{ t('offline.limited') }}</AppNotice>
        <AppNotice v-if="offline.evicted > 0">{{ t('offline.evicted') }}</AppNotice>
        <AppNotice v-if="offline.hasFailure" tone="error">
          {{ t('offline.storageAttention') }}
          <template #action>
            <AppButton variant="contained" @click="retryOfflineStorage">
              {{ t('offline.retry') }}
            </AppButton>
          </template>
        </AppNotice>
        <AppNotice v-if="failed" tone="error" data-testid="shell-load-error">
          {{ t('shell.loadFailed') }}
          <template #action>
            <AppButton variant="contained" @click="start">
              {{ t('shell.retry') }}
            </AppButton>
          </template>
        </AppNotice>
        <RouterView v-else-if="routeReady && !showsList" v-slot="{ Component, route: shown }">
          <component :is="Component" :key="viewKey(shown.name)" />
        </RouterView>
        <HomeList
          v-if="narrow && listMade"
          ref="homeList"
          :shown="showsList"
          @open="show"
          @created="openNew"
          @command="dispatchCommand"
          @leave-search="endSearch"
        />
      </main>
      <!-- Out of sight it can still be reached with the Tab key, and then it comes back. -->
      <BottomBar
        v-if="narrow"
        ref="bottomBar"
        class="absolute inset-x-0 bottom-0 z-30 data-away:translate-y-full motion-safe:transition-transform motion-safe:duration-200"
        :data-away="barAway || undefined"
        :into="into"
        @focusin="showBar"
        @pages="pressPages"
        @add="add"
      />
    </div>

    <ShortcutHelpDialog v-if="!localOnly" />

    <NoticeToaster :above-bar="narrow" />
  </div>
</template>
