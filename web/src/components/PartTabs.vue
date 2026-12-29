<script setup lang="ts">
import { useId } from 'vue'
import { RouterLink } from 'vue-router'

/**
 * The tabs of a screen in parts (the administration, the settings): links, as each part has an address of its own. A part with
 * a hint has the account menu's dot, and the hint describes its link.
 */
defineProps<{
  label: string
  parts: { name: string; text: string; hint?: string }[]
}>()
const id = useId()
</script>

<template>
  <nav :aria-label="label" class="border-b border-border-subtle">
    <ul class="flex flex-wrap gap-x-space-xs">
      <li v-for="part in parts" :key="part.name">
        <RouterLink
          :to="{ name: part.name }"
          :aria-describedby="part.hint ? `${id}-${part.name}` : undefined"
          class="-mb-px flex min-h-11 items-center gap-space-xs border-b-2 border-transparent px-space-md text-label-md text-on-surface-variant hover:text-on-surface focus-visible:outline-2 focus-visible:-outline-offset-2 focus-visible:outline-primary aria-[current=page]:border-primary aria-[current=page]:text-primary"
          >{{ part.text
          }}<span
            v-if="part.hint"
            aria-hidden="true"
            class="size-2 shrink-0 rounded-full bg-primary"
          ></span
        ></RouterLink>
        <span v-if="part.hint" :id="`${id}-${part.name}`" hidden>{{ part.hint }}</span>
      </li>
    </ul>
  </nav>
</template>
