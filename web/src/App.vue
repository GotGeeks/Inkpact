<script setup lang="ts">
import { RouterView } from 'vue-router'
import { useDocumentTitle } from './composables/useDocumentTitle'
import { useFavicon } from './composables/useFavicon'
import PwaNotice from './pwa/PwaNotice.vue'

useDocumentTitle()
useFavicon()
</script>

<template>
  <RouterView />
  <PwaNotice />
</template>
