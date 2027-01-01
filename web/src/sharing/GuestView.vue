<script setup lang="ts">
import { computed, onBeforeUnmount, reactive, ref, shallowRef, watch, watchEffect } from 'vue'
import { useI18n } from 'vue-i18n'
import { useRoute, useRouter } from 'vue-router'
import { api, ApiError } from '../api'
import AppButton from '../components/AppButton.vue'
import PageIcon from '../components/PageIcon.vue'
import LanguageSwitch from '../components/LanguageSwitch.vue'
import PageEditor from '../editor/PageEditor.vue'
import NoticeToaster from '../layout/NoticeToaster.vue'
import type { Person } from '../presence/people'
import PagePresence from '../presence/PagePresence.vue'
import { useCurrentPageStore } from '../stores/currentPage'
import { useErrorMessage } from '../errors'
import { useNotificationsStore } from '../stores/notifications'
import { isGuestId, linkBase, type GuestTree } from './guest'
import { createGuestSync, type GuestEditorContext } from './guestSync'
import { vRowKeys } from '../components/rowKeys'
import GuestTreeList from './GuestTreeList.vue'
import { isFolder } from '../tree/treeModel'

/**
 * A share link once it is open (run 2.4, decision 7), `/s/{linkId}/{pageId}`, for someone who may have no account: the
 * page's title, the pages below the link's page as a small tree, and the editor, read-only for a view link. Nothing else of
 * the app: no sidebar, search, tags, favourites, history, backlinks or sharing. It works on the link's cookie, which
 * `/s#<token>` gave the browser. When the link stops working (revoked, expired, its maker lost the role, its page went to
 * the trash or out of the notebook) the page closes and says so.
 */
const { t } = useI18n()
const message = useErrorMessage()
const route = useRoute()
const router = useRouter()
const current = useCurrentPageStore()
const notifications = useNotificationsStore()

const linkId = String(route.params.linkId ?? '')
const valid = isGuestId(linkId)
const base = valid ? linkBase(linkId) : ''

const tree = ref<GuestTree | null>(null)
/** `ended`: the link no longer works for this browser. `failed`: the tree could not be read now, with a retry. */
const ended = ref(!valid)
const failure = ref<string | null>(null)

const root = computed(() => tree.value?.pages.find((page) => page.parentId === null) ?? null)
const pageId = computed(() => {
  const asked = route.params.pageId
  return typeof asked === 'string' && asked ? asked.toLowerCase() : (root.value?.id ?? null)
})
const page = computed(() => tree.value?.pages.find((p) => p.id === pageId.value) ?? null)
/** A folder (run 2.10c) has no text: the list beside it is what there is. */
const folder = computed(() => isFolder(page.value))
const folderIsEmpty = computed(
  () => !tree.value?.pages.some((each) => each.parentId === page.value?.id),
)
const pageIds = computed(() => tree.value?.pages.map((p) => p.id) ?? [])
const editable = computed(() => tree.value?.role === 'editor')

/**
 * Reads the subtree; true when it was read. A refused read means the link no longer works here; nothing else ends it.
 * Only the first read shows a failure (with a retry): a read again in the background that fails, as on a phone that lost
 * its signal for a moment, leaves the page as it is, and the next sign asks again.
 */
async function load(): Promise<boolean> {
  if (!valid) return false
  const first = tree.value === null
  if (first) failure.value = null
  try {
    tree.value = await api<GuestTree>('GET', `${base}/tree`)
    failure.value = null
    return true
  } catch (caught) {
    const code = caught instanceof ApiError ? caught.code : 'unknown'
    if (
      caught instanceof ApiError &&
      (caught.status === 401 || caught.status === 403 || caught.status === 404)
    )
      end()
    else if (first)
      failure.value = message(
        code,
        caught instanceof ApiError ? caught.retryAfterSeconds : undefined,
      )
    return false
  }
}

/** The link no longer works: the page closes and nothing more is asked. */
function end() {
  ended.value = true
  tree.value = null
  sync?.destroy()
}

/** Something on the socket said a page or the link may have ended: the subtree, read again, says which. */
let checking: Promise<boolean> | null = null
function check(): Promise<boolean> {
  checking ??= load().finally(() => (checking = null))
  return checking
}

/**
 * The socket keeps being refused while the link itself works: most often the link is open in more tabs than the server
 * takes for one browser (5), which a refused upgrade does not say. Cleared when the socket opens.
 */
const connectTrouble = ref(false)

// One socket for the view's life, whichever page of the link is open.
const sync = valid
  ? createGuestSync(linkId, {
      onEnded: end,
      onConnectFailing: () =>
        void check().then((works) => {
          if (works && !ended.value) connectTrouble.value = true
        }),
      onPageChange: (_, state) => {
        if (state?.state === 'missing') void check()
      },
      onError: (code) => notifications.post({ type: 'error', code }),
      // A guest has no copy on the device to keep them in: they are told, so they can type it again.
      onEditsLost: () => notifications.post({ type: 'error', code: 'guest_edits_lost' }),
    })
  : null
void load()

/** The pages a link in the text pointed to that the subtree did not have: each is looked for once. */
const lookedFor = new Set<string>()

/** What the editor is given, once: the subtree's pages are changed in it, not replaced, as the editor keeps it. */
const context: GuestEditorContext | null = sync
  ? reactive({
      sync,
      base,
      pageIds: [] as string[],
      iconOf: (id: string) => tree.value?.pages.find((p) => p.id === id)?.icon,
      openPage: (id: string, newTab: boolean) => {
        const target = { name: 'linkPage', params: { linkId, pageId: id } }
        if (newTab) window.open(router.resolve(target).href, '_blank', 'noopener,noreferrer')
        else void router.push(target)
      },
      // A page made in the subtree after it was read: the subtree is read again, once for each page asked about.
      lookFor: async (id: string) => {
        if (pageIds.value.includes(id) || lookedFor.has(id)) return
        lookedFor.add(id)
        await check()
      },
    })
  : null
