<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import { formatFileSize } from '../fileSize'
import LoadFailed from './LoadFailed.vue'
import type { RefusedChanges, StorageUse, Use } from './types'
import { useAdminRead } from './useAdminRead'
import { useNames } from './useNames'

/** What takes the room on the server and whose it is (run 2.9, decision 5), and the changes compaction refused (decision 7). */
const { t, locale } = useI18n()
const { workspaceName, pageName } = useNames()
const {
  data: storage,
  error: storageError,
  load: loadStorage,
} = useAdminRead<StorageUse>('/api/admin/storage')
const {
  data: refused,
  error: refusedError,
  load: loadRefused,
} = useAdminRead<{
  refused: RefusedChanges[]
  more: boolean
}>('/api/admin/refused')

const number = computed(() => new Intl.NumberFormat(locale.value))
const dateFormat = computed(() => new Intl.DateTimeFormat(locale.value, { dateStyle: 'medium' }))
const day = (iso: string) => dateFormat.value.format(new Date(iso))
const size = (bytes: number) => formatFileSize(bytes, locale.value)

const totals = computed(() => {
  const use = storage.value
  if (!use) return []
  return [
    { key: 'database', label: t('admin.storage.database'), value: size(use.database) },
    { key: 'files', label: t('admin.storage.files'), value: size(use.files) },
    {
      key: 'dumps',
      label: t('admin.storage.dumps'),
      value: use.dumps === null ? t('admin.storage.unknown') : size(use.dumps),
    },
    {
      key: 'disk',
      label: t('admin.storage.disk'),
      value: use.disk
        ? t('admin.storage.freeOf', { free: size(use.disk.free), total: size(use.disk.total) })
        : t('admin.storage.unknown'),
    },
  ]
})

/** The files that no page has any more (run 2.9b, decision 8): how much room comes back, and when. */
const unusedText = computed(() => {
  const unused = storage.value?.unused
  if (!unused || unused.count === 0) return null
  const parts = [
    t(
      'admin.storage.unused',
      { n: number.value.format(unused.count), size: size(unused.bytes) },
      unused.count,
    ),
  ]
  if (unused.from === null || unused.until === null) parts.push(t('admin.storage.unusedKept'))
  else {
    const from = day(unused.from)
    const until = day(unused.until)
    if (Date.parse(unused.until) > Date.now())
      parts.push(
        from === until || Date.parse(unused.from) <= Date.now()
          ? t('admin.storage.unusedOn', { until })
          : t('admin.storage.unusedBetween', { from, until }),
      )
    // Their days are over: the next daily look takes them, except those a backup holds.
    else if (unused.keptForDump === null) parts.push(t('admin.storage.unusedDue'))
    if (unused.keptForDump !== null)
      parts.push(t('admin.storage.unusedDump', { day: day(unused.keptForDump) }))
  }
  return parts.join(' ')
})

const useText = (use: Use, limit: number | null = null) =>
  [
    t('admin.storage.pages', { n: number.value.format(use.pages) }, use.pages),
    limit === null
      ? t('admin.storage.filesOf', { size: size(use.files) })
      : t('admin.storage.filesOfLimit', { size: size(use.files), limit: size(limit) }),
    t('admin.storage.versionsOf', { size: size(use.versions) }),
  ].join(' · ')

function refusedText(line: RefusedChanges): string {
  const first = day(line.firstAt)
  const last = day(line.lastAt)
  const values = {
    n: number.value.format(line.count),
    size: size(line.bytes),
    name: line.person?.displayName ?? t('admin.log.someoneInside'),
    first,
    last,
  }
  return first === last
    ? t('admin.refused.onDay', values, line.count)
    : t('admin.refused.between', values, line.count)
}
</script>

