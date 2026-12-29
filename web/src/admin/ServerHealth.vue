<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import { RouterLink, type RouteLocationRaw } from 'vue-router'
import { formatFileSize } from '../fileSize'
import { formatAgo } from '../relativeTime'
import { useAdminStatusStore } from '../stores/adminStatus'
import LoadFailed from './LoadFailed.vue'
import MailTest from './MailTest.vue'
import type { Attention } from './types'
import { useBackupReason } from './useBackupReason'
import { useMailReason } from './useMailReason'
import { useNames } from './useNames'

/** How the server is doing (run 2.9, decision 6): its version, and a line for each thing that needs the administrator. */
const { t, locale } = useI18n()
const status = useAdminStatusStore()
const { pageName } = useNames()
const reasonText = useBackupReason()
const mailReasonText = useMailReason()

const versionText = computed(() => {
  const info = status.info
  if (!info) return ''
  return info.development
    ? t('settings.about.development')
    : t('settings.about.version', { version: info.version })
})

interface Line {
  code: string
  text: string
  /** The part of this page that says more. */
  to?: RouteLocationRaw
  linkText?: string
  pages?: { id: string; text: string; named: boolean }[]
  more?: number
}

const number = computed(() => new Intl.NumberFormat(locale.value))
/** A count with its words: the number as it is written in this language. */
const counted = (count = 0) => ({ n: number.value.format(count) })
const size = (bytes: number | undefined) => formatFileSize(bytes ?? 0, locale.value)

function lineFor(item: Attention): Line {
  const { code } = item
  const backups = { to: { name: 'adminBackups' }, linkText: t('admin.backups.title') }
  const storage = { to: { name: 'adminStorage' }, linkText: t('admin.storage.title') }
  switch (code) {
    case 'backup_failed':
      return {
        code,
        text: `${t('admin.attention.backup_failed')} ${reasonText(item.reason)}`,
        ...backups,
      }
    case 'backup_overdue':
      return { code, text: t('admin.attention.backup_overdue'), ...backups }
    case 'disk_low':
      return {
        code,
        text: t('admin.attention.disk_low', {
          free: size(item.disk?.free),
          needed: size(item.needed),
        }),
        ...storage,
      }
    case 'sidecar_unavailable':
      return { code, text: t('admin.attention.sidecar_unavailable') }
    case 'mail_failed':
      return { code, text: `${t('admin.attention.mail_failed')} ${mailReasonText(item.reason)}` }
    case 'changes_refused':
      return {
        code,
        text: t('admin.attention.changes_refused', counted(item.count), item.count ?? 0),
        ...storage,
      }
    case 'compaction_failing': {
      const pages = (item.pages ?? []).map((stuck) => ({
        id: stuck.page.id,
        named: stuck.page.title !== null,
        text: t(
          'admin.attention.stuck',
          {
            page: pageName(stuck.page, stuck.workspace),
            since: formatAgo(stuck.since, locale.value),
            ...counted(stuck.times),
          },
          stuck.times,
        ),
      }))
      return {
        code,
        text: t('admin.attention.compaction_failing', counted(item.count), item.count ?? 0),
        pages,
        more: Math.max(0, (item.count ?? 0) - pages.length),
      }
    }
    default:
      // A newer server than this page.
      return { code, text: t('admin.attention.other', { code }) }
  }
}

const lines = computed(() => (status.info?.attention ?? []).map(lineFor))

const link =
  'inline-flex min-h-11 items-center text-primary underline focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-primary md:min-h-0'
</script>

<template>
  <section
    aria-labelledby="server-health"
    class="flex flex-col gap-space-sm rounded border border-border-subtle bg-surface-panel p-space-md"
    data-testid="server-health"
  >
    <h2 id="server-health" class="text-label-md">{{ t('admin.health.title') }}</h2>
    <LoadFailed v-if="status.error" :code="status.error" @retry="status.load(true)" />
    <p v-else-if="!status.info" role="status" class="text-body-sm">{{ t('admin.loading') }}</p>
    <template v-if="status.info">
      <ul v-if="lines.length > 0" class="flex flex-col gap-space-sm">
        <li
          v-for="line in lines"
          :key="line.code"
          class="flex gap-space-sm text-body-sm"
          data-testid="attention"
        >
          <span aria-hidden="true" class="mt-1.5 size-2 shrink-0 rounded-full bg-primary"></span>
          <div class="flex min-w-0 flex-1 flex-col items-start gap-space-xs">
            <p>{{ line.text }}</p>
            <RouterLink v-if="line.to" :to="line.to" :class="link">{{ line.linkText }}</RouterLink>
            <ul v-if="line.pages" class="flex flex-col gap-space-xs text-on-surface-variant">
              <li
                v-for="page in line.pages"
                :key="page.id"
                class="wrap-anywhere"
                :class="!page.named && 'first-letter:uppercase'"
              >
                {{ page.text }}
              </li>
              <li v-if="line.more">
                {{ t('admin.attention.morePages', counted(line.more), line.more) }}
              </li>
            </ul>
          </div>
        </li>
      </ul>
      <p v-else class="text-body-sm" data-testid="all-well">{{ t('admin.health.well') }}</p>
      <p class="text-body-sm text-on-surface-variant">
        {{ versionText }}
        <RouterLink v-if="status.info.update" :to="{ name: 'settingsAbout' }" :class="link">{{
          t('user.updateAvailable', { version: status.info.update.version })
        }}</RouterLink>
      </p>
      <MailTest v-if="status.info.mail" />
      <p
        v-else-if="status.info.mail === false"
        class="text-body-sm text-on-surface-variant"
        data-testid="no-mail"
      >
        {{ t('admin.mail.off') }}
      </p>
    </template>
  </section>
</template>
