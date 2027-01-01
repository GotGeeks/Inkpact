<script setup lang="ts">
import { useI18n } from 'vue-i18n'
import { LOGO_FILE, MARK_VIEW_BOX, MIRROR, NAME_PARTS, TINE } from '../brand/mark'

/**
 * Inkpact's logo: the mark and the name in its two tones. `tile` is the large one, with the mark on its tile, for a screen
 * that has nothing else of the app on it (signing in, a link that ended); without it the logo fits a line of the sidebar.
 * For a screen reader it is one picture called "Inkpact", so that the name is not read in two parts.
 */
defineProps<{ tile?: boolean }>()
const { t } = useI18n()
</script>

<template>
  <span
    role="img"
    :aria-label="t('app.name')"
    class="inline-flex items-center font-bold whitespace-nowrap text-on-surface"
    :class="tile ? 'gap-space-md text-headline-lg' : 'gap-space-sm text-headline-sm'"
  >
    <img v-if="tile" :src="LOGO_FILE" alt="" class="size-10" />
    <svg v-else class="h-5 w-auto shrink-0" :viewBox="MARK_VIEW_BOX" focusable="false">
      <path class="fill-brand-ink" :d="TINE" />
      <path class="fill-brand-pact" :transform="MIRROR" :d="TINE" />
    </svg>
    <span class="font-bold"
      >{{ NAME_PARTS[0] }}<span class="text-primary">{{ NAME_PARTS[1] }}</span></span
    >
  </span>
</template>
