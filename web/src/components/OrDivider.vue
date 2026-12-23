<script setup lang="ts">
import { useI18n } from 'vue-i18n'

/** Between two ways to do the same thing: a line with "or" in it. */
const { t } = useI18n()
</script>

<template>
  <p class="flex items-center gap-space-md text-body-sm text-on-surface-variant">
    <span class="h-px flex-1 bg-border-subtle" aria-hidden="true"></span>
    {{ t('oidc.or') }}
    <span class="h-px flex-1 bg-border-subtle" aria-hidden="true"></span>
  </p>
</template>
