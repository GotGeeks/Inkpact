<script setup lang="ts">
import {
  DialogClose,
  DialogContent,
  DialogDescription,
  DialogPortal,
  DialogRoot,
  DialogTitle,
} from 'reka-ui'
import { useI18n } from 'vue-i18n'
import AppIcon from '../components/AppIcon.vue'
import DialogBackdrop from '../components/DialogBackdrop.vue'
import { useSearchStore } from '../stores/search'
import ShortcutHelp from './ShortcutHelp.vue'

/** Every keyboard shortcut of the app, over the page. */
const { t } = useI18n()
const search = useSearchStore()
</script>

<template>
  <DialogRoot :open="search.helpOpen" @update:open="(open: boolean) => !open && search.hideHelp()">
    <DialogPortal>
      <DialogBackdrop />
      <DialogContent
        class="fixed inset-0 z-50 flex flex-col bg-surface-panel text-on-surface outline-none md:inset-auto md:start-1/2 md:top-[10dvh] md:max-h-[70dvh] md:w-[min(40rem,calc(100vw-2rem))] md:-translate-x-1/2 md:rounded-lg md:border md:border-border-subtle md:shadow-lg"
        data-testid="shortcut-dialog"
      >
        <div class="flex items-center justify-between border-b border-border-subtle p-space-md">
          <DialogTitle class="text-headline-sm">{{ t('palette.shortcutHelpTitle') }}</DialogTitle>
          <DialogClose
            :aria-label="t('palette.shortcutHelpClose')"
            class="flex size-11 shrink-0 items-center justify-center rounded text-on-surface hover:bg-surface-elevated focus-visible:outline-2 focus-visible:outline-primary md:size-9"
          >
            <AppIcon name="close" class="size-5" />
          </DialogClose>
        </div>
        <DialogDescription class="sr-only">{{
          t('palette.shortcutHelpDescription')
        }}</DialogDescription>
        <ShortcutHelp />
      </DialogContent>
    </DialogPortal>
  </DialogRoot>
</template>
