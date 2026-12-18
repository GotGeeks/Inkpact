<script setup lang="ts">
import { useI18n } from 'vue-i18n'
import AppIcon from '../components/AppIcon.vue'
import { useTreeStore } from '../stores/tree'

/** Makes the page a to-do, or a normal page again (run 2.5); pressed while it is one. */
const props = defineProps<{ pageId: string; isTodo: boolean }>()

const { t } = useI18n()
const tree = useTreeStore()

function toggle() {
  void tree.setTodo(props.pageId, { isTodo: !props.isTodo })
}
</script>

<template>
  <button
    type="button"
    :aria-pressed="isTodo"
    :aria-label="t('todos.toggle')"
    :title="isTodo ? t('todos.makeNormal') : t('todos.make')"
    data-testid="page-todo-toggle"
    :class="[
      'flex size-11 shrink-0 items-center justify-center rounded hover:bg-surface-elevated focus-visible:outline-2 focus-visible:outline-primary md:size-9',
      isTodo ? 'text-primary' : 'text-on-surface-variant',
    ]"
    @click="toggle"
  >
    <AppIcon :name="isTodo ? 'todoDone' : 'todo'" class="size-5" />
  </button>
</template>
