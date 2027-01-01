<script setup lang="ts">
import {
  DialogContent,
  DialogDescription,
  DialogPortal,
  DialogRoot,
  DialogTitle,
  DropdownMenuContent,
  DropdownMenuPortal,
  DropdownMenuRadioGroup,
  DropdownMenuRadioItem,
  DropdownMenuRoot,
  DropdownMenuTrigger,
} from 'reka-ui'
import { computed, nextTick, reactive, ref, useTemplateRef, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { api, ApiError } from '../api'
import AppButton from '../components/AppButton.vue'
import AppIcon from '../components/AppIcon.vue'
import DialogBackdrop from '../components/DialogBackdrop.vue'
import SubmitButton from '../components/SubmitButton.vue'
import TextField from '../components/TextField.vue'
import { useErrorMessage } from '../errors'
import { useTreeStore } from '../stores/tree'
import ShareLinks from './ShareLinks.vue'
import type { PageShare, ShareRole } from './shares'

/**
 * Sharing one page with people who have an account (run 2.3), for the members of its workspace who are editor or owner.
 * It lists who has the page, also through a page above it, adds a person by address with a role, changes a role and takes
 * a share away, the removal behind a confirmation in the row. A share on a page above is changed on that page: its row
 * says so and links there. A share that stopped counting (whoever made it lost the role) can be made active again.
 * Below the people, the page's links for people without an account (`ShareLinks`, run 2.4).
 */
const props = defineProps<{ pageId: string | null }>()
/** `closed`: the dialog is gone from the screen. Prevent it to give the focus a place other than where it was. */
const emit = defineEmits<{ close: []; closed: [event: Event] }>()

const { t } = useI18n()
const message = useErrorMessage()
const tree = useTreeStore()
const codeOf = (error: unknown) => (error instanceof ApiError ? error.code : 'unknown')
const base = (pageId: string) => `/api/pages/${encodeURIComponent(pageId)}/shares`

const pageTitle = computed(
  () => (props.pageId ? tree.byId.get(props.pageId)?.title : '') || t('tree.untitled'),
)
const titleOf = (id: string) => tree.byId.get(id)?.title || t('tree.untitled')

// The keys written out, so the lint rule that finds unused translations can see them.
const roleName = (role: ShareRole) =>
  role === 'editor' ? t('sharing.editor') : t('sharing.viewer')

const shares = ref<PageShare[] | null>(null)
const loadError = ref(false)
const busy = ref(false)
const confirming = ref<string | null>(null)
const done = ref<string | null>(null)
const actionError = ref<string | null>(null)
const form = reactive<{ email: string; role: ShareRole }>({ email: '', role: 'viewer' })
const fieldErrors = reactive<{ email?: string; role?: string }>({})
const listHeading = useTemplateRef<HTMLElement>('listHeading')

/** Counts the reads, so that only the newest answer is shown; a page that opens (or closes) the dialog starts a new count. */
let reads = 0
/** Counts the pages the dialog was opened for: what a write did on the page before must not show on this one. */
let opened = 0

/** The newest answer wins: a read that was slow and is overtaken by a later one is dropped, as is one for another page. */
async function load() {
  const id = props.pageId
  if (!id) return
  const mine = ++reads
  loadError.value = false
  try {
    const list = await api<PageShare[]>('GET', base(id))
    if (mine === reads) shares.value = list
  } catch {
    if (mine === reads) loadError.value = true
  }
}

function reset() {
  opened++
  reads++
  shares.value = null
  loadError.value = false
  busy.value = false
  confirming.value = null
  done.value = null
  actionError.value = null
  form.email = ''
  form.role = 'viewer'
  delete fieldErrors.email
  delete fieldErrors.role
}

watch(
  () => props.pageId,
  (id) => {
    reset()
    if (id) void load()
  },
  { immediate: true },
)

/** Sharing with the same address again is how a role changes and how a share that stopped counting counts again. */
async function put(share: { email: string; role: ShareRole }) {
  const id = props.pageId
  if (!id) throw new Error('no page')
  return api<PageShare>('POST', base(id), { email: share.email, role: share.role })
}

async function add() {
  if (busy.value || !props.pageId) return
  const page = opened
  busy.value = true
  done.value = null
  actionError.value = null
  delete fieldErrors.email
  delete fieldErrors.role
  try {
    const answer = await put({ email: form.email.trim(), role: form.role })
    if (page !== opened) return
    done.value = t('sharing.shared', { name: answer.displayName })
    form.email = ''
  } catch (error) {
    if (page !== opened) return
    const field = error instanceof ApiError ? error.field : undefined
    const text = message(codeOf(error))
    if (field === 'email' || field === 'role') fieldErrors[field] = text
    else actionError.value = text
  } finally {
    if (page === opened) busy.value = false
  }
  await load()
}

async function changeRole(share: PageShare, role: unknown) {
  if (role === share.role || (role !== 'editor' && role !== 'viewer') || busy.value) return
  const page = opened
  busy.value = true
  done.value = null
  actionError.value = null
  try {
    await put({ email: share.email, role })
    if (page !== opened) return
    done.value =
      role === 'editor'
        ? t('sharing.nowEditor', { name: share.displayName })
        : t('sharing.nowViewer', { name: share.displayName })
  } catch (error) {
    if (page !== opened) return
    actionError.value = message(codeOf(error))
  } finally {
    if (page === opened) busy.value = false
  }
  // Read again either way: a refused change puts the menu back on the role the person has.
  await load()
}

async function makeActive(share: PageShare) {
  if (busy.value) return
  const page = opened
  busy.value = true
  done.value = null
  actionError.value = null
  try {
    await put({ email: share.email, role: share.role })
    if (page !== opened) return
    done.value = t('sharing.madeActive', { name: share.displayName })
  } catch (error) {
    if (page !== opened) return
    actionError.value = message(codeOf(error))
  } finally {
    if (page === opened) busy.value = false
  }
  await load()
}

async function ask(shareId: string) {
  done.value = null
  actionError.value = null
  confirming.value = shareId
  await nextTick()
  document.getElementById(`share-confirm-${shareId}`)?.focus()
}

async function cancel() {
  const shareId = confirming.value
  confirming.value = null
  await nextTick()
  document.getElementById(`share-remove-${shareId}`)?.focus()
}

async function remove(share: PageShare) {
  const id = props.pageId
  if (!id || busy.value) return
  const page = opened
  busy.value = true
  actionError.value = null
  try {
    await api('DELETE', `${base(id)}/${encodeURIComponent(share.id)}`)
    if (page !== opened) return
    done.value = t('sharing.removed', { name: share.displayName })
  } catch (error) {
    if (page !== opened) return
    const code = codeOf(error)
    if (code === 'share_not_found') done.value = t('sharing.alreadyGone')
    else actionError.value = message(code)
  } finally {
    if (page === opened) busy.value = false
  }
  confirming.value = null
  await load()
  // The row that had the focus is gone: the list's heading takes it, rather than the page behind.
  await nextTick()
  listHeading.value?.focus()
}

const row = 'flex flex-col gap-space-xs border-b border-border-subtle py-space-md last:border-b-0'
const menuItem =
  'flex min-h-11 cursor-pointer items-center gap-space-sm rounded px-space-md text-body-sm outline-none data-[highlighted]:bg-surface-container-high md:min-h-8'
</script>

<template>
  <DialogRoot :open="pageId !== null" @update:open="(open: boolean) => !open && emit('close')">
    <DialogPortal>
      <DialogBackdrop />
      <DialogContent
        class="fixed start-1/2 top-1/2 z-50 flex max-h-[85dvh] w-[min(32rem,calc(100vw-2rem))] -translate-x-1/2 -translate-y-1/2 flex-col gap-space-md scroll-p-space-sm overflow-y-auto rounded-lg border border-border-subtle bg-surface-panel p-space-lg text-on-surface shadow-lg"
        data-testid="share-dialog"
        @close-auto-focus="emit('closed', $event)"
      >
        <DialogTitle class="text-headline-sm">{{
          t('sharing.title', { title: pageTitle })
        }}</DialogTitle>
        <DialogDescription class="text-body-sm text-on-surface-variant">{{
          t('sharing.description')
        }}</DialogDescription>

        <form class="flex flex-col gap-space-md" novalidate @submit.prevent="add">
          <h3 class="text-label-md">{{ t('sharing.addHeading') }}</h3>
          <TextField
            id="share-address"
            v-model="form.email"
            type="email"
            autocomplete="off"
            :label="t('fields.email')"
            :error="fieldErrors.email"
            required
          />
          <fieldset
            class="flex flex-col gap-space-xs"
            :aria-describedby="fieldErrors.role ? 'share-role-error' : undefined"
          >
            <legend class="mb-space-sm text-label-md text-on-surface-variant">
              {{ t('sharing.role') }}
            </legend>
            <label class="flex min-h-11 items-center gap-space-sm text-body-lg md:min-h-9">
              <input
                v-model="form.role"
                type="radio"
                name="share-role"
                value="viewer"
                class="size-5 shrink-0 accent-primary focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-primary"
              />
              {{ t('sharing.viewerChoice') }}
            </label>
            <label class="flex min-h-11 items-center gap-space-sm text-body-lg md:min-h-9">
              <input
                v-model="form.role"
                type="radio"
                name="share-role"
                value="editor"
                class="size-5 shrink-0 accent-primary focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-primary"
              />
              {{ t('sharing.editorChoice') }}
            </label>
            <p v-if="fieldErrors.role" id="share-role-error" class="text-body-sm text-error">
              {{ fieldErrors.role }}
            </p>
          </fieldset>
          <SubmitButton class="self-start" :busy="busy" data-testid="share-add">
            {{ t('sharing.add') }}
          </SubmitButton>
        </form>

        <p v-if="done" role="status" class="text-body-sm" data-testid="share-done">{{ done }}</p>
        <p v-if="actionError" role="alert" class="text-body-sm text-error">{{ actionError }}</p>

        <section class="flex flex-col gap-space-sm" aria-labelledby="share-people">
          <h3
            id="share-people"
            ref="listHeading"
            tabindex="-1"
            class="text-label-md focus-visible:outline-2 focus-visible:outline-primary"
          >
            {{ t('sharing.listHeading') }}
          </h3>

          <div
            v-if="loadError"
            role="alert"
            class="flex flex-col items-start gap-space-sm text-body-sm"
          >
            <p>{{ t('sharing.loadFailed') }}</p>
            <AppButton @click="load">{{ t('sharing.retry') }}</AppButton>
          </div>
          <p v-else-if="!shares" role="status" class="text-body-sm">{{ t('sharing.loading') }}</p>
          <p v-else-if="shares.length === 0" class="text-body-sm text-on-surface-variant">
            {{ t('sharing.empty') }}
          </p>
          <ul v-else class="flex flex-col">
            <li v-for="share in shares" :key="share.id" :class="row" data-testid="share-row">
              <p class="text-body-lg">{{ share.displayName }}</p>
              <p class="text-body-sm text-on-surface-variant">{{ share.email }}</p>
              <p class="text-body-sm text-on-surface-variant">{{ roleName(share.role) }}</p>
              <p v-if="!share.counts" class="text-body-sm text-on-surface-variant">
                <span
                  class="me-space-xs rounded-sm bg-surface-container-high px-space-xs text-label-xs"
                  data-testid="share-inactive"
                  >{{ t('sharing.inactive') }}</span
                >
                {{ t('sharing.inactiveHint') }}
              </p>

              <template v-if="share.inherited">
                <p class="text-body-sm text-on-surface-variant">
                  {{ t('sharing.from', { title: titleOf(share.pageId) }) }}
                  {{ t('sharing.fromHint') }}
                </p>
                <RouterLink
                  :to="{ name: 'page', params: { pageId: share.pageId } }"
                  class="self-start text-body-sm text-primary underline focus-visible:outline-2 focus-visible:outline-primary"
                  data-testid="share-parent-link"
                  @click="emit('close')"
                >
                  {{ t('sharing.openParent', { title: titleOf(share.pageId) }) }}
                </RouterLink>
              </template>
              <div v-else class="flex flex-wrap items-center gap-space-sm">
                <DropdownMenuRoot>
                  <DropdownMenuTrigger as-child>
                    <AppButton :disabled="busy" data-testid="share-role">
                      <!-- Named by what it shows too: "Role of Anna Can view". -->
                      <span class="sr-only">{{
                        t('sharing.roleFor', { name: share.displayName })
                      }}</span>
                      {{ roleName(share.role) }}
                      <AppIcon name="chevron" class="shrink-0 rotate-90 text-on-surface-variant" />
                    </AppButton>
                  </DropdownMenuTrigger>
                  <DropdownMenuPortal>
                    <DropdownMenuContent
                      side="bottom"
                      align="start"
                      :side-offset="4"
                      class="z-60 min-w-48 rounded-md border border-border-subtle bg-surface-elevated p-space-xs text-on-surface shadow-lg"
                    >
                      <DropdownMenuRadioGroup
                        :model-value="share.role"
                        @update:model-value="changeRole(share, $event)"
                      >
                        <DropdownMenuRadioItem
                          v-for="choice in ['editor', 'viewer'] as const"
                          :key="choice"
                          :value="choice"
                          :class="menuItem"
                        >
                          <span class="flex-1">{{ roleName(choice) }}</span>
                          <AppIcon
                            v-if="choice === share.role"
                            name="check"
                            class="shrink-0 text-primary"
                          />
                        </DropdownMenuRadioItem>
                      </DropdownMenuRadioGroup>
                    </DropdownMenuContent>
                  </DropdownMenuPortal>
                </DropdownMenuRoot>
                <AppButton
                  v-if="!share.counts"
                  :disabled="busy"
                  data-testid="share-activate"
                  @click="makeActive(share)"
                >
                  {{ t('sharing.makeActive') }}
                </AppButton>
                <AppButton
                  v-if="confirming !== share.id"
                  :id="`share-remove-${share.id}`"
                  :disabled="busy"
                  :aria-label="t('sharing.removeFor', { name: share.displayName })"
                  data-testid="share-remove"
                  @click="ask(share.id)"
                >
                  {{ t('sharing.remove') }}
                </AppButton>
              </div>
              <div
                v-if="confirming === share.id"
                role="group"
                :aria-labelledby="`share-confirm-${share.id}`"
                class="flex flex-col gap-space-sm"
              >
                <p
                  :id="`share-confirm-${share.id}`"
                  tabindex="-1"
                  class="text-body-sm focus-visible:outline-2 focus-visible:outline-primary"
                >
                  {{ t('sharing.confirmRemove', { name: share.displayName }) }}
                </p>
                <div class="flex flex-wrap gap-space-sm">
                  <AppButton
                    variant="primary"
                    :disabled="busy"
                    data-testid="share-confirm-remove"
                    @click="remove(share)"
                  >
                    {{ t('sharing.remove') }}
                  </AppButton>
                  <AppButton :disabled="busy" @click="cancel">{{ t('sharing.cancel') }}</AppButton>
                </div>
              </div>
            </li>
          </ul>
        </section>

        <ShareLinks v-if="pageId" :key="pageId" :page-id="pageId" @close="emit('close')" />

        <div class="flex justify-end">
          <AppButton @click="emit('close')">{{ t('sharing.close') }}</AppButton>
        </div>
      </DialogContent>
    </DialogPortal>
  </DialogRoot>
</template>
