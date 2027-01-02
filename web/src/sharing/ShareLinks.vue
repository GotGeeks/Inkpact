<script setup lang="ts">
import { computed, nextTick, onMounted, reactive, ref, useTemplateRef, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { api, ApiError } from '../api'
import AppButton from '../components/AppButton.vue'
import SubmitButton from '../components/SubmitButton.vue'
import TextField from '../components/TextField.vue'
import { useKeepFresh } from '../composables/keepFresh'
import { useErrorMessage } from '../errors'
import { useSharedStore } from '../stores/shared'
import { useTreeStore } from '../stores/tree'
import {
  dateValue,
  endOfDay,
  linkHere,
  MAX_LINK_DAYS,
  MIN_LINK_PASSWORD,
  type CreatedLink,
  type PageLink,
} from './links'
import type { ShareRole } from './shares'

/**
 * The share dialog's links (run 2.4, decision 8): a link to the page for someone without an account, view only or edit,
 * with an end date and a password if wanted. Its address is shown once, to copy; the server keeps only its token's hash.
 * Below it the links of this page and of the pages above it; a link of this page can be revoked, after a confirmation.
 * A link never changes: to give it another role, end or password, revoke it and make another.
 *
 * The dialog mounts it per page (keyed by the page), so nothing of one page's links shows on another.
 */
const props = defineProps<{ pageId: string }>()
const emit = defineEmits<{ close: [] }>()

const { t, locale } = useI18n()
const message = useErrorMessage()
const tree = useTreeStore()
const sharedStore = useSharedStore()
const codeOf = (error: unknown) => (error instanceof ApiError ? error.code : 'unknown')
const base = () => `/api/pages/${encodeURIComponent(props.pageId)}/links`

const dateFormat = computed(() => new Intl.DateTimeFormat(locale.value, { dateStyle: 'medium' }))
const day = (iso: string) => dateFormat.value.format(new Date(iso))
const minPassword = computed(() => new Intl.NumberFormat(locale.value).format(MIN_LINK_PASSWORD))
const titleOf = (id: string) => tree.byId.get(id)?.title || t('tree.untitled')

// The keys written out, so the lint rule that finds unused translations can see them.
const roleName = (role: ShareRole) =>
  role === 'editor' ? t('sharing.editor') : t('sharing.viewer')
const passwordText = (link: PageLink) =>
  link.hasPassword ? t('sharing.links.withPassword') : t('sharing.links.noPassword')
function endText(link: PageLink) {
  if (!link.expiresAt) return t('sharing.links.noEnd')
  return new Date(link.expiresAt).getTime() <= Date.now()
    ? t('sharing.links.ended', { date: day(link.expiresAt) })
    : t('sharing.links.endsOn', { date: day(link.expiresAt) })
}

// ---- making a link ------------------------------------------------------------------------------------------------------

const today = new Date()
const firstDay = dateValue(today)
const lastDay = dateValue(
  new Date(today.getFullYear(), today.getMonth(), today.getDate() + MAX_LINK_DAYS),
)

const form = reactive<{ role: ShareRole; ends: string; password: string }>({
  role: 'viewer',
  ends: '',
  password: '',
})
const fieldErrors = reactive<{ role?: string; expiresAt?: string; password?: string }>({})
const formError = ref<string | null>(null)
const creating = ref(false)
/** The link just made: its address is shown once, until the next one or until it is revoked. */
const created = ref<CreatedLink | null>(null)
const copied = ref<'yes' | 'no' | null>(null)
const linkField = useTemplateRef<HTMLElement>('linkField')

function clearFieldErrors() {
  delete fieldErrors.role
  delete fieldErrors.expiresAt
  delete fieldErrors.password
}

async function create() {
  if (creating.value) return
  formError.value = null
  done.value = null
  listError.value = null
  clearFieldErrors()
  // A day typed that the browser cannot read leaves the field's value empty (Firefox and Safari let one be typed): sent
  // as it is, it would make a link without an end that was meant to have one.
  const endsField = document.getElementById('link-ends') as HTMLInputElement | null
  const expiresAt = form.ends ? endOfDay(form.ends) : null
  if (endsField?.validity.badInput || (form.ends && !expiresAt)) {
    fieldErrors.expiresAt = message('link_expiry_invalid')
    endsField?.focus()
    return
  }
  creating.value = true
  try {
    const answer = await api<CreatedLink>('POST', base(), {
      role: form.role,
      expiresAt,
      password: form.password || null,
    })
    // The link that was shown goes only now: a refused second link keeps the first one's address to copy.
    created.value = { ...answer, url: linkHere(answer.url) }
    copied.value = null
    form.ends = ''
    form.password = ''
    await nextTick()
    linkField.value?.querySelector('input')?.select()
    linkField.value?.querySelector('input')?.focus()
  } catch (error) {
    const field = error instanceof ApiError ? error.field : undefined
    const text = message(
      codeOf(error),
      error instanceof ApiError ? error.retryAfterSeconds : undefined,
    )
    if (field === 'role' || field === 'expiresAt' || field === 'password') fieldErrors[field] = text
    else formError.value = text
  } finally {
    creating.value = false
  }
  await load()
}

async function copy() {
  if (!created.value) return
  try {
    await navigator.clipboard.writeText(created.value.url)
    copied.value = 'yes'
  } catch {
    // No clipboard (an insecure origin, or the browser said no): the link is selected in its field to copy by hand.
    copied.value = 'no'
    linkField.value?.querySelector('input')?.select()
  }
}

// ---- the links ----------------------------------------------------------------------------------------------------------

const links = ref<PageLink[] | null>(null)
const loadError = ref(false)
const busy = ref(false)
const confirming = ref<string | null>(null)
const done = ref<string | null>(null)
const listError = ref<string | null>(null)
const listHeading = useTemplateRef<HTMLElement>('listHeading')

/** Counts the reads, so that only the newest answer is shown. */
let reads = 0

async function load(quiet = false): Promise<boolean> {
  const mine = ++reads
  if (!quiet) loadError.value = false
  try {
    const list = await api<PageLink[]>('GET', base())
    if (mine !== reads) return true
    links.value = list
    loadError.value = false
    if (!list.some((link) => link.id === confirming.value)) confirming.value = null
    return true
  } catch {
    if (mine !== reads) return true
    if (!quiet) loadError.value = true
    return false
  }
}

onMounted(() => void load())

// Made or revoked by someone else, or on another device. A read for that leaves the list as it is when it fails.
const fresh = useKeepFresh(() => load(true))
watch(() => sharedStore.changes, fresh.ask)

async function ask(linkId: string) {
  done.value = null
  listError.value = null
  confirming.value = linkId
  await nextTick()
  document.getElementById(`link-confirm-${linkId}`)?.focus()
}

async function cancel() {
  const linkId = confirming.value
  confirming.value = null
  await nextTick()
  document.getElementById(`link-revoke-${linkId}`)?.focus()
}

async function revoke(link: PageLink) {
  if (busy.value) return
  busy.value = true
  listError.value = null
  try {
    await api('DELETE', `${base()}/${encodeURIComponent(link.id)}`)
    done.value = t('sharing.links.revoked')
  } catch (error) {
    const code = codeOf(error)
    // Revoked by someone else meanwhile: the list is read again and no longer has it.
    if (code === 'link_not_found') done.value = t('sharing.links.alreadyGone')
    else listError.value = message(code)
  } finally {
    busy.value = false
  }
  if (created.value?.id === link.id && done.value) created.value = null
  confirming.value = null
  await load()
  // The row that had the focus is gone: the list's heading takes it, rather than the page behind.
  await nextTick()
  listHeading.value?.focus()
}

const row = 'flex flex-col gap-space-xs border-b border-border-subtle py-space-md last:border-b-0'
</script>

<template>
  <section
    class="flex flex-col gap-space-md border-t border-border-subtle pt-space-md"
    aria-labelledby="share-links"
    data-testid="share-links"
  >
    <h3 id="share-links" class="text-label-md">{{ t('sharing.links.heading') }}</h3>
    <p class="text-body-sm text-on-surface-variant">{{ t('sharing.links.description') }}</p>

    <form
      class="flex flex-col gap-space-md"
      novalidate
      aria-labelledby="link-make"
      @submit.prevent="create"
    >
      <h4 id="link-make" class="text-label-md">{{ t('sharing.links.makeHeading') }}</h4>
      <p v-if="formError" role="alert" class="text-body-sm text-error">{{ formError }}</p>
      <fieldset
        class="flex flex-col gap-space-xs"
        :aria-describedby="fieldErrors.role ? 'link-role-error' : undefined"
      >
        <legend class="mb-space-sm text-label-md text-on-surface-variant">
          {{ t('sharing.links.role') }}
        </legend>
        <label class="flex min-h-11 items-center gap-space-sm text-body-lg md:min-h-9">
          <input
            v-model="form.role"
            type="radio"
            name="link-role"
            value="viewer"
            class="size-5 shrink-0 accent-primary focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-primary"
          />
          {{ t('sharing.viewerChoice') }}
        </label>
        <label class="flex min-h-11 items-center gap-space-sm text-body-lg md:min-h-9">
          <input
            v-model="form.role"
            type="radio"
            name="link-role"
            value="editor"
            class="size-5 shrink-0 accent-primary focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-primary"
          />
          {{ t('sharing.editorChoice') }}
        </label>
        <p v-if="fieldErrors.role" id="link-role-error" class="text-body-sm text-error">
          {{ fieldErrors.role }}
        </p>
      </fieldset>
      <TextField
        id="link-ends"
        v-model="form.ends"
        type="date"
        :min="firstDay"
        :max="lastDay"
        :label="t('sharing.links.ends')"
        :hint="t('sharing.links.endsHint')"
        :error="fieldErrors.expiresAt"
      />
      <TextField
        id="link-password"
        v-model="form.password"
        type="password"
        autocomplete="new-password"
        :label="t('sharing.links.password')"
        :hint="t('sharing.links.passwordHint', { min: minPassword })"
        :error="fieldErrors.password"
      />
      <SubmitButton class="self-start" :busy="creating" data-testid="link-make">
        {{ t('sharing.links.make') }}
      </SubmitButton>
    </form>

    <div
      v-if="created"
      class="flex flex-col gap-space-sm rounded border border-border-subtle p-space-md"
      data-testid="link-created"
    >
      <div ref="linkField">
        <TextField
          id="link-address"
          :model-value="created.url"
          :label="t('sharing.links.address')"
          readonly
        />
      </div>
      <p class="text-body-sm text-on-surface-variant">{{ t('sharing.links.addressNote') }}</p>
      <div class="flex flex-wrap items-center gap-space-md">
        <AppButton variant="primary" data-testid="link-copy" @click="copy">
          {{ t('sharing.links.copy') }}
        </AppButton>
        <p v-if="copied" role="status" class="text-body-sm" data-testid="link-copied">
          {{ copied === 'yes' ? t('sharing.links.copied') : t('sharing.links.copyByHand') }}
        </p>
      </div>
    </div>

    <div class="flex flex-col gap-space-sm">
      <h4
        ref="listHeading"
        tabindex="-1"
        class="text-label-md focus-visible:outline-2 focus-visible:outline-primary"
      >
        {{ t('sharing.links.listHeading') }}
      </h4>
      <div
        v-if="loadError"
        role="alert"
        class="flex flex-col items-start gap-space-sm text-body-sm"
      >
        <p>{{ t('sharing.links.loadFailed') }}</p>
        <AppButton @click="load()">{{ t('sharing.retry') }}</AppButton>
      </div>
      <p v-else-if="!links" role="status" class="text-body-sm">{{ t('sharing.loading') }}</p>
      <template v-else>
        <p v-if="done" role="status" class="text-body-sm" data-testid="link-done">{{ done }}</p>
        <p v-if="listError" role="alert" class="text-body-sm text-error">{{ listError }}</p>
        <p v-if="links.length === 0" class="text-body-sm text-on-surface-variant">
          {{ t('sharing.links.empty') }}
        </p>
        <ul v-else class="flex flex-col">
          <li v-for="link in links" :key="link.id" :class="row" data-testid="link-row">
            <p class="text-body-lg">{{ roleName(link.role) }}</p>
            <p class="text-body-sm text-on-surface-variant">
              {{ t('sharing.links.details', { password: passwordText(link), end: endText(link) }) }}
            </p>
            <p class="text-body-sm text-on-surface-variant">
              {{ t('sharing.links.madeBy', { name: link.createdBy, date: day(link.createdAt) }) }}
            </p>
            <p v-if="!link.counts" class="text-body-sm text-on-surface-variant">
              <span
                class="me-space-xs rounded-sm bg-surface-container-high px-space-xs text-label-xs"
                data-testid="link-inactive"
                >{{ t('sharing.inactive') }}</span
              >
              {{ t('sharing.links.inactiveHint') }}
            </p>

            <template v-if="link.inherited">
              <p class="text-body-sm text-on-surface-variant">
                {{ t('sharing.from', { title: titleOf(link.pageId) }) }}
                {{ t('sharing.links.fromHint') }}
              </p>
              <RouterLink
                :to="{ name: 'page', params: { pageId: link.pageId } }"
                class="self-start text-body-sm text-primary underline focus-visible:outline-2 focus-visible:outline-primary"
                data-testid="link-parent-link"
                @click="emit('close')"
              >
                {{ t('sharing.openParent', { title: titleOf(link.pageId) }) }}
              </RouterLink>
            </template>
            <AppButton
              v-else-if="confirming !== link.id"
              :id="`link-revoke-${link.id}`"
              class="self-start"
              :disabled="busy"
              :aria-label="
                t('sharing.links.revokeFor', {
                  role: roleName(link.role),
                  date: day(link.createdAt),
                })
              "
              data-testid="link-revoke"
              @click="ask(link.id)"
            >
              {{ t('sharing.links.revoke') }}
            </AppButton>
            <div
              v-if="confirming === link.id"
              role="group"
              :aria-labelledby="`link-confirm-${link.id}`"
              class="flex flex-col gap-space-sm"
            >
              <p
                :id="`link-confirm-${link.id}`"
                tabindex="-1"
                class="text-body-sm focus-visible:outline-2 focus-visible:outline-primary"
              >
                {{ t('sharing.links.confirmRevoke') }}
              </p>
              <div class="flex flex-wrap gap-space-sm">
                <AppButton
                  variant="primary"
                  :disabled="busy"
                  data-testid="link-confirm-revoke"
                  @click="revoke(link)"
                >
                  {{ t('sharing.links.revoke') }}
                </AppButton>
                <AppButton :disabled="busy" @click="cancel">{{ t('sharing.cancel') }}</AppButton>
              </div>
            </div>
          </li>
        </ul>
      </template>
    </div>
  </section>
</template>
