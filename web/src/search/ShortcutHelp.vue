<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'

/**
 * Every key of the app, by the place where it works. The guide has the same list (docs/guides/search.md, "Keyboard
 * shortcuts"): a key that is added goes into both.
 */
const { t } = useI18n()

const isMac = /Mac|iPhone|iPad/.test(globalThis.navigator?.userAgent ?? '')
const ctrl = isMac ? '⌘' : 'Ctrl'
const alt = isMac ? 'Option' : 'Alt'

const sections = computed(() => [
  {
    id: 'everywhere',
    title: t('shortcuts.everywhere.title'),
    rows: [
      { keys: `${ctrl}+K`, does: t('shortcuts.everywhere.search') },
      { keys: `${ctrl}+${alt}+K`, does: t('shortcuts.everywhere.commands') },
      { keys: `${ctrl}+${alt}+N`, does: t('shortcuts.everywhere.newPage') },
      { keys: 'F6', does: t('shortcuts.everywhere.pageList') },
    ],
  },
  {
    id: 'search',
    title: t('shortcuts.search.title'),
    rows: [
      { keys: 'Enter', does: t('shortcuts.search.open') },
      { keys: '↓', does: t('shortcuts.search.down') },
      { keys: 'Esc', does: t('shortcuts.search.leave') },
    ],
  },
  {
    id: 'page',
    title: t('shortcuts.page.title'),
    rows: [
      { keys: '/', does: t('shortcuts.page.blocks') },
      { keys: `${ctrl}+B, ${ctrl}+I`, does: t('shortcuts.page.marks') },
      { keys: `${ctrl}+Z, ${ctrl}+Shift+Z`, does: t('shortcuts.page.undo') },
      { keys: `${alt}+↑, ${alt}+↓`, does: t('shortcuts.page.move') },
      { keys: 'Tab, Shift+Tab', does: t('shortcuts.page.indent') },
      { keys: `${alt}+F10`, does: t('shortcuts.page.toolbar') },
    ],
  },
  {
    id: 'pageList',
    title: t('shortcuts.pageList.title'),
    rows: [
      { keys: t('shortcuts.keys.rows'), does: t('shortcuts.pageList.go') },
      { keys: 'A–Z', does: t('shortcuts.pageList.letter') },
      { keys: '→, ←', does: t('shortcuts.pageList.fold') },
      { keys: 'Enter', does: t('shortcuts.pageList.open') },
      { keys: t('shortcuts.keys.space'), does: t('shortcuts.pageList.tick') },
      { keys: 'F2', does: t('shortcuts.pageList.rename') },
      { keys: 'Shift+F10', does: t('shortcuts.pageList.menu') },
      { keys: `${alt}+↑, ${alt}+↓`, does: t('shortcuts.pageList.move') },
      { keys: `${alt}+→, ${alt}+←`, does: t('shortcuts.pageList.indent') },
      { keys: 'Delete', does: t('shortcuts.pageList.trash') },
      { keys: 'Esc', does: t('shortcuts.pageList.leave') },
    ],
  },
  {
    id: 'lists',
    title: t('shortcuts.lists.title'),
    rows: [
      { keys: t('shortcuts.keys.rows'), does: t('shortcuts.lists.go') },
      { keys: '→, ←', does: t('shortcuts.lists.across') },
      { keys: 'Enter', does: t('shortcuts.lists.open') },
      { keys: t('shortcuts.keys.space'), does: t('shortcuts.lists.tick') },
    ],
  },
])
</script>

<template>
  <!-- It can be reached with Tab, so that the arrow keys scroll it. -->
  <div
    role="region"
    :aria-label="t('palette.shortcutHelpTitle')"
    tabindex="0"
    class="flex min-h-0 flex-col gap-space-lg overflow-y-auto p-space-md focus-visible:outline-2 focus-visible:-outline-offset-2 focus-visible:outline-primary"
    data-testid="shortcut-help"
  >
    <section
      v-for="section in sections"
      :key="section.id"
      :aria-labelledby="`shortcuts-${section.id}`"
      class="flex flex-col gap-space-sm"
    >
      <h3 :id="`shortcuts-${section.id}`" class="text-label-md text-on-surface-variant">
        {{ section.title }}
      </h3>
      <ul class="flex flex-col gap-space-sm">
        <li
          v-for="row in section.rows"
          :key="row.keys"
          class="flex items-center justify-between gap-space-md text-body-sm"
        >
          <span>{{ row.does }}</span>
          <kbd class="shrink-0 rounded-sm bg-surface-container-high px-space-sm text-label-xs">{{
            row.keys
          }}</kbd>
        </li>
      </ul>
    </section>
  </div>
</template>
