<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import AppIcon from '../components/AppIcon.vue'
import { useTreeStore } from '../stores/tree'
import type { PageChange, PageNode } from '../tree/types'
import { isDone } from './todo'

/**
 * The box that ticks a to-do (run 2.5), wherever a to-do is listed: a control of its own, never inside the page's link.
 * Someone who may only read the page sees whether it is done and cannot change it.
 */
const props = defineProps<{
  page: PageNode
  readOnly?: boolean
  /**
   * In the sidebar, the column that it has: that of the icon, or that of the arrow. It is no stop for the Tab key there, as
   * the row has the space bar. A click leaves the focus where it was, so that the arrow keys go on from there.
   */
  inTree?: 'icon' | 'arrow'
  /** In front of the title on the to-do's own page: larger, as the title is, with its edge in line with the text below. */
  onPage?: boolean
}>()
const emit = defineEmits<{
  /** The box was pressed, and the page is about to change. */
  press: []
  /** The server's answer, for a page the tree does not hold (one shared from another workspace). */
  changed: [change: PageChange]
}>()

const { t } = useI18n()
const tree = useTreeStore()

const done = computed(() => isDone(props.page))

async function toggle(event: Event) {
  const box = event.target as HTMLInputElement
  emit('press')
  const change = await tree.setTodo(props.page.id, { completed: box.checked })
  if (change) emit('changed', change)
  // The box shows what the page is now: after a refusal the binding may not have changed, so the box is set here.
  box.checked = done.value
}
</script>

<template>
  <!-- The label is the target, 44 px for a finger on a phone; the box itself stays small, and stands under the icons
       of the rows without one. -->
  <label
    class="flex shrink-0 cursor-pointer items-center"
    :class="
      inTree === 'icon'
        ? // Wider than the column of the icon, so it takes a part of the empty one of the arrow, with the box at its end.
          'ms-6 size-6 justify-end pe-0.5 pointer-coarse:size-11 pointer-coarse:pe-px'
        : inTree === 'arrow'
          ? 'size-6 justify-center pointer-coarse:size-11'
          : onPage
            ? '-ml-1.5 size-9 justify-center md:-ml-space-sm md:size-10 pointer-coarse:-ml-2.5 pointer-coarse:size-11'
            : '-ml-space-xs size-11 justify-center md:ml-0 md:size-9'
    "
    @mousedown="inTree && $event.preventDefault()"
  >
    <span class="relative flex">
      <input
        type="checkbox"
        :checked="done"
        :disabled="readOnly"
        :aria-label="t('todos.doneLabel', { title: page.title || t('tree.untitled') })"
        :tabindex="inTree ? -1 : undefined"
        class="peer cursor-pointer appearance-none rounded-sm border-2 border-outline bg-surface-canvas checked:border-primary checked:bg-primary hover:border-primary focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-primary disabled:cursor-default disabled:hover:border-outline"
        :class="inTree ? 'size-4 pointer-coarse:size-4.5' : onPage ? 'size-6' : 'size-5'"
        :data-testid="onPage ? 'page-todo-done' : 'todo-checkbox'"
        @change="toggle"
      />
      <AppIcon
        name="check"
        class="pointer-events-none invisible absolute inset-0 size-full scale-0 p-0.5 text-on-primary peer-checked:visible peer-checked:scale-100 motion-safe:transition-transform motion-safe:duration-200"
      />
    </span>
  </label>
</template>
