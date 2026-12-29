<script setup lang="ts">
import { computed, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { RouterView, useRoute } from 'vue-router'
import PartTabs from '../components/PartTabs.vue'
import { useAdminStatusStore } from '../stores/adminStatus'
import { useAuthStore } from '../stores/auth'
import ServerHealth from './ServerHealth.vue'

/**
 * The administrator's page (run 2.9): how the server is doing, and four parts that each have an address of their own. The
 * server refuses everyone else; this only says so instead of showing four errors.
 */
const { t } = useI18n()
const auth = useAuthStore()
const status = useAdminStatusStore()
const route = useRoute()

const parts = computed(() => [
  { name: 'adminPeople', text: t('admin.people.title') },
  { name: 'adminStorage', text: t('admin.storage.title') },
  { name: 'adminBackups', text: t('admin.backups.title') },
  { name: 'adminLog', text: t('admin.log.title') },
])

// Again with every part that opens: what the menu asked at the start of the session may be hours old, and a backup that was
// started here may be done by now.
watch(
  () => route.name,
  (name) => {
    if (parts.value.some((part) => part.name === name)) void status.load(true)
  },
  { immediate: true },
)
</script>

<template>
  <section class="mx-auto flex max-w-2xl flex-col gap-space-lg p-margin md:p-margin-desktop">
    <h1 class="text-headline-xl-mobile md:text-headline-xl">{{ t('admin.title') }}</h1>

    <template v-if="auth.user?.isAdmin">
      <ServerHealth />

      <PartTabs :label="t('admin.parts')" :parts="parts" />

      <RouterView />
    </template>
    <p v-else class="text-body-lg text-on-surface-variant" data-testid="admin-only">
      {{ t('admin.only') }}
    </p>
  </section>
</template>