<template>
  <div class="flex flex-col gap-space-xl">
    <section
      aria-labelledby="admin-storage"
      class="flex flex-col gap-space-md"
      data-testid="storage"
    >
      <h2 id="admin-storage" class="text-headline-sm">{{ t('admin.storage.title') }}</h2>
      <LoadFailed v-if="storageError" :code="storageError" @retry="loadStorage" />
      <p v-else-if="!storage" role="status" class="text-body-sm">{{ t('admin.loading') }}</p>
      <template v-else>
        <dl class="grid grid-cols-2 gap-space-md md:grid-cols-4">
          <div
            v-for="total in totals"
            :key="total.key"
            class="flex flex-col gap-space-xs rounded border border-border-subtle p-space-md"
            :data-testid="`total-${total.key}`"
          >
            <dt class="text-label-md text-on-surface-variant">{{ total.label }}</dt>
            <dd class="text-body-lg">{{ total.value }}</dd>
          </div>
        </dl>
        <p v-if="unusedText" class="text-body-sm" data-testid="unused-files">{{ unusedText }}</p>

        <h3 class="text-label-md">{{ t('admin.storage.byPerson') }}</h3>
        <p class="text-body-sm text-on-surface-variant">{{ t('admin.storage.countNote') }}</p>
        <ul class="flex flex-col">
          <li
            v-for="use in storage.people"
            :key="use.person.id"
            class="flex flex-col gap-space-xs border-b border-border-subtle py-space-md last:border-b-0"
            data-testid="person-use"
          >
            <p class="text-body-lg wrap-anywhere">{{ use.person.displayName }}</p>
            <p class="text-body-sm text-on-surface-variant">{{ useText(use, use.limit) }}</p>
            <p
              v-if="use.limit !== null && use.files >= use.limit"
              class="text-body-sm text-error"
              data-testid="person-full"
            >
              {{ t('admin.storage.full') }}
            </p>
            <!-- With one workspace it would say the same again. -->
            <ul
              v-if="use.workspaces.length > 1"
              class="flex flex-col gap-space-sm border-s border-border-subtle ps-space-md"
            >
              <li v-for="part in use.workspaces" :key="part.workspace.id" class="text-body-sm">
                <p
                  class="wrap-anywhere"
                  :class="part.workspace.name === null && 'first-letter:uppercase'"
                >
                  {{ workspaceName(part.workspace) }}
                </p>
                <p class="text-on-surface-variant">{{ useText(part) }}</p>
              </li>
            </ul>
          </li>
        </ul>
      </template>
    </section>

    <section
      aria-labelledby="admin-refused"
      class="flex flex-col gap-space-sm"
      data-testid="refused"
    >
      <h2 id="admin-refused" class="text-headline-sm">{{ t('admin.refused.title') }}</h2>
      <p class="text-body-sm text-on-surface-variant">{{ t('admin.refused.intro') }}</p>
      <LoadFailed v-if="refusedError" :code="refusedError" @retry="loadRefused" />
      <p v-else-if="!refused" role="status" class="text-body-sm">{{ t('admin.loading') }}</p>
      <p v-else-if="refused.refused.length === 0" class="text-body-sm">
        {{ t('admin.refused.none') }}
      </p>
      <template v-else>
        <ul class="flex flex-col">
          <li
            v-for="line in refused.refused"
            :key="`${line.page.id} ${line.person?.id ?? ''}`"
            class="flex flex-col gap-space-xs border-b border-border-subtle py-space-md last:border-b-0"
            data-testid="refused-line"
          >
            <p
              class="text-body-lg wrap-anywhere"
              :class="line.page.title === null && 'first-letter:uppercase'"
            >
              {{ pageName(line.page, line.workspace) }}
            </p>
            <p class="text-body-sm wrap-anywhere text-on-surface-variant">
              {{ refusedText(line) }}
            </p>
          </li>
        </ul>
        <p v-if="refused.more" class="text-body-sm text-on-surface-variant">
          {{ t('admin.refused.more') }}
        </p>
      </template>
    </section>
  </div>
</template>
