<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import { RouterLink } from 'vue-router'
import AppIcon from '../components/AppIcon.vue'
import PageIcon from '../components/PageIcon.vue'
import { vRowKeys } from '../components/rowKeys'
import { useFavoritesStore } from '../stores/favorites'
import { useTreeStore } from '../stores/tree'
import { useJustLeft } from './justLeft'

defineProps<{ selectedId: string | null }>()

const { t } = useI18n()
const tree = useTreeStore()
const favorites = useFavoritesStore()
const justLeft = useJustLeft()

// Titles come from the tree, so a rename shows at once. An id the tree does not have yet (a page made on another device
// since the tree was read) is left out until the tree is read again.
const pages = computed(() =>
  favorites.ids.flatMap((id) => {
    const page = tree.byId.get(id)
    return page ? [page] : []
  }),
)
</script>

<template>
  <nav v-if="pages.length > 0" :aria-label="t('favorites.navLabel')" data-testid="favorites">
    <h2 class="px-space-md pb-space-xs text-label-xs text-on-surface-variant uppercase">
      {{ t('favorites.title') }}
    </h2>
    <!-- On a phone it is part of the one list that scrolls. -->
    <ul v-row-keys class="px-space-xs md:max-h-48 md:overflow-y-auto">
      <li v-for="page in pages" :key="page.id">
        <RouterLink
          :to="{ name: 'page', params: { pageId: page.id } }"
          :aria-current="page.id === selectedId ? 'page' : undefined"
          class="flex min-h-11 items-center gap-space-sm rounded px-space-md text-body-sm text-on-surface hover:bg-surface-elevated aria-[current=page]:bg-surface-container-high aria-[current=page]:font-semibold focus-visible:outline-2 focus-visible:-outline-offset-2 focus-visible:outline-primary md:min-h-8"
          :class="page.id === justLeft ? 'animate-landed' : ''"
        >
          <AppIcon name="star" />
          <PageIcon :icon="page.icon" :kind="page.kind" />
          <span class="min-w-0 flex-1 truncate">{{ page.title || t('tree.untitled') }}</span>
        </RouterLink>
      </li>
    </ul>
  </nav>
</template>
