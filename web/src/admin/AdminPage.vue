<script setup lang="ts">
import { computed, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { RouterLink, RouterView, useRoute } from 'vue-router'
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

      <nav :aria-label="t('admin.parts')" class="border-b border-border-subtle">
        <ul class="flex flex-wrap gap-x-space-xs">
          <li v-for="part in parts" :key="part.name">
            <RouterLink
              :to="{ name: part.name }"
              class="-mb-px flex min-h-11 items-center border-b-2 border-transparent px-space-md text-label-md text-on-surface-variant hover:text-on-surface focus-visible:outline-2 focus-visible:-outline-offset-2 focus-visible:outline-primary aria-[current=page]:border-primary aria-[current=page]:text-primary"
              >{{ part.text }}</RouterLink
            >
          </li>
        </ul>
      </nav>

      <RouterView />
    </template>
    <p v-else class="text-body-lg text-on-surface-variant" data-testid="admin-only">
      {{ t('admin.only') }}
    </p>
  </section>
</template>
