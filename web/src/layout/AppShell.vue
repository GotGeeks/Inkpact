<script setup lang="ts">
import {
  DialogContent,
  DialogDescription,
  DialogOverlay,
  DialogPortal,
  DialogRoot,
  DialogTitle,
} from 'reka-ui'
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
import MobileMenu from './MobileMenu.vue'
import SidebarContent from './SidebarContent.vue'
import NoticeToaster from './NoticeToaster.vue'
import { pageBarKey } from './pageBar'
import { isListKey, useListKey } from './useListKey'
import { useKeepLostEdits } from '../sync/useKeepLostEdits'
import { isFolder } from '../tree/treeModel'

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

// From the md breakpoint (48 rem) the sidebar stays beside the page; below it, a menu that fills the screen opens from a
// button.
const wide = useMediaQuery('(min-width: 48rem)', true)
const drawerOpen = ref(false)
const failed = ref(false)
const browserOnline = useOnline((online) => {
  if (online && auth.offline) void revalidateSession()
})
// Offline for real: the app started without the server, or the browser has no network. Not a socket that is reconnecting
// (a server restart, a phone waking up): the tree, search and the header stay while the sync client tries again.
const localOnly = computed(() => auth.offline || !browserOnline.value)
const routeReady = ref(auth.offline || tree.loaded)
let starting: Promise<void> | null = null

const selectedId = computed(() => (route.name === 'page' ? String(route.params.pageId) : null))

const main = useTemplateRef<HTMLElement>('main')
// The open page puts its buttons in the bar of a narrow screen.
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

// Back after an outage (a server restart, a phone waking up): others may have changed the tree meanwhile. The first
// connection is not one of those; the tree is read as the app starts.
let connectedBefore = false
watch(
  () => sync.connection,
  (status) => {
    if (status !== 'open') return
    if (connectedBefore) void tree.refresh()
    connectedBefore = true
  },
  { immediate: true },
)

