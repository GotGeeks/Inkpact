<script setup lang="ts">
import { computed, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { applyLocale, locales, type Locale } from '../i18n'
import { browserEnvironment, followLocale } from '../push/devicePush'
import { useSettingsStore } from '../stores/settings'
import { applyTheme, detectTheme, themes, type Theme } from '../theme'

/** The language and the theme. Both are for this browser, which keeps them, and take effect at once: there is nothing to save. */
const { t, locale } = useI18n()
const settings = useSettingsStore()

// Static keys, so the unused-keys lint rule can see them.
const languageNames = computed(() => ({ en: t('language.en'), nl: t('language.nl') }))
const themeNames = computed(() => ({
  system: t('theme.system'),
  light: t('theme.light'),
  dark: t('theme.dark'),
}))

function chooseLocale(next: Locale) {
  settings.setLocale(next)
  locale.value = next
  applyLocale(next)
  // This device's reminders come in the new language from now on.
  void followLocale(browserEnvironment(), next).catch((caught: unknown) =>
    console.error('The language of reminders could not be changed', caught),
  )
}

const theme = ref<Theme>(detectTheme())

function chooseTheme(next: Theme) {
  theme.value = next
  applyTheme(next)
}

const choice = 'flex min-h-11 items-center gap-space-sm text-body-lg md:min-h-9'
const radio =
  'size-5 shrink-0 accent-primary focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-primary'
</script>

<template>
  <section
    aria-labelledby="display-settings"
    class="flex flex-col gap-space-md"
    data-testid="display-settings"
  >
    <h2 id="display-settings" class="text-headline-sm">{{ t('settings.display.title') }}</h2>
    <p class="text-body-sm text-on-surface-variant">{{ t('settings.display.description') }}</p>

    <fieldset class="flex flex-col gap-space-xs">
      <legend class="mb-space-sm text-label-md">{{ t('language.label') }}</legend>
      <label v-for="code in locales" :key="code" :lang="code" :class="choice">
        <input
          type="radio"
          name="language"
          :value="code"
          :checked="locale === code"
          :class="radio"
          @change="chooseLocale(code)"
        />
        {{ languageNames[code] }}
      </label>
    </fieldset>

    <fieldset class="flex flex-col gap-space-xs">
      <legend class="mb-space-sm text-label-md">{{ t('theme.label') }}</legend>
      <label v-for="option in themes" :key="option" :class="choice">
        <input
          type="radio"
          name="theme"
          :value="option"
          :checked="theme === option"
          :class="radio"
          @change="chooseTheme(option)"
        />
        {{ themeNames[option] }}
      </label>
    </fieldset>
  </section>
</template>
