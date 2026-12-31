<script setup lang="ts">
import { onMounted, useTemplateRef } from 'vue'
import { useI18n } from 'vue-i18n'
import AppIcon from '../components/AppIcon.vue'

/** The field above the list of pages that narrows it to the titles with this in them (run 2.10c). */
const text = defineModel<string>({ required: true })
defineProps<{
  /** How many were found, as the person writes numbers; null while nothing is typed. */
  found: string | null
  count: number
}>()
const emit = defineEmits<{ close: []; down: [] }>()

const { t } = useI18n()
const field = useTemplateRef<HTMLInputElement>('field')
onMounted(() => field.value?.focus())
</script>

<template>
  <!-- Escape is kept here: it would close the phone's menu as well. -->
  <div class="px-space-md md:px-space-sm" @keydown.esc.prevent.stop="emit('close')">
    <div
      class="flex items-center rounded border border-border-subtle bg-surface-canvas ps-space-sm focus-within:outline-2 focus-within:-outline-offset-1 focus-within:outline-primary"
    >
      <AppIcon name="filter" class="text-on-surface-variant" />
      <input
        ref="field"
        v-model="text"
        type="text"
        autocomplete="off"
        maxlength="500"
        :aria-label="t('tree.filterLabel')"
        :placeholder="t('tree.filterLabel')"
        data-testid="tree-filter"
        class="min-h-11 min-w-0 flex-1 bg-transparent px-space-sm text-body-sm text-on-surface outline-none placeholder:text-on-surface-variant md:min-h-8"
        @keydown.down.prevent="emit('down')"
      />
      <button
        type="button"
        :aria-label="t('tree.filterClose')"
        class="flex size-11 shrink-0 items-center justify-center rounded text-on-surface-variant hover:bg-surface-elevated focus-visible:outline-2 focus-visible:-outline-offset-2 focus-visible:outline-primary md:size-8"
        @click="emit('close')"
      >
        <AppIcon name="close" />
      </button>
    </div>
    <p class="sr-only" role="status">
      {{ found === null ? '' : t('tree.filterFound', { count: found }, count) }}
    </p>
  </div>
</template>
