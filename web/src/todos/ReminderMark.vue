<script setup lang="ts">
import { useI18n } from 'vue-i18n'
import AppIcon from '../components/AppIcon.vue'

/**
 * A small bell on a to-do's row in a list (run 2.6): the person has a reminder of it. State only, never a button, so the
 * row stays one link; a screen reader hears it in words.
 */
const { t } = useI18n()
</script>

<template>
  <span class="flex shrink-0 items-center text-on-surface-variant" data-testid="todo-reminder">
    <AppIcon name="bell" />
    <span class="sr-only">{{ t('todos.reminderOn') }}</span>
  </span>
</template>
