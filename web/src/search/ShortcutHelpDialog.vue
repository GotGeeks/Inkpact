<script setup lang="ts">
import { useI18n } from 'vue-i18n'
import AppDialog from '../components/AppDialog.vue'
import { useSearchStore } from '../stores/search'
import ShortcutHelp from './ShortcutHelp.vue'

/** Every keyboard shortcut of the app, over the page. */
const { t } = useI18n()
const search = useSearchStore()
</script>

<template>
  <AppDialog
    :open="search.helpOpen"
    :title="t('palette.shortcutHelpTitle')"
    :description="t('palette.shortcutHelpDescription')"
    description-hidden
    size="large"
    dismiss="close"
    data-testid="shortcut-dialog"
    @close="search.hideHelp()"
  >
    <ShortcutHelp />
  </AppDialog>
</template>
