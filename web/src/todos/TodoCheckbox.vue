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

const { t } = useI18n()
const tree = useTreeStore()

const done = computed(() => isDone(props.page))

function toggle(event: Event) {
  const checked = (event.target as HTMLInputElement).checked
  void tree.setTodo(props.page.id, { completed: checked })
}
</script>

<template>
  <!-- 44 px for a finger on a phone, as the settings' boxes are; the label is the larger target with a mouse. -->
  <label class="flex size-11 shrink-0 cursor-pointer items-center justify-center md:size-9">
    <input
      type="checkbox"
      :checked="done"
      :disabled="readOnly"
      :aria-label="t('todos.doneLabel', { title: page.title || t('tree.untitled') })"
      class="size-11 cursor-pointer accent-primary disabled:cursor-default md:size-5"
      data-testid="todo-checkbox"
      @change="toggle"
    />
  </label>
</template>
