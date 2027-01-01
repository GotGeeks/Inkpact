<script setup lang="ts">
import BrandLogo from './BrandLogo.vue'
import LanguageSwitch from './LanguageSwitch.vue'

defineProps<{ title: string; intro?: string }>()
</script>

<template>
  <main
    class="mx-auto flex min-h-screen w-full max-w-md flex-col justify-center gap-space-xl p-margin md:p-margin-desktop"
  >
    <header class="flex flex-col gap-space-sm">
      <p class="flex pb-space-md"><BrandLogo tile /></p>
      <h1 class="text-headline-xl-mobile md:text-headline-xl">{{ title }}</h1>
      <p v-if="intro" class="text-body-lg text-on-surface-variant">{{ intro }}</p>
    </header>
    <slot />
    <footer>
      <LanguageSwitch />
    </footer>
  </main>
</template>