// The server ended the session (or connecting kept failing and the sign-in state says so): back to the login page, and
// to this page again afterwards.
watch(
  () => sync.sessionEnded,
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

// A page is only found in the tree when the branches above it are open.
watch([selectedId, () => tree.loaded], ([id, loaded]) => {
  if (id && loaded) tree.reveal(id)
})

// The notices of a trashed page and the like are shown in the open menu, which covers the rest of the screen.
const menu = useTemplateRef('menu')
const sidebar = useTemplateRef('sidebar')
const noticesHost = computed(() => menu.value?.notices ?? null)

const listKey = useListKey({
  main,
  list: () => (wide.value ? sidebar.value?.pages : menu.value?.pages),
  wide,
  menuOpen: drawerOpen,
})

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

// On a narrow screen the list is in the menu.
watch(
  () => tree.folderToShow,
  (id) => {
    if (id && !wide.value) drawerOpen.value = true
  },
)

watch(selectedId, (id) => id && tree.pageOpened(id))

watch(wide, (isWide) => {
  if (isWide) drawerOpen.value = false
})

// ---- the search --------------------------------------------------------------------------------------------------------

/** The menu opens for the search: the focus starts in its field. */
let menuForSearch = false

/** From a shortcut or the button of a narrow screen: to the one search field, which is above the lists. */
function goToSearch(scope: SearchScope = 'pages') {
  if (!search.available) return
  search.begin(scope)
  if (wide.value) sidebar.value?.startSearch()
  else if (drawerOpen.value) menu.value?.startSearch()
  else {
    menuForSearch = true
    drawerOpen.value = true
  }
}

function onMenuOpened(event: Event) {
  const forSearch = menuForSearch
  menuForSearch = false
  if (!forSearch || !menu.value) {
    listKey.onMenuOpened(event)
    return
  }
  event.preventDefault()
  menu.value.startSearch()
}

// Closing the menu ends the search, so that it opens on the whole list. Opening a page that was found does not: it may not be
// the right one, and the next one is then a press away.
let openedFound = false
watch(drawerOpen, (isOpen) => {
  if (!isOpen && !openedFound) search.clear()
  openedFound = false
})
function closeMenuAfterFinding() {
  openedFound = drawerOpen.value
  drawerOpen.value = false
}

/** Ctrl+K, or Cmd+K on a Mac, from anywhere in the app, also inside the editor. */
function onShortcut(event: KeyboardEvent) {
  if (localOnly.value) return
  if (isSearchShortcut(event)) {
    // In the editor, with text selected or the caret in a link, it makes a link (run B.1b): the editor takes the key itself.
    if (editorTakesSearchShortcut()) return
    // A dialog or a menu keeps the focus.
    if (hasOpenDialogOrMenu(notAppMenu)) return
    event.preventDefault()
    event.stopPropagation()
    goToSearch()
    return
  }

  if (isListKey(event)) {
    // A dialog or a menu keeps the focus.
    if (hasOpenDialogOrMenu(notAppMenu)) return
    event.preventDefault()
    event.stopPropagation()
    listKey.press()
    return
  }

  const inText = isEditableTarget(event.target)
  // From the editor and from fields too, the search field included: there it switches to the commands.
  if (isCommandPaletteShortcut(event, inText)) {
    if (hasOpenDialogOrMenu(notAppMenu)) return
    event.preventDefault()
    event.stopPropagation()
    goToSearch('commands')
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

/** The phone's menu is a dialog too, and the one place where the lists and the search are. */
const notAppMenu = ':not([data-app-menu])'
function hasOpenDialogOrMenu(but = ''): boolean {
  return (
    document.querySelector(`[role="dialog"]${but}, [role="alertdialog"], [role="menu"]`) !== null
  )
}

let pageCreation: Promise<void> | null = null

function createPage(): Promise<void> {
  if (pageCreation) return pageCreation
  const request = createPageOnce()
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

/** In the selected folder, and else at the top level. */
async function createPageOnce(): Promise<void> {
  if (!tree.workspace || !tree.canEdit) return
  const routeBefore = route.fullPath
  // The new page would not be in a list that is filtered.
  search.clear()
  await nextTick()
  // When the menu closed for this, its focus restoration comes first.
  await nextTick()
  const focusBefore = document.activeElement

  const result = await tree.create('', { parentId: tree.selectedFolder?.id ?? null })
  if (!result) return

  const pageId = result.page.id
  if (route.fullPath !== routeBefore || document.activeElement !== focusBefore) {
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
  drawerOpen.value = false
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

function open(id: string) {
  closeMenuAfterFinding()
  show(id)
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
        @open="open"
        @created="show"
        @leave="listKey.goBack"
        @command="dispatchCommand"
      />
    </aside>

    <div class="flex min-w-0 flex-1 flex-col">
      <!-- No name of the app here: that is in the menu, and the room is the page's. On the narrowest phones the buttons
           go to the edges, so that they all fit. -->
      <header
        v-if="!wide && !localOnly"
        class="relative flex min-h-14 items-center border-b border-border-subtle bg-surface-panel min-[360px]:px-space-sm"
      >
        <button
          type="button"
          :aria-label="t('shell.openMenu')"
          class="flex size-11 shrink-0 items-center justify-center rounded text-on-surface hover:bg-surface-elevated focus-visible:outline-2 focus-visible:outline-primary"
          @click="drawerOpen = true"
        >
          <AppIcon name="menu" class="size-6" />
        </button>
        <div ref="pageBar" class="min-w-0 flex-1" data-testid="page-bar" />
        <button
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
           padding for scrolling keeps the ring of what gets the focus at the edge on the screen. -->
      <main
        id="main"
        ref="main"
        class="relative min-h-0 flex-1 scroll-p-space-sm overflow-y-auto outline-none"
        tabindex="-1"
        @focusin="listKey.onMainFocus"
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
        <RouterView v-else-if="routeReady" v-slot="{ Component, route: shown }">
          <component :is="Component" :key="viewKey(shown.name)" />
        </RouterView>
      </main>
    </div>

    <DialogRoot v-if="!wide && !localOnly" v-model:open="drawerOpen">
      <DialogPortal>
        <!-- The page stays there as a blur, or not at all in a browser without one. contrast.test.ts keeps what is on these two
             readable over any page. -->
        <DialogOverlay class="fixed inset-0 z-40 bg-surface-canvas/50 backdrop-blur-md" />
        <DialogContent
          class="fixed inset-0 z-50 bg-surface-panel text-on-surface outline-none supports-backdrop-filter:bg-surface-panel/80 motion-safe:animate-menu-in"
          data-app-menu
          @open-auto-focus="onMenuOpened"
          @close-auto-focus="listKey.onMenuClosed"
        >
          <DialogTitle class="sr-only">{{ t('shell.sidebar') }}</DialogTitle>
          <DialogDescription class="sr-only">{{ t('shell.sidebarDescription') }}</DialogDescription>
          <MobileMenu
            ref="menu"
            :selected-id="selectedId"
            @open="open"
            @created="show"
            @navigate="drawerOpen = false"
            @found="closeMenuAfterFinding"
            @command="dispatchCommand"
          />
        </DialogContent>
      </DialogPortal>
    </DialogRoot>

    <ShortcutHelpDialog v-if="!localOnly" />

    <NoticeToaster :host="noticesHost" />
  </div>
</template>
