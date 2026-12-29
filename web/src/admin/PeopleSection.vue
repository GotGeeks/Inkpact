<script setup lang="ts">
import { computed, nextTick, ref, useTemplateRef } from 'vue'
import { useI18n } from 'vue-i18n'
import { api } from '../api'
import AppButton from '../components/AppButton.vue'
import { useErrorMessage } from '../errors'
import { formatAgo } from '../relativeTime'
import { useAdminStatusStore } from '../stores/adminStatus'
import { useAuthStore } from '../stores/auth'
import { formatFileSize } from '../fileSize'
import DeletePerson from './DeletePerson.vue'
import LoadFailed from './LoadFailed.vue'
import PersonQuota from './PersonQuota.vue'
import type { Account, People } from './types'
import { codeOf, useAdminRead } from './useAdminRead'

/**
 * Everyone with an account (run 2.9, decisions 3 and 4). Signing someone out and blocking them ask first, in place;
 * unblocking gives back what blocking took, and does not. Deleting someone and their limit on files (run 2.9c) are forms of
 * their own in the row.
 */
const { t, locale } = useI18n()
const message = useErrorMessage()
const auth = useAuthStore()
const status = useAdminStatusStore()
/** Whether the server can mail someone a link for a new password (run 2.10). */
const canMailLink = computed(() => auth.passwordLogin && status.info?.mail === true)
const { data, error, load } = useAdminRead<People>('/api/admin/people')

type Action = 'sign-out' | 'block'
type Question = Action | 'quota' | 'delete'
/** What is being asked about, and of whom. */
const confirming = ref<{ id: string; action: Question } | null>(null)
const busy = ref(false)
const done = ref<string | null>(null)
const actionError = ref<string | null>(null)
const heading = useTemplateRef<HTMLElement>('heading')

const number = computed(() => new Intl.NumberFormat(locale.value))
const dateFormat = computed(() => new Intl.DateTimeFormat(locale.value, { dateStyle: 'medium' }))
const day = (iso: string) => dateFormat.value.format(new Date(iso))

const seen = (person: Account) =>
  person.lastSeenAt
    ? t('admin.people.seen', {
        date: day(person.createdAt),
        when: formatAgo(person.lastSeenAt, locale.value),
      })
    : t('admin.people.neverSeen', { date: day(person.createdAt) })

function signsInWith(person: Account): string {
  if (person.hasPassword && person.linked) return t('admin.people.withBoth')
  if (person.linked) return t('admin.people.withProvider')
  return person.hasPassword ? t('admin.people.withPassword') : t('admin.people.withNothing')
}

const counts = (person: Account) =>
  [
    t('admin.people.devices', { n: number.value.format(person.devices) }, person.devices),
    t('admin.people.workspaces', { n: number.value.format(person.workspaces) }, person.workspaces),
  ].join(' · ')

/** The limit on their files, when there is one or they are the exception to it. */
function limitOf(person: Account): string | null {
  const everyone = data.value?.quotaPerPerson ?? 0
  const size = (bytes: number) => formatFileSize(bytes, locale.value)
  if (person.quotaBytes === null)
    return everyone > 0 ? t('admin.people.limit', { size: size(everyone) }) : null
  if (person.quotaBytes > 0) return t('admin.people.limitOwn', { size: size(person.quotaBytes) })
  return everyone > 0 ? t('admin.people.limitNone') : null
}

/** What is being asked about this person, if anything. */
const asked = (person: Account) =>
  confirming.value?.id === person.id ? confirming.value.action : null

async function ask(person: Account, action: Question) {
  done.value = null
  actionError.value = null
  confirming.value = { id: person.id, action }
  await nextTick()
  document.getElementById(`confirm-${person.id}`)?.focus()
}

async function cancel() {
  const was = confirming.value
  confirming.value = null
  await nextTick()
  if (was) document.getElementById(`${was.action}-${was.id}`)?.focus()
}

async function act(person: Account, action: Action | 'unblock') {
  busy.value = true
  done.value = null
  actionError.value = null
  try {
    await api('POST', `/api/admin/people/${encodeURIComponent(person.id)}/${action}`)
    const name = person.displayName
    if (action === 'block') done.value = t('admin.people.blockedNow', { name })
    else if (action === 'unblock') done.value = t('admin.people.unblockedNow', { name })
    else done.value = t('admin.people.signedOutNow', { name })
  } catch (caught) {
    actionError.value = message(codeOf(caught))
  } finally {
    busy.value = false
  }
  await afterChange()
}

/** The link goes to the person's own mailbox; nobody sees it here (run 2.10). Nothing in the list changes. */
async function mailLink(person: Account) {
  busy.value = true
  done.value = null
  actionError.value = null
  try {
    await api('POST', `/api/admin/people/${encodeURIComponent(person.id)}/password-reset`, {
      language: locale.value,
    })
    done.value = t('admin.people.linkMailed', { name: person.displayName, email: person.email })
  } catch (caught) {
    actionError.value = message(codeOf(caught))
  } finally {
    busy.value = false
  }
  await nextTick()
  heading.value?.focus()
}

async function finished(text: string) {
  done.value = text
  await afterChange()
}

/** The list changes under the person's hands: the focus goes to its heading rather than to the page. */
async function afterChange() {
  confirming.value = null
  await load()
  await nextTick()
  heading.value?.focus()
}

const badge =
  'rounded-sm bg-surface-container-high px-space-xs text-label-xs text-on-surface-variant whitespace-nowrap'
</script>

