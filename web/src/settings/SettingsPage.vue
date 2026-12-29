<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import { RouterView } from 'vue-router'
import PartTabs from '../components/PartTabs.vue'
import { useAuthStore } from '../stores/auth'
import { useTreeStore } from '../stores/tree'
import { useVersionStore } from '../stores/version'

/**
 * The settings (review finding 5.6), in parts that each have an address of their own, as the administrator's page has: the
 * person's own account (run B.9); the language and the theme; reminders (runs 2.6 and 2.10); the open workspace (run 2.1) and its history (run B.5b); and
 * which Inkpact runs (run B.8).
 */
const { t } = useI18n()
const auth = useAuthStore()
const tree = useTreeStore()
const versions = useVersionStore()

/** The account menu says under Settings that a newer release is out (run B.8): the part that says more is marked. */
const update = computed(() => (auth.user?.isAdmin ? (versions.info?.update ?? null) : null))

const parts = computed(() => [
  { name: 'settingsAccount', text: t('settings.tabs.account') },
  { name: 'settingsDisplay', text: t('settings.tabs.display') },
  { name: 'settingsReminders', text: t('settings.tabs.reminders') },
  ...(tree.workspace
    ? [
        { name: 'settingsWorkspace', text: t('settings.tabs.workspace') },
        { name: 'settingsHistory', text: t('settings.tabs.history') },
      ]
    : []),
  {
    name: 'settingsAbout',
    text: t('settings.tabs.about'),
    hint: update.value ? t('user.updateAvailable', { version: update.value.version }) : undefined,
  },
])
</script>

<template>
  <section class="mx-auto flex max-w-2xl flex-col gap-space-lg p-margin md:p-margin-desktop">
    <h1 class="text-headline-xl-mobile md:text-headline-xl">{{ t('settings.title') }}</h1>

    <PartTabs :label="t('settings.parts')" :parts="parts" />

    <RouterView />
  </section>
</template>
