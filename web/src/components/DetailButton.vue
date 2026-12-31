<script setup lang="ts">
import { useTemplateRef } from 'vue'
import AppIcon from './AppIcon.vue'

/**
 * A quiet button in the row of details under a page's title, for one the page does not have yet: a due date, a tag, an
 * icon. No edge and no background, so that a page without details shows its title and its text and little else; a detail
 * the page has is a pill. 44 pixels high for a finger, 32 for a mouse. The negative margin puts its icon, not its edge,
 * in line with the title above.
 */
defineProps<{ icon?: InstanceType<typeof AppIcon>['$props']['name'] }>()

const button = useTemplateRef<HTMLButtonElement>('button')
defineExpose({ focus: () => button.value?.focus() })
</script>

<template>
  <button
    ref="button"
    type="button"
    class="-ml-space-sm flex min-h-8 items-center gap-1.5 rounded px-space-sm text-label-md text-outline hover:bg-surface-elevated hover:text-on-surface focus-visible:outline-2 focus-visible:outline-primary pointer-coarse:min-h-11"
  >
    <AppIcon v-if="icon" :name="icon" />
    <slot />
  </button>
</template>