<template>
  <section aria-labelledby="admin-people" class="flex flex-col gap-space-sm">
    <h2
      id="admin-people"
      ref="heading"
      tabindex="-1"
      class="text-headline-sm focus-visible:outline-2 focus-visible:outline-primary"
    >
      {{ t('admin.people.title') }}
    </h2>
    <p v-if="done" role="status" class="text-body-sm" data-testid="people-done">{{ done }}</p>
    <p v-if="actionError" role="alert" class="text-body-sm text-error">{{ actionError }}</p>

    <LoadFailed v-if="error" :code="error" @retry="load" />
    <p v-else-if="!data" role="status" class="text-body-sm">{{ t('admin.loading') }}</p>
    <template v-else>
      <ul class="flex flex-col">
        <li
          v-for="person in data.people"
          :key="person.id"
          class="flex flex-col gap-space-xs border-b border-border-subtle py-space-md last:border-b-0"
          data-testid="person"
        >
          <p class="flex flex-wrap items-center gap-space-xs text-body-lg">
            <span class="min-w-0 wrap-anywhere">{{ person.displayName }}</span>
            <span v-if="person.id === auth.user?.id" :class="badge">{{
              t('admin.people.you')
            }}</span>
            <span v-if="person.isAdmin" :class="badge">{{ t('admin.people.administrator') }}</span>
            <span v-if="person.blockedAt" :class="badge" data-testid="blocked">{{
              t('admin.people.blockedSince', { date: day(person.blockedAt) })
            }}</span>
          </p>
          <p class="text-body-sm wrap-anywhere">{{ person.email }}</p>
          <p class="text-body-sm text-on-surface-variant">{{ seen(person) }}</p>
          <p class="text-body-sm text-on-surface-variant">{{ signsInWith(person) }}</p>
          <p class="text-body-sm text-on-surface-variant">{{ counts(person) }}</p>
          <p
            v-if="limitOf(person)"
            class="text-body-sm text-on-surface-variant"
            data-testid="person-limit"
          >
            {{ limitOf(person) }}
          </p>

          <div
            v-if="asked(person) === 'block' || asked(person) === 'sign-out'"
            role="group"
            :aria-labelledby="`confirm-${person.id}`"
            class="flex flex-col gap-space-sm"
          >
            <p
              :id="`confirm-${person.id}`"
              tabindex="-1"
              class="text-body-sm focus-visible:outline-2 focus-visible:outline-primary"
            >
              {{
                confirming?.action === 'block'
                  ? t('admin.people.confirmBlock', { name: person.displayName })
                  : t('admin.people.confirmSignOut', { name: person.displayName })
              }}
            </p>
            <div class="flex flex-wrap gap-space-sm">
              <AppButton
                variant="primary"
                :disabled="busy"
                @click="act(person, asked(person) === 'block' ? 'block' : 'sign-out')"
              >
                {{
                  confirming?.action === 'block'
                    ? t('admin.people.block')
                    : t('admin.people.signOut')
                }}
              </AppButton>
              <AppButton :disabled="busy" @click="cancel">{{ t('settings.cancel') }}</AppButton>
            </div>
          </div>
          <PersonQuota
            v-else-if="asked(person) === 'quota'"
            :person="person"
            :quota-per-person="data.quotaPerPerson"
            @saved="finished(t('admin.people.quota.saved', { name: person.displayName }))"
            @cancel="cancel"
          />
          <DeletePerson
            v-else-if="asked(person) === 'delete'"
            :person="person"
            @deleted="finished(t('admin.people.delete.done', { name: person.displayName }))"
            @cancel="cancel"
          />
          <div v-else class="flex flex-wrap gap-space-sm">
            <AppButton
              v-if="person.id !== auth.user?.id && person.devices > 0"
              :id="`sign-out-${person.id}`"
              :disabled="busy"
              :aria-label="t('admin.people.signOutFor', { name: person.displayName })"
              @click="ask(person, 'sign-out')"
            >
              {{ t('admin.people.signOut') }}
            </AppButton>
            <AppButton
              v-if="canMailLink && !person.blockedAt"
              :disabled="busy"
              :aria-label="t('admin.people.mailLinkFor', { name: person.displayName })"
              @click="mailLink(person)"
            >
              {{ t('admin.people.mailLink') }}
            </AppButton>
            <AppButton
              :id="`quota-${person.id}`"
              :disabled="busy"
              :aria-label="t('admin.people.quota.startFor', { name: person.displayName })"
              @click="ask(person, 'quota')"
            >
              {{ t('admin.people.quota.start') }}
            </AppButton>
            <template v-if="!person.isAdmin">
              <AppButton
                v-if="person.blockedAt"
                :disabled="busy"
                :aria-label="t('admin.people.unblockFor', { name: person.displayName })"
                @click="act(person, 'unblock')"
              >
                {{ t('admin.people.unblock') }}
              </AppButton>
              <AppButton
                v-else
                :id="`block-${person.id}`"
                :disabled="busy"
                :aria-label="t('admin.people.blockFor', { name: person.displayName })"
                @click="ask(person, 'block')"
              >
                {{ t('admin.people.block') }}
              </AppButton>
              <AppButton
                :id="`delete-${person.id}`"
                :disabled="busy"
                :aria-label="t('admin.people.delete.startFor', { name: person.displayName })"
                @click="ask(person, 'delete')"
              >
                {{ t('admin.people.delete.start') }}
              </AppButton>
            </template>
          </div>
        </li>
      </ul>
      <p v-if="data.people.length <= 1" class="text-body-sm text-on-surface-variant">
        {{ t('admin.people.alone') }}
      </p>
    </template>
  </section>
</template>
