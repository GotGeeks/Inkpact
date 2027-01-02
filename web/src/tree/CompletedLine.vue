<script setup lang="ts">
import { useI18n } from 'vue-i18n'
import AppIcon from '../components/AppIcon.vue'
import { indentClass } from './indent'
import TreeGuides from './TreeGuides.vue'
import type { CompletedRow } from './treeModel'

/** The line that the done to-dos of one place are folded away under. All of it is the button. */
defineProps<{
  row: CompletedRow
  /** The lines from the folders that it is in (`guidesOf`). */
  guides: readonly boolean[]
  tabbable: boolean
  /** The column of the drag handles is there, so the text stays in line with the rows around it. */
  handles?: boolean
  /** To-dos just went under this line: it is lit for a moment. Another number lights it again. */
  landed?: number
}>()
const emit = defineEmits<{ toggle: [] }>()

const { t, n } = useI18n()
</script>

<template>
  <li
    role="treeitem"
    :aria-level="row.level"
    :aria-setsize="row.setSize"
    :aria-posinset="row.position"
    :aria-expanded="row.expanded"
    aria-selected="false"
    :tabindex="tabbable ? 0 : -1"
    :data-line-id="row.completed"
    data-testid="tree-completed"
    class="relative isolate flex min-h-11 cursor-pointer items-center gap-space-xs rounded pe-space-md text-label-md text-on-surface-variant select-none hover:bg-surface-elevated focus-visible:outline-2 focus-visible:-outline-offset-2 focus-visible:outline-primary md:min-h-8"
    :class="indentClass(row.level, handles)"
    @click="emit('toggle')"
  >
    <span
      v-if="landed"
      :key="landed"
      aria-hidden="true"
      data-testid="completed-landed"
      class="absolute inset-0 -z-10 animate-landed rounded"
    />
    <TreeGuides :guides="guides" to="arrow" :open="row.expanded" :handles="handles" />
    <span class="flex size-6 shrink-0 items-center justify-center pointer-coarse:size-11">
      <AppIcon
        name="chevron"
        class="motion-safe:transition-transform motion-safe:duration-200"
        :class="row.expanded ? 'rotate-90' : ''"
      />
    </span>
    <!-- In the column of the icons, and round: a square would look like a box to tick. -->
    <span class="flex w-5 shrink-0 justify-center">
      <AppIcon name="completed" data-testid="completed-sign" />
    </span>
    <span class="min-w-0 truncate" data-testid="tree-title">{{
      t('todos.sections.completed')
    }}</span>
    <span class="rounded-full bg-surface-container-high px-space-sm text-label-xs">{{
      n(row.count)
    }}</span>
  </li>
</template>
