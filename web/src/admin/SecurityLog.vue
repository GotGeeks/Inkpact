<script setup lang="ts">
import { computed, nextTick, onMounted, ref, shallowRef, useTemplateRef, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { api } from '../api'
import AppButton from '../components/AppButton.vue'
import { deviceOf } from '../settings/deviceName'
import { useDeviceName } from '../settings/useDeviceName'
import FilterMenu from './FilterMenu.vue'
import LoadFailed from './LoadFailed.vue'
import type { Account, AuditLine } from './types'
import { codeOf, useAdminRead } from './useAdminRead'
import { auditKinds, useEventText, type AuditKind } from './useEventText'

/** The security log (run 2.9, decision 8): newest first, fifty at a time, by person and by kind. */
const { t, locale } = useI18n()
const eventText = useEventText()
const deviceName = useDeviceName()

const EVERYTHING = 'all'
const person = ref(EVERYTHING)
const kind = ref(EVERYTHING)

// Only for the filter: without the list of people the log still works, without that filter.
const { data: accounts } = useAdminRead<{ people: Account[] }>('/api/admin/people')
const people = computed(() => [
  { value: EVERYTHING, text: t('admin.log.everyone') },
  ...(accounts.value?.people ?? []).map(({ id, displayName }) => ({
    value: id,
    text: displayName,
  })),
])

const kindNames = computed<Record<AuditKind, string>>(() => ({
  signing_in: t('admin.log.kinds.signing_in'),
  accounts: t('admin.log.kinds.accounts'),
  sharing: t('admin.log.kinds.sharing'),
  workspaces: t('admin.log.kinds.workspaces'),
}))
const kinds = computed(() => [
  { value: EVERYTHING, text: t('admin.log.everything') },
  ...auditKinds.map((value) => ({ value, text: kindNames.value[value] })),
])

const events = shallowRef<AuditLine[] | null>(null)
const next = ref<number | null>(null)
const error = ref<string | null>(null)
const loadingMore = ref(false)
const list = useTemplateRef<HTMLElement>('list')
let newest = 0

/** Reads the first lines for these filters, or the ones after what is shown. */
async function read(before: number | null) {
  const mine = ++newest
  const query = new URLSearchParams()
  if (before !== null) query.set('before', String(before))
  if (person.value !== EVERYTHING) query.set('person', person.value)
  if (kind.value !== EVERYTHING) query.set('kind', kind.value)
  const search = query.toString()
  error.value = null
  loadingMore.value = before !== null
  try {
    const answer = await api<{ events: AuditLine[]; next: number | null }>(
      'GET',
      `/api/admin/audit${search && `?${search}`}`,
    )
    // Another filter was chosen since.
    if (mine !== newest) return
    const shown = before === null ? [] : (events.value ?? [])
    events.value = [...shown, ...answer.events]
    next.value = answer.next
    if (before !== null) {
      // On to the first of the new ones: the button moves down, or is gone.
      await nextTick()
      list.value?.querySelectorAll<HTMLElement>(':scope > li')[shown.length]?.focus()
    }
  } catch (caught) {
    if (mine === newest) error.value = codeOf(caught)
  } finally {
    if (mine === newest) loadingMore.value = false
  }
}

function start() {
  events.value = null
  next.value = null
  return read(null)
}

onMounted(start)
watch([person, kind], start)

const retry = () => read(events.value ? next.value : null)

const whenFormat = computed(
  () => new Intl.DateTimeFormat(locale.value, { dateStyle: 'medium', timeStyle: 'medium' }),
)

/** When, from which address and on what: what was not stored (the console, the server itself) is left out. */
const details = (event: AuditLine) =>
  [
    whenFormat.value.format(new Date(event.at)),
    event.ip,
    event.userAgent && isKnown(event.userAgent) ? deviceName(event.userAgent) : null,
  ]
    .filter(Boolean)
    .join(' · ')

/** A script or a scanner is no browser with a name: its own words say more than "unknown". */
function isKnown(userAgent: string): boolean {
  const { browser, system } = deviceOf(userAgent)
  return browser !== null && system !== null
}
</script>

<template>
  <section aria-labelledby="admin-log" class="flex flex-col gap-space-md" data-testid="log">
    <h2 id="admin-log" class="text-headline-sm">{{ t('admin.log.title') }}</h2>
    <div class="flex flex-wrap gap-space-sm">
      <FilterMenu
        v-model="person"
        :label="t('admin.log.person')"
        :options="people"
        data-testid="log-person"
      />
      <FilterMenu
        v-model="kind"
        :label="t('admin.log.kind')"
        :options="kinds"
        data-testid="log-kind"
      />
    </div>

    <p v-if="!events && !error" role="status" class="text-body-sm">{{ t('admin.loading') }}</p>
    <p v-else-if="events?.length === 0" role="status" class="text-body-sm">
      {{ t('admin.log.none') }}
    </p>
    <ol v-else-if="events" ref="list" class="flex flex-col">
      <li
        v-for="event in events"
        :key="event.id"
        tabindex="-1"
        class="flex flex-col gap-space-xs border-b border-border-subtle py-space-md last:border-b-0 focus-visible:outline-2 focus-visible:outline-primary"
        data-testid="event"
      >
        <p class="text-body-lg wrap-anywhere">{{ eventText(event) }}</p>
        <p
          class="text-body-sm wrap-anywhere text-on-surface-variant"
          :title="event.userAgent ?? undefined"
        >
          {{ details(event) }}
        </p>
        <p
          v-if="event.userAgent && !isKnown(event.userAgent)"
          class="text-body-sm wrap-anywhere text-on-surface-variant"
        >
          {{ event.userAgent }}
        </p>
      </li>
    </ol>
    <LoadFailed v-if="error" :code="error" @retry="retry" />
    <AppButton
      v-else-if="next !== null"
      class="self-start"
      :aria-disabled="loadingMore"
      @click="loadingMore || read(next)"
    >
      {{ t('admin.log.older') }}
    </AppButton>
  </section>
</template>
