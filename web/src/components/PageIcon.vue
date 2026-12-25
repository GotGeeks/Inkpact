<script setup lang="ts">
import AppIcon from './AppIcon.vue'

/**
 * A page's own icon (an emoji, issue 54), before its title. It is decoration: the title names the page, so a screen reader
 * leaves it out. With `fallback`, a page without one gets the sign of a page, for lists that show a sign in each row.
 */
defineProps<{ icon?: string | null; fallback?: boolean }>()
</script>

<template>
  <span
    v-if="icon"
    aria-hidden="true"
    data-testid="page-icon"
    class="inline-flex min-w-5 shrink-0 items-center justify-center leading-none"
    >{{ icon }}</span
  >
  <AppIcon v-else-if="fallback" name="page" />
</template>
