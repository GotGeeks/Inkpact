<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import AppDialog from '../components/AppDialog.vue'
import SearchList from '../components/SearchList.vue'
import { useTagsStore } from '../stores/tags'
import { cleanTagName, findTags, hasExactMatch } from './tagSearch'
import type { TagRef } from './types'

/**
 * The tags of one page: every tag of the workspace, with a check mark on those the page has. A press puts one on the page or
 * takes it off, and a name that is new makes a tag. It only asks for that (`toggle`): the page's row of tags has the
 * requests, and says here what the page has now.
 */
const props = defineProps<{ open: boolean; tags: readonly TagRef[] }>()
const emit = defineEmits<{
  /** `id` is null for a tag that is still to be made. */
  toggle: [tag: { id: string | null; name: string }]
  close: []
  closed: [event: Event]
}>()

const { t, n } = useI18n()
const store = useTagsStore()

const CREATE = 'create'
const query = ref('')
/** What was done last, for someone who does not see the check marks. */
const said = ref('')

/**
 * The tags at the top of the list: those the page had when the dialog opened. They stay there when they are taken off, and
 * one that is put on lower in the list stays where it is, so that nothing moves under a finger. Only a tag whose name
 * was typed comes to the top, as the list is another one by then.
 */
const first = ref<TagRef[]>([])
const typed = new Set<string>()
const all = computed<TagRef[]>(() => {
  const top = new Set(first.value.map((tag) => tag.id))
  return [...first.value, ...store.items.filter((tag) => !top.has(tag.id))]
})
const chosen = computed(() => new Set(props.tags.map((tag) => tag.id)))

// "Create tag" first, when it would be offered at all: never for an empty field, and never when a tag of this name
// already exists by the server's rule (case ignored, accents not), since typing it would then just pick that tag.
const options = computed<TagRef[]>(() => {
  const name = cleanTagName(query.value)
  const create = name !== '' && !hasExactMatch(all.value, name) ? [{ id: CREATE, name }] : []
  return [...create, ...findTags(all.value, query.value)]
})

const empty = computed(() => {
  if (store.loadError) return t('tags.dialog.loadFailed')
  return store.loaded ? t('tags.dialog.empty') : t('tags.loading')
})
const status = computed(() => {
  if (query.value.trim() !== '')
    return t('tags.dialog.results', { count: n(options.value.length) }, options.value.length)
  return said.value || (options.value.length === 0 ? empty.value : '')
})

watch(
  () => props.open,
  (open) => {
    if (!open) return
    query.value = ''
    said.value = ''
    typed.clear()
    first.value = [...props.tags]
    void store.ensureLoaded().catch(() => undefined)
  },
  { immediate: true },
)

const nameKey = (name: string) => cleanTagName(name).toLowerCase()
watch(
  () => props.tags,
  (tags) => {
    for (const tag of tags)
      if (typed.delete(nameKey(tag.name)) && !first.value.some(({ id }) => id === tag.id))
        first.value = [tag, ...first.value]
  },
)

function choose(option: TagRef) {
  const on = !chosen.value.has(option.id)
  // The list of what was typed is done: the field is ready for the next one.
  if (query.value !== '') {
    if (on) typed.add(nameKey(option.name))
    query.value = ''
  }
  said.value = on
    ? t('tags.dialog.added', { name: option.name })
    : t('tags.dialog.removed', { name: option.name })
  emit('toggle', { id: option.id === CREATE ? null : option.id, name: option.name })
}
</script>

<template>
  <AppDialog
    :open="open"
    :title="t('tags.dialog.title')"
    :description="t('tags.dialog.description')"
    dismiss="close"
    data-testid="tags-dialog"
    @close="emit('close')"
    @closed="emit('closed', $event)"
  >
    <!-- With nothing typed, Enter is for someone who is done, and takes no tag off the page by accident. -->
    <SearchList
      v-slot="{ option }"
      v-model:query="query"
      :options="options"
      icon="tag"
      :label="t('tags.dialog.field')"
      :list-label="t('tags.label')"
      :empty="empty"
      :status="status"
      :chosen="chosen"
      :start-at-first="query.trim() !== ''"
      data-testid="tags-field"
      @choose="choose"
      @done="emit('close')"
    >
      <span class="min-w-0 wrap-anywhere">{{
        option.id === CREATE ? t('tags.create', { name: option.name }) : option.name
      }}</span>
    </SearchList>
  </AppDialog>
</template>
