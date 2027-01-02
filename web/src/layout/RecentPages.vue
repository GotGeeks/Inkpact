<script setup lang="ts">
import { computed, nextTick, useId, useTemplateRef, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { RouterLink } from 'vue-router'
import PageIcon from '../components/PageIcon.vue'
import { vRowKeys } from '../components/rowKeys'
import { useRecentStore } from '../stores/recent'
import { useTreeStore } from '../stores/tree'

/**
 * The pages opened last, on top of the home screen of a phone: what the start page is for on a wide screen. Beside each other, so
 * that the list of pages starts high on the screen. HomeList reads them.
 */
const SHOWN = 6

const { t } = useI18n()
const tree = useTreeStore()
const recent = useRecentStore()
const id = useId()

// Titles come from the tree, so a rename shows at once, and a page that is gone is left out.
const pages = computed(() =>
  recent.items.flatMap((item) => tree.byId.get(item.pageId) ?? []).slice(0, SHOWN),
)

// The page that was opened from the end of the row is at its start now.
const row = useTemplateRef<HTMLElement>('row')
watch(
  () => pages.value[0]?.id,
  async () => {
    await nextTick()
    if (row.value) row.value.scrollLeft = 0
  },
)
</script>

<template>
  <nav v-if="pages.length > 0" :aria-labelledby="id" data-testid="recent-pages">
    <h2 :id="id" class="px-space-md pb-space-xs text-label-xs text-on-surface-variant uppercase">
      {{ t('start.recent') }}
    </h2>
    <!-- `overscroll`: at its start, a swipe to the right would be the browser's way back. The padding at the bottom keeps the
         scrollbar off the pages. -->
    <ul
      ref="row"
      v-row-keys.across
      class="flex gap-space-sm overflow-x-auto overscroll-x-contain px-space-md pb-space-md"
    >
      <li v-for="page in pages" :key="page.id" class="shrink-0">
        <RouterLink
          :to="{ name: 'page', params: { pageId: page.id } }"
          class="flex min-h-11 max-w-48 items-center gap-space-sm rounded bg-surface-container-high px-space-md text-body-sm text-on-surface hover:bg-surface-elevated focus-visible:outline-2 focus-visible:-outline-offset-2 focus-visible:outline-primary"
        >
          <PageIcon :icon="page.icon" :kind="page.kind" />
          <span class="truncate">{{ page.title || t('tree.untitled') }}</span>
        </RouterLink>
      </li>
    </ul>
  </nav>
</template>
