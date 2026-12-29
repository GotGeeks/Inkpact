<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import { useTreeStore } from '../stores/tree'
import type { PageNode } from '../tree/types'
import { isDone } from './todo'

/**
 * The box that ticks a to-do (run 2.5), wherever a to-do is listed: a control of its own, never inside the page's link.
 * Someone who may only read the page sees whether it is done and cannot change it.
 */
const props = defineProps<{ page: PageNode; readOnly?: boolean }>()
/** Said as soon as the tree shows the change, before the server answers: a list may move the row away. */
const emit = defineEmits<{ toggled: [] }>()

const { t } = useI18n()
const tree = useTreeStore()

const done = computed(() => isDone(props.page))

async function toggle(event: Event) {
  const box = event.target as HTMLInputElement
  const saved = tree.setTodo(props.page.id, { completed: box.checked })
  emit('toggled')
  await saved
  // The box shows what the page is now: after a refusal the binding may not have changed, so the box is set here.
  box.checked = done.value
}
</script>

<template>
  <!-- The label is the target, 44 px for a finger on a phone; the box itself stays small, and stands under the icons
       of the rows without one. -->
  <label
    class="-ml-space-xs flex size-11 shrink-0 cursor-pointer items-center justify-center md:ml-0 md:size-9"
  >
    <input
      type="checkbox"
      :checked="done"
      :disabled="readOnly"
      :aria-label="t('todos.doneLabel', { title: page.title || t('tree.untitled') })"
      class="size-5 cursor-pointer accent-primary disabled:cursor-default"
      data-testid="todo-checkbox"
      @change="toggle"
    />
  </label>
</template>