watch(pageIds, (ids) => {
  if (context) context.pageIds = ids
})

/** Who else has the page open (run 2.7): a guest is told that someone is there, never who. */
const alsoHere = shallowRef<readonly Person[]>([])

const connected = computed(() => sync?.connection === 'open')
// Back after the socket was gone: what changed meanwhile (pages made, moved or trashed) is read again.
let wasOpen = false
watch(connected, (open) => {
  if (!open) return
  connectTrouble.value = false
  if (wasOpen) void check()
  wasOpen = true
})

// The tab's title names the page (useDocumentTitle reads it), or the link that ended.
watchEffect(() => {
  if (ended.value) current.show(linkId, '', true)
  else if (page.value) current.show(page.value.id, page.value.title, false)
})

/** Edits the server has not confirmed yet: there is no copy on the device, so leaving now would lose them. */
function warnBeforeUnload(event: BeforeUnloadEvent) {
  if (Object.values(sync?.pages ?? {}).some((p) => p?.unsent)) event.preventDefault()
}
window.addEventListener('beforeunload', warnBeforeUnload)

// The open page is said in words when it changes, for whoever does not see the tree.
const heading = ref<HTMLElement | null>(null)
watch(pageId, () => heading.value?.focus())

onBeforeUnmount(() => {
  window.removeEventListener('beforeunload', warnBeforeUnload)
  sync?.destroy()
  current.clear()
})
</script>

<template>
  <main
    v-if="ended"
    class="mx-auto flex min-h-screen w-full max-w-md flex-col justify-center gap-space-xl p-margin md:p-margin-desktop"
    data-testid="guest-ended"
  >
    <header class="flex flex-col gap-space-sm">
      <p class="text-label-md text-on-surface-variant">{{ t('app.name') }}</p>
      <h1 class="text-headline-xl-mobile md:text-headline-xl">{{ t('guest.endedTitle') }}</h1>
      <p class="text-body-lg text-on-surface-variant">{{ t('guest.ended') }}</p>
    </header>
    <footer><LanguageSwitch /></footer>
  </main>

  <div v-else class="flex min-h-screen flex-col md:flex-row" data-testid="guest-view">
    <nav
      v-if="tree && tree.pages.length > 1"
      class="flex flex-col gap-space-sm border-b border-border-subtle p-space-md md:w-64 md:shrink-0 md:border-e md:border-b-0"
      :aria-label="t('guest.pages')"
    >
      <p class="px-space-sm text-label-md text-on-surface-variant">{{ t('guest.pages') }}</p>
      <GuestTreeList
        v-row-keys
        :pages="tree.pages"
        :parent-id="null"
        :link-id="linkId"
        :current-id="pageId ?? ''"
      />
    </nav>

    <main
      class="mx-auto flex w-full max-w-3xl flex-1 flex-col gap-space-lg p-margin md:p-margin-desktop"
    >
      <p class="text-label-md text-on-surface-variant">{{ t('app.name') }}</p>

      <div
        v-if="failure"
        role="alert"
        class="flex flex-col items-start gap-space-sm text-body-lg"
        data-testid="guest-failure"
      >
        <p>{{ failure }}</p>
        <AppButton @click="load">{{ t('guest.retry') }}</AppButton>
      </div>
      <p v-else-if="!tree" role="status" class="text-body-lg">{{ t('guest.loading') }}</p>

      <template v-else-if="page && context">
        <h1
          ref="heading"
          tabindex="-1"
          class="text-headline-xl-mobile focus-visible:outline-2 focus-visible:outline-primary md:text-headline-xl"
          data-testid="guest-title"
        >
          <PageIcon :icon="page.icon" :kind="page.kind" open class="me-space-xs" />{{
            page.title || t('tree.untitled')
          }}
        </h1>
        <p v-if="folder" class="text-body-lg text-on-surface-variant" data-testid="guest-folder">
          {{ folderIsEmpty ? t('guest.folderEmpty') : t('guest.folder') }}
        </p>
        <div v-else class="flex min-h-11 items-center justify-between gap-space-md md:min-h-9">
          <p class="text-body-sm text-on-surface-variant" data-testid="guest-role">
            {{ editable ? t('guest.canEdit') : t('guest.canView') }}
          </p>
          <PagePresence :people="alsoHere" seen-by-guest />
        </div>
        <p
          v-if="!folder && !connected && (editable || connectTrouble)"
          role="status"
          class="text-body-sm text-on-surface-variant"
          data-testid="guest-offline"
        >
          {{ connectTrouble ? t('guest.connectTrouble') : t('guest.notConnected') }}
        </p>
        <PageEditor
          v-if="!folder"
          :key="page.id"
          :page-id="page.id"
          :read-only="!editable"
          :guest="context"
          @presence="alsoHere = $event"
        />
      </template>

      <section v-else class="flex flex-col gap-space-sm" data-testid="guest-not-in-link">
        <h1 class="text-headline-xl-mobile md:text-headline-xl">{{ t('guest.notInLinkTitle') }}</h1>
        <p class="text-body-lg text-on-surface-variant">{{ t('guest.notInLink') }}</p>
      </section>

      <footer class="mt-auto pt-space-lg"><LanguageSwitch /></footer>
    </main>
    <NoticeToaster />
  </div>
</template>
