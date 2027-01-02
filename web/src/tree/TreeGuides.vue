<script setup lang="ts">
import { computed } from 'vue'
import { MAX_INDENT } from './indent'

/**
 * The dotted lines in front of a row of the tree, from the arrow of a folder down to each thing in it. They only show what
 * the indent and `aria-level` say already. Each row draws its own piece, and the rows touch.
 */
const props = defineProps<{
  /** For each level from the second to that of the row: whether something of that level comes below (`guidesOf`). */
  guides: readonly boolean[]
  /** Nothing is in the place of the arrow: the line goes on to the icon or the title. */
  long?: boolean
  /** The column of the drag handles is there. */
  handles?: boolean
}>()

/** Past the deepest indent the rows stay below each other, and so does the line to them. */
const cells = computed(() => {
  const most = MAX_INDENT - 1
  const { guides } = props
  return guides.length > most ? [...guides.slice(0, most - 1), guides.at(-1)!] : guides
})
</script>

<template>
  <!-- It starts under the middle of the arrow of the first level, and each level is a step of the indent further. -->
  <span
    v-if="cells.length > 0"
    aria-hidden="true"
    class="pointer-events-none absolute inset-y-0 flex"
    :class="handles ? 'start-15.5' : 'start-3.5 pointer-coarse:start-5.5'"
    data-testid="tree-guides"
  >
    <span v-for="(goesOn, i) in cells" :key="i" class="relative w-4 shrink-0">
      <span
        v-if="goesOn || i === cells.length - 1"
        class="absolute start-0 top-0 border-s border-dotted border-outline"
        :class="goesOn ? 'bottom-0' : 'h-1/2'"
      />
      <span
        v-if="i === cells.length - 1"
        class="absolute start-0 top-1/2 border-t border-dotted border-outline"
        :class="long ? 'w-7 pointer-coarse:w-9.5' : 'w-1.5 pointer-coarse:w-1'"
      />
    </span>
  </span>
</template>
