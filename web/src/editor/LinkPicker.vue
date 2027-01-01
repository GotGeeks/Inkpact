<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import AppButton from '../components/AppButton.vue'
import AppDialog from '../components/AppDialog.vue'
import AppIcon from '../components/AppIcon.vue'
import PageIcon from '../components/PageIcon.vue'
import SearchList from '../components/SearchList.vue'
import { useTreeStore } from '../stores/tree'
import { isAllowedLink, normalizeLinkHref, pageHref } from './links'
import { findPages, sharedTitles, type PageChoice } from './pageSearch'

const props = withDefaults(
  defineProps<{
    open: boolean
    /** The page being edited: not offered, a link to itself being no use. */
    pageId: string
    /** The text already is a link: the picker can take it away. */
    hasLink: boolean
    /** Page search needs the online workspace tree; web addresses still work offline. */
    pagesAvailable?: boolean
  }>(),
  { pagesAvailable: true },
)

const emit = defineEmits<{
  /** The address to put on the text: `/p/<id>` for a page, anything else as it is typed. */
  choose: [href: string]
  remove: []
  /** Closed without a choice (Escape, Cancel, a click outside). */
  cancel: []
}>()

const { t, n } = useI18n()
const tree = useTreeStore()

const query = ref('')

interface Option {
  /** What the text becomes a link to: a page's `/p/<id>`, or the address as typed. */
  id: string
  kind: 'address' | 'page'
  title: string
  /** The page's emoji, if it has one. */
  icon?: string
  parentTitle: string | null
  pageId?: string
}

/**
 * What the picker offers for some text: the address first when what was typed is one the editor allows (`http`, `https`,
 * `mailto`, or a page of this app), as it is what was typed, then the pages whose title contains it.
 */
function optionsFor(text: string): { options: Option[]; pages: PageChoice[] } {
  const typed = text.trim()
  const pages = props.pagesAvailable === false ? [] : findPages(tree.pages, typed, props.pageId)
  const address: Option[] =
    typed !== '' && isAllowedLink(typed)
      ? [{ id: normalizeLinkHref(typed), kind: 'address', title: typed, parentTitle: null }]
      : []
  return {
    pages,
    options: [
      ...address,
      ...pages.map((page) => ({
        id: pageHref(page.id),
        kind: 'page' as const,
        title: page.title,
        icon: page.icon,
        parentTitle: page.parentTitle,
        pageId: page.id,
      })),
    ],
  }
}

// Nothing is worked out while the picker is closed: it is always mounted, and the pages of a workspace can be many.
const offered = computed(() =>
  props.open ? optionsFor(query.value) : { options: [] as Option[], pages: [] as PageChoice[] },
)
const options = computed(() => offered.value.options)
const shared = computed(() => sharedTitles(offered.value.pages))

// A new open starts from nothing typed.
watch(
  () => props.open,
  (open) => {
    if (open) query.value = ''
  },
)
</script>

<template>
  <!-- Nothing opened this dialog to return the focus to: the editor puts it back where the text is, when the answer is in. -->
  <AppDialog
    :open="open"
    :title="t('editor.linkPicker.title')"
    :description="t('editor.linkPicker.description')"
    description-hidden
    data-testid="link-picker"
    data-editor-chrome
    @close="emit('cancel')"
    @closed.prevent
  >
    <SearchList
      v-slot="{ option }"
      v-model:query="query"
      :options="options"
      icon="link"
      :label="t('editor.linkPicker.field')"
      :list-label="t('editor.linkPicker.pages')"
      :empty="t('editor.linkPicker.empty')"
      :status="
        options.length
          ? t('editor.linkPicker.results', { count: n(options.length) }, options.length)
          : t('editor.linkPicker.empty')
      "
      data-testid="link-picker-input"
      @choose="emit('choose', $event.id)"
    >
      <AppIcon v-if="option.kind === 'address'" name="link" class="size-5" />
      <PageIcon v-else :icon="option.icon" fallback />
      <span class="flex min-w-0 flex-col" :data-link-kind="option.kind">
        <span class="truncate">
          <template v-if="option.kind === 'address'">{{
            t('editor.linkPicker.webAddress', { address: option.title })
          }}</template>
          <template v-else-if="option.title">{{ option.title }}</template>
          <span v-else class="text-on-surface-variant italic">{{ t('tree.untitled') }}</span>
        </span>
        <span
          v-if="option.pageId && shared.has(option.pageId) && option.parentTitle"
          class="truncate text-label-md text-on-surface-variant"
        >
          {{ t('editor.pageLink.in', { parent: option.parentTitle }) }}
        </span>
      </span>
    </SearchList>

    <template v-if="hasLink" #extra>
      <AppButton data-testid="link-picker-remove" @click="emit('remove')">{{
        t('editor.linkPicker.remove')
      }}</AppButton>
    </template>
  </AppDialog>
</template>
