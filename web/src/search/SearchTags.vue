<script setup lang="ts">
import { computed, onMounted } from 'vue'
import { useI18n } from 'vue-i18n'
import { RouterLink } from 'vue-router'
import AppIcon from '../components/AppIcon.vue'
import { vRowKeys } from '../components/rowKeys'
import { useErrorMessage } from '../errors'
import { useSearchStore } from '../stores/search'
import { useTagsStore } from '../stores/tags'
import { findTags } from '../tags/tagSearch'

/** In the place of the lists, while tags are looked for: the tags of the workspace that have this in their name. */
const emit = defineEmits<{ navigate: [] }>()

const { t, n } = useI18n()
const errorMessage = useErrorMessage()
const search = useSearchStore()
const tags = useTagsStore()

/** A workspace from Joplin can have hundreds. */
const MAX_SHOWN = 50
const matching = computed(() => findTags(tags.items, search.text, new Set(), tags.items.length))
const shown = computed(() => matching.value.slice(0, MAX_SHOWN))
defineExpose({ count: computed(() => matching.value.length) })

const load = () => void tags.load().catch(() => undefined)
onMounted(load)
</script>

<template>
  <section aria-labelledby="search-tags" data-testid="search-tags">
    <h2
      id="search-tags"
      class="px-space-md pb-space-xs text-label-xs font-semibold text-on-surface-variant uppercase md:px-space-sm"
    >
      {{ t('search.scopes.tags') }}
    </h2>
    <ul v-if="shown.length > 0" v-row-keys class="px-space-xs" aria-labelledby="search-tags">
      <li v-for="(tag, index) in shown" :key="tag.id">
        <RouterLink
          :to="{ name: 'tag', params: { tagId: tag.id } }"
          class="flex min-h-11 items-center gap-space-sm rounded px-space-sm text-body-sm text-on-surface hover:bg-surface-elevated focus-visible:outline-2 focus-visible:-outline-offset-2 focus-visible:outline-primary md:min-h-8 md:pointer-coarse:min-h-11"
          :class="search.enterOpens && index === 0 ? 'bg-surface-elevated' : ''"
          @click="emit('navigate')"
        >
          <AppIcon name="tag" class="text-on-surface-variant" />
          <span class="min-w-0 flex-1 truncate">{{ tag.name }}</span>
          <span class="shrink-0 text-label-xs text-on-surface-variant">{{
            t('tags.pageCount', { count: n(tag.pageCount) }, tag.pageCount)
          }}</span>
          <AppIcon
            v-if="search.enterOpens && index === 0"
            name="enter"
            class="text-on-surface-variant"
            data-testid="enter-hint"
          />
        </RouterLink>
      </li>
    </ul>
    <div
      v-if="tags.loadError"
      role="alert"
      class="flex items-center justify-between gap-space-md px-space-md text-body-sm text-error md:px-space-sm"
    >
      <span>{{ t('search.tagsFailed') }} {{ errorMessage(tags.loadError) }}</span>
      <button
        type="button"
        class="min-h-11 shrink-0 rounded px-space-sm underline focus-visible:outline-2 focus-visible:outline-primary md:min-h-8"
        @click="load"
      >
        {{ t('search.retry') }}
      </button>
    </div>
    <p
      v-else-if="!tags.loaded || shown.length === 0 || matching.length > shown.length"
      class="px-space-md py-space-xs text-body-sm break-words text-on-surface-variant md:px-space-sm"
      data-testid="search-note"
    >
      <template v-if="!tags.loaded">{{ t('search.tagsLoading') }}</template>
      <template v-else-if="shown.length > 0">{{ t('search.more') }}</template>
      <template v-else-if="search.text">{{
        t('search.noTagMatches', { query: search.text })
      }}</template>
      <template v-else>{{ t('search.noTags') }}</template>
    </p>
  </section>
</template>
