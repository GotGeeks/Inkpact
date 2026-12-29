<script setup lang="ts">
import { useI18n } from 'vue-i18n'
import { useRouter } from 'vue-router'
import AppButton from '../components/AppButton.vue'
import { useExport } from '../composables/useExport'
import { useTreeStore } from '../stores/tree'

/** Notes into the open workspace, for whoever may change it, and out of it again, for everyone who can read it. */
defineProps<{ workspaceId: string }>()
const { t } = useI18n()
const router = useRouter()
const tree = useTreeStore()
const exportWorkspace = useExport()
</script>

<template>
  <div class="flex flex-col gap-space-sm" data-testid="import-export">
    <h3 class="text-label-md">
      {{
        tree.canEdit ? t('settings.importExport.title') : t('settings.importExport.titleExportOnly')
      }}
    </h3>

    <template v-if="tree.canEdit">
      <p id="import-hint" class="text-body-sm text-on-surface-variant">
        {{ t('settings.importExport.importHint') }}
      </p>
      <AppButton
        class="self-start"
        aria-describedby="import-hint"
        @click="router.push({ name: 'import' })"
      >
        {{ t('import.menu') }}
      </AppButton>
    </template>

    <p id="export-hint" class="text-body-sm text-on-surface-variant">{{ t('export.hint') }}</p>
    <AppButton
      class="self-start"
      aria-describedby="export-hint"
      data-testid="export-everything"
      @click="exportWorkspace(workspaceId)"
    >
      {{ t('export.menu') }}
    </AppButton>
  </div>
</template>
