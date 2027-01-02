<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import { RouterLink } from 'vue-router'
import AppIcon from '../components/AppIcon.vue'
import PageIcon from '../components/PageIcon.vue'
import { vRowKeys } from '../components/rowKeys'
import { useErrorMessage } from '../errors'
import { useJustLeft } from '../layout/justLeft'
import { MIN_SEARCH_LENGTH, useSearchStore } from '../stores/search'
import { useTreeStore } from '../stores/tree'
import { ancestorIds } from '../tree/treeModel'
import { markClass } from './markClass'
import { startAtMatch } from './matchTitle'

/** Below the filtered list: the pages that have it in their text or as a tag, and not in their title. */
defineProps<{
  selectedId: string | null
  /** Enter in the search field opens the first one. */
  enters: boolean
}>()

const { t, n } = useI18n()
const errorMessage = useErrorMessage()
const search = useSearchStore()
const tree = useTreeStore()
const justLeft = useJustLeft()

/** The folders a page is in, outermost first, as the list has them. */
const pathOf = (id: string) =>
  ancestorIds(tree.pages, id)
    .reverse()
    .map((each) => tree.byId.get(each)?.title || t('tree.untitled'))
    .join(' / ')

const hits = computed(() =>
  search.textHits.map((hit) => {
    const page = tree.byId.get(hit.id)
    const marked = hit.snippet.some((segment) => segment.match)
    return {
      ...hit,
      page,
      path: pathOf(hit.id),
      // Without a match in it the page was found by a tag, and its first lines do not say why it is here.
      snippet: marked ? startAtMatch(hit.snippet) : [],
    }
  }),
)

/** What there is to say when there is nothing to show, or not everything. */
const note = computed(() => {
  if (!search.deep) return t('search.hint', { count: n(MIN_SEARCH_LENGTH) }, MIN_SEARCH_LENGTH)
  if (search.state === 'error')
    return search.errorCode === 'network_error'
      ? t('search.error')
      : errorMessage(search.errorCode ?? 'unknown')
  if (search.answered && search.more) return t('search.more')
  if (hits.value.length > 0) return null
  return search.answered ? t('search.noTexts') : t('search.searching')
})
</script>

<template>
  <section class="pt-space-md" aria-labelledby="search-texts" data-testid="search-hits">
    <h3
      id="search-texts"
      class="px-space-md pb-space-xs text-label-xs text-on-surface-variant uppercase md:px-space-sm"
    >
      {{ t('search.inTexts') }}
    </h3>
    <ul
      v-if="hits.length > 0"
      v-row-keys
      class="px-space-xs"
      aria-labelledby="search-texts"
      :aria-busy="!search.answered"
    >
      <li v-for="(hit, index) in hits" :key="hit.id">
        <RouterLink
          :to="{ name: 'page', params: { pageId: hit.id } }"
          :aria-current="hit.id === selectedId ? 'page' : undefined"
          class="flex min-h-11 items-start gap-space-sm rounded px-space-md py-space-sm text-on-surface hover:bg-surface-elevated aria-[current=page]:bg-surface-container-high focus-visible:outline-2 focus-visible:-outline-offset-2 focus-visible:outline-primary md:px-space-sm"
          :class="[
            enters && index === 0 ? 'bg-surface-elevated' : '',
            hit.id === justLeft ? 'animate-landed' : '',
          ]"
          :data-page-id="hit.id"
        >
          <PageIcon :icon="hit.page?.icon" :kind="hit.page?.kind" fallback />
          <span class="flex min-w-0 flex-1 flex-col gap-0.5">
            <span class="truncate text-body-sm"
              ><template v-for="(segment, i) in hit.title" :key="i"
                ><mark v-if="segment.match" :class="markClass">{{ segment.text }}</mark
                ><template v-else>{{ segment.text }}</template></template
              ><span v-if="hit.title.length === 0" class="text-on-surface-variant italic">{{
                t('tree.untitled')
              }}</span></span
            >
            <span
              v-if="hit.path"
              class="truncate text-label-xs font-normal text-on-surface-variant"
              data-testid="search-path"
              >{{ hit.path }}</span
            >
            <span
              v-if="hit.snippet.length > 0"
              class="line-clamp-2 text-label-md font-normal break-words text-on-surface-variant"
              data-testid="search-snippet"
              ><template v-for="(segment, i) in hit.snippet" :key="i"
                ><mark v-if="segment.match" :class="[markClass, 'font-semibold']">{{
                  segment.text
                }}</mark
                ><template v-else>{{ segment.text }}</template></template
              ></span
            >
          </span>
          <AppIcon
            v-if="enters && index === 0"
            name="enter"
            class="mt-0.5 text-on-surface-variant"
            data-testid="enter-hint"
          />
        </RouterLink>
      </li>
    </ul>
    <p
      v-if="note"
      class="px-space-md py-space-xs text-body-sm md:px-space-sm"
      :class="search.state === 'error' ? 'text-error' : 'text-on-surface-variant'"
      :role="search.state === 'error' ? 'alert' : undefined"
      data-testid="search-note"
    >
      {{ note }}
    </p>
  </section>
</template>
