<script setup lang="ts">
import { DialogOverlay } from 'reka-ui'

/**
 * What lies between a dialog and the screen behind it, which stays there as a blur. On the same level as the dialogs
 * (z-50) and before them in the document, so that it also covers the phone's menu when a dialog opens from there.
 */
</script>

<template>
  <DialogOverlay
    class="fixed inset-0 z-50 bg-surface-canvas/60 backdrop-blur-sm"
    data-testid="dialog-backdrop"
  />
</template>
