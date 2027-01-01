<script setup lang="ts">
import { DropdownMenuItem } from 'reka-ui'
import AppIcon from './AppIcon.vue'
import { menuItem } from './menu'

/** Something to do, in an AppMenu: an icon and what it is called. `danger`: it takes something away. */
defineProps<{ icon: InstanceType<typeof AppIcon>['$props']['name']; danger?: boolean }>()
const emit = defineEmits<{ select: [event: Event] }>()
defineSlots<{ default(): unknown }>()
</script>

<template>
  <DropdownMenuItem
    :class="[menuItem, danger ? 'text-error data-[highlighted]:bg-error/10' : '']"
    @select="emit('select', $event)"
  >
    <AppIcon :name="icon" :class="danger ? '' : 'text-on-surface-variant'" />
    <span class="min-w-0 flex-1"><slot /></span>
  </DropdownMenuItem>
</template>
