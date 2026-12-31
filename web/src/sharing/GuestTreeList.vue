<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import PageIcon from '../components/PageIcon.vue'
import type { GuestPage } from './guest'
import GuestTreeList from './GuestTreeList.vue'

/** The pages of a share link below one page (its own page at the top, `parentId` null), as nested lists of links. */
const props = defineProps<{
  pages: GuestPage[]
  parentId: string | null
  linkId: string
  currentId: string
}>()

const { t } = useI18n()
const children = computed(() => props.pages.filter((page) => page.parentId === props.parentId))
const hasChildren = (id: string) => props.pages.some((page) => page.parentId === id)
</script>

<template>
  <ul :class="parentId === null ? 'flex flex-col' : 'flex flex-col ps-space-md'">
    <li v-for="page in children" :key="page.id" class="flex flex-col">
      <RouterLink
        :to="{ name: 'linkPage', params: { linkId, pageId: page.id } }"
        :aria-current="page.id === currentId ? 'page' : undefined"
        class="flex min-h-11 items-center gap-space-sm rounded px-space-sm text-body-sm text-on-surface hover:bg-surface-container-high focus-visible:outline-2 focus-visible:outline-primary aria-[current=page]:bg-surface-container-high aria-[current=page]:font-semibold md:min-h-8"
        data-testid="guest-tree-page"
      >
        <PageIcon :icon="page.icon" :kind="page.kind" :open="hasChildren(page.id)" />
        <span class="min-w-0">{{ page.title || t('tree.untitled') }}</span>
      </RouterLink>
      <GuestTreeList
        v-if="hasChildren(page.id)"
        :pages="pages"
        :parent-id="page.id"
        :link-id="linkId"
        :current-id="currentId"
      />
    </li>
  </ul>
</template>
