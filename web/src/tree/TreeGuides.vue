<script setup lang="ts">
import { computed } from 'vue'
import { MAX_INDENT } from './indent'

/**
 * The thin lines in front of a row of the tree, from just below a folder's arrow down to each thing in it. They only show
 * what the indent and `aria-level` say already. Each row draws its own piece, and the rows touch.
 */
const props = defineProps<{
  /** For each level from the second to that of the row: whether something of that level comes below (`guidesOf`). */
  guides: readonly boolean[]
  /** The first thing in the row, which the line goes on to: each has a column of its own, and a row can leave some empty. */
  to: 'arrow' | 'box' | 'icon' | 'title'
  /** Something in this row is shown below it: the line to that begins just below its arrow. */
  open?: boolean
  /** The column of the drag handles is there. */
  handles?: boolean
}>()

const reach = {
  arrow: 'w-2',
  box: 'w-1.5 pointer-coarse:w-1',
  icon: 'w-7.5 pointer-coarse:w-9.5',
  title: 'w-13 pointer-coarse:w-15.5',
}

/** Past the deepest indent the rows stay below each other, and so does the line to them. */
const cells = computed(() => {
  const most = MAX_INDENT - 1
  const { guides } = props
  return guides.length > most ? [...guides.slice(0, most - 1), guides.at(-1)!] : guides
})
const begins = computed(() => props.open && props.guides.length < MAX_INDENT - 1)
</script>

<template>
  <!-- It starts under the middle of the arrow of the first level, and each level is a step of the indent further. The colour lets
       the row's through, to show on a selected one too, so no two pieces may lie over each other. -->
  <span
    v-if="cells.length > 0 || begins"
    aria-hidden="true"
    class="pointer-events-none absolute inset-y-0 flex"
    :class="handles ? 'start-15.5' : 'start-3.5 pointer-coarse:start-5.5'"
    data-testid="tree-guides"
  >
    <span v-for="(goesOn, i) in cells" :key="i" class="relative w-4 shrink-0">
      <span
        v-if="goesOn || i === cells.length - 1"
        class="absolute start-0 top-0 border-s border-outline/50"
        :class="goesOn ? 'bottom-0' : 'h-1/2'"
        data-testid="guide-down"
      />
      <span
        v-if="i === cells.length - 1"
        class="absolute top-1/2 border-t border-outline/50"
        :class="[reach[to], goesOn ? 'start-px' : 'start-0']"
        data-testid="guide-branch"
      />
    </span>
    <!-- The point of the open arrow is 2 px below the middle of the row. The line leaves a little space, as a branch does. -->
    <span v-if="begins" class="relative w-4 shrink-0">
      <span
        class="absolute start-0 top-1/2 bottom-0 mt-1.5 border-s border-outline/50"
        data-testid="guide-begin"
      />
    </span>
  </span>
</template>
