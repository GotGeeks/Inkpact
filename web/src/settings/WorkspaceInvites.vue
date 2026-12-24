<script setup lang="ts">
import { computed, nextTick, onMounted, reactive, ref, useTemplateRef } from 'vue'
import { useI18n } from 'vue-i18n'
import { api, ApiError } from '../api'
import AppButton from '../components/AppButton.vue'
import SubmitButton from '../components/SubmitButton.vue'
import TextField from '../components/TextField.vue'
import { useErrorMessage } from '../errors'
import { useAuthStore } from '../stores/auth'
import type { CreatedInvite, InviteRole, OpenInvite } from './invites'

/**
 * Inviting people into the workspace (run 2.1), for its owner: an address and a role make a link, shown once, which
 * works once, for that address, for seven days. Below it the invites that are still open, each of which can be revoked.
 * Only the administrator can invite someone who has no account yet; the form says so to anyone else.
 */
const props = defineProps<{ workspaceId: string }>()

const { t, locale } = useI18n()
const message = useErrorMessage()
const auth = useAuthStore()
const codeOf = (error: unknown) => (error instanceof ApiError ? error.code : 'unknown')
const base = () => `/api/workspaces/${encodeURIComponent(props.workspaceId)}/invites`

const dateFormat = computed(
  () => new Intl.DateTimeFormat(locale.value, { dateStyle: 'medium', timeStyle: 'short' }),
)
const when = (iso: string) => dateFormat.value.format(new Date(iso))

// The keys written out, so the lint rule that finds unused translations can see them.
const roleName = (role: InviteRole) =>
  role === 'viewer' ? t('settings.invites.viewer') : t('settings.invites.editor')

// ---- making an invite ---------------------------------------------------------------------------------------------------

const form = reactive<{ email: string; role: InviteRole }>({ email: '', role: 'editor' })
const fieldErrors = reactive<{ email?: string; role?: string }>({})
const formError = ref<string | null>(null)
const creating = ref(false)
/** The link just made, with the address it is for: shown once, until the next one. */
const created = ref<(CreatedInvite & { email: string }) | null>(null)
const copied = ref<'yes' | 'no' | null>(null)
const linkField = useTemplateRef<HTMLElement>('linkField')

async function create() {
  if (creating.value) return
  creating.value = true
  formError.value = null
  delete fieldErrors.email
  delete fieldErrors.role
  try {
    const answer = await api<CreatedInvite>('POST', base(), { ...form })
    // The link that was shown goes only now: a refused second invite keeps the first one's link to copy.
    created.value = { ...answer, url: linkHere(answer.url), email: form.email.trim() }
    copied.value = null
    form.email = ''
    await nextTick()
    linkField.value?.querySelector('input')?.select()
    linkField.value?.querySelector('input')?.focus()
    await load()
  } catch (error) {
    const field = error instanceof ApiError ? error.field : undefined
    const text = message(
      codeOf(error),
      error instanceof ApiError ? error.retryAfterSeconds : undefined,
    )
    if (field === 'email' || field === 'role') fieldErrors[field] = text
    else formError.value = text
  } finally {
    creating.value = false
  }
}

/**
 * The link on the address this browser reached the app at. The server builds it from the request it saw, which behind a
 * proxy that rewrites the host (nginx's default) would be an address only the proxy can reach.
 */
function linkHere(url: string): string {
  try {
    return new URL(new URL(url).pathname, window.location.origin).href
  } catch {
    return url
  }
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

// ---- the open invites ---------------------------------------------------------------------------------------------------

const invites = ref<OpenInvite[] | null>(null)
const loadError = ref(false)
const revoking = ref<string | null>(null)
const listError = ref<string | null>(null)
const done = ref<string | null>(null)
const listHeading = useTemplateRef<HTMLElement>('listHeading')

async function load() {
  loadError.value = false
  try {
    invites.value = await api<OpenInvite[]>('GET', base())
  } catch {
    loadError.value = true
  }
}

onMounted(load)

async function revoke(invite: OpenInvite) {
  revoking.value = invite.id
  listError.value = null
  done.value = null
  try {
    await api('DELETE', `${base()}/${encodeURIComponent(invite.id)}`)
    done.value = t('settings.invites.revoked', { email: invite.email })
    if (created.value?.id === invite.id) created.value = null
  } catch (error) {
    const code = codeOf(error)
    // Taken or revoked meanwhile: the list is read again and no longer has it.
    if (code === 'invite_not_found') done.value = t('settings.invites.alreadyGone')
    else listError.value = message(code)
  } finally {
    revoking.value = null
  }
  await load()
  await nextTick()
  listHeading.value?.focus()
}

const row = 'flex flex-col gap-space-xs border-b border-border-subtle py-space-md last:border-b-0'
</script>

<template>
  <div class="flex flex-col gap-space-lg" data-testid="workspace-invites">
    <form
      class="flex flex-col gap-space-md"
      novalidate
      aria-labelledby="invite-someone"
      @submit.prevent="create"
    >
      <h3 id="invite-someone" class="text-label-md">{{ t('settings.invites.title') }}</h3>
      <p v-if="!auth.user?.isAdmin" class="text-body-sm text-on-surface-variant">
        {{ t('settings.invites.needsAdmin') }}
      </p>
      <p v-if="formError" role="alert" class="text-body-sm text-error">{{ formError }}</p>
      <TextField
        id="invite-address"
        v-model="form.email"
        type="email"
        autocomplete="off"
        :label="t('fields.email')"
        :error="fieldErrors.email"
        required
      />
      <fieldset
        class="flex flex-col gap-space-xs"
        :aria-describedby="fieldErrors.role ? 'invite-role-error' : undefined"
      >
        <legend class="mb-space-sm text-label-md text-on-surface-variant">
          {{ t('settings.invites.role') }}
        </legend>
        <label class="flex min-h-11 items-center gap-space-sm text-body-lg md:min-h-9">
          <input
            v-model="form.role"
            type="radio"
            name="invite-role"
            value="editor"
            class="size-11 accent-primary md:size-5"
          />
          {{ t('settings.invites.editorChoice') }}
        </label>
        <label class="flex min-h-11 items-center gap-space-sm text-body-lg md:min-h-9">
          <input
            v-model="form.role"
            type="radio"
            name="invite-role"
            value="viewer"
            class="size-11 accent-primary md:size-5"
          />
          {{ t('settings.invites.viewerChoice') }}
        </label>
        <p v-if="fieldErrors.role" id="invite-role-error" class="text-body-sm text-error">
          {{ fieldErrors.role }}
        </p>
      </fieldset>
      <SubmitButton class="self-start" :busy="creating">
        {{ t('settings.invites.create') }}
      </SubmitButton>
    </form>

    <div
      v-if="created"
      class="flex flex-col gap-space-sm rounded border border-border-subtle p-space-md"
      data-testid="invite-link"
    >
      <div ref="linkField">
        <TextField
          id="invite-link"
          :model-value="created.url"
          :label="t('settings.invites.link', { email: created.email })"
          readonly
        />
      </div>
      <p class="text-body-sm text-on-surface-variant">
        {{
          t('settings.invites.linkNote', { email: created.email, date: when(created.expiresAt) })
        }}
      </p>
      <div class="flex flex-wrap items-center gap-space-md">
        <AppButton variant="primary" @click="copy">{{ t('settings.invites.copy') }}</AppButton>
        <p v-if="copied" role="status" class="text-body-sm" data-testid="invite-copied">
          {{ copied === 'yes' ? t('settings.invites.copied') : t('settings.invites.copyByHand') }}
        </p>
      </div>
    </div>

    <div class="flex flex-col gap-space-sm" data-testid="open-invites">
      <h3
        ref="listHeading"
        tabindex="-1"
        class="text-label-md focus-visible:outline-2 focus-visible:outline-primary"
      >
        {{ t('settings.invites.open') }}
      </h3>
      <div
        v-if="loadError"
        role="alert"
        class="flex flex-col items-start gap-space-sm text-body-sm"
      >
        <p>{{ t('settings.invites.loadFailed') }}</p>
        <AppButton @click="load">{{ t('settings.retry') }}</AppButton>
      </div>
      <p v-else-if="!invites" role="status" class="text-body-sm">{{ t('settings.loading') }}</p>
      <template v-else>
        <p v-if="done" role="status" class="text-body-sm" data-testid="invites-done">{{ done }}</p>
        <p v-if="listError" role="alert" class="text-body-sm text-error">{{ listError }}</p>
        <p v-if="invites.length === 0" class="text-body-sm text-on-surface-variant">
          {{ t('settings.invites.none') }}
        </p>
        <ul v-else class="flex flex-col">
          <li v-for="invite in invites" :key="invite.id" :class="row" data-testid="open-invite">
            <p class="text-body-lg">{{ invite.email }}</p>
            <p class="text-body-sm text-on-surface-variant">
              {{
                t('settings.invites.details', {
                  role: roleName(invite.role),
                  date: when(invite.expiresAt),
                  name: invite.invitedBy,
                })
              }}
            </p>
            <p v-if="!invite.counts" class="text-body-sm text-on-surface-variant">
              <span
                class="me-space-xs rounded bg-surface-container-high px-space-xs text-label-xs"
                data-testid="invite-inactive"
                >{{ t('sharing.inactive') }}</span
              >
              {{ t('settings.invites.inactiveHint') }}
            </p>
            <AppButton
              class="self-start"
              :disabled="revoking !== null"
              :aria-label="t('settings.invites.revokeFor', { email: invite.email })"
              @click="revoke(invite)"
            >
              {{ t('settings.invites.revoke') }}
            </AppButton>
          </li>
        </ul>
      </template>
    </div>
  </div>
</template>
