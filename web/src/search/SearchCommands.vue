<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import AppIcon from '../components/AppIcon.vue'
import { vRowKeys } from '../components/rowKeys'
import { availableCommands, findCommands, type PaletteCommandId } from '../palette/commands'
import { useCurrentPageStore } from '../stores/currentPage'
import { useFavoritesStore } from '../stores/favorites'
import { useSearchStore } from '../stores/search'
import { useTreeStore } from '../stores/tree'

/** In the place of the lists, while a command is looked for: what the person can do from here. */
const emit = defineEmits<{ command: [id: PaletteCommandId] }>()

const { t } = useI18n()
const search = useSearchStore()
const tree = useTreeStore()
const favorites = useFavoritesStore()
const current = useCurrentPageStore()

const isMac = /Mac|iPhone|iPad/.test(globalThis.navigator?.userAgent ?? '')
const commandModifier = isMac ? '⌘+Option' : 'Ctrl+Alt'

// Static keys, so the unused-keys lint rule can see them.
const texts = computed<Record<string, string>>(() => ({
  'palette.commands.newPage': t('palette.commands.newPage'),
  'palette.commands.favoriteAdd': t('palette.commands.favoriteAdd'),
  'palette.commands.favoriteRemove': t('palette.commands.favoriteRemove'),
  'palette.commands.home': t('palette.commands.home'),
  'palette.commands.tags': t('palette.commands.tags'),
  'palette.commands.trash': t('palette.commands.trash'),
  'palette.commands.import': t('palette.commands.import'),
  'palette.commands.shortcuts': t('palette.commands.shortcuts'),
  'palette.commandDescriptions.newPage': t('palette.commandDescriptions.newPage'),
  'palette.commandDescriptions.favorite': t('palette.commandDescriptions.favorite'),
  'palette.commandDescriptions.home': t('palette.commandDescriptions.home'),
  'palette.commandDescriptions.tags': t('palette.commandDescriptions.tags'),
  'palette.commandDescriptions.trash': t('palette.commandDescriptions.trash'),
  'palette.commandDescriptions.import': t('palette.commandDescriptions.import'),
  'palette.commandDescriptions.shortcuts': t('palette.commandDescriptions.shortcuts'),
}))
const translate = (key: string) => texts.value[key] ?? key

const commands = computed(() => {
  const currentId = current.id
  return findCommands(
    availableCommands({
      canEdit: tree.canEdit,
      hasWorkspace: tree.workspace !== null,
      hasLiveCurrentPage:
        currentId !== null && !current.missing && !current.inTrash && tree.byId.has(currentId),
      favoritesReady: favorites.loaded && favorites.loadError === null,
      currentPageIsFavorite: currentId !== null && favorites.has(currentId),
    }),
    search.text,
    translate,
  )
})
defineExpose({ count: computed(() => commands.value.length) })
</script>

<template>
  <section aria-labelledby="search-commands" data-testid="search-commands">
    <h2
      id="search-commands"
      class="px-space-md pb-space-xs text-label-xs font-semibold text-on-surface-variant uppercase md:px-space-sm"
    >
      {{ t('search.scopes.commands') }}
    </h2>
    <ul v-if="commands.length > 0" v-row-keys class="px-space-xs" aria-labelledby="search-commands">
      <li v-for="(command, index) in commands" :key="command.id">
        <button
          type="button"
          class="flex min-h-11 w-full items-center gap-space-sm rounded px-space-sm py-space-xs text-start text-on-surface hover:bg-surface-elevated focus-visible:outline-2 focus-visible:-outline-offset-2 focus-visible:outline-primary"
          :class="search.enterOpens && index === 0 ? 'bg-surface-elevated' : ''"
          :data-command="command.id"
          @click="emit('command', command.id)"
        >
          <span class="min-w-0 flex-1">
            <span class="block text-body-sm">{{ translate(command.labelKey) }}</span>
            <span class="block text-label-xs font-normal text-on-surface-variant">{{
              translate(command.descriptionKey)
            }}</span>
          </span>
          <kbd
            v-if="command.shortcut === 'newPage'"
            class="shrink-0 rounded-sm bg-surface-container-high px-space-sm text-label-xs pointer-coarse:hidden"
            >{{ t('palette.keys.newPage', { commandModifier }) }}</kbd
          >
          <AppIcon
            v-if="search.enterOpens && index === 0"
            name="enter"
            class="text-on-surface-variant"
            data-testid="enter-hint"
          />
        </button>
      </li>
    </ul>
    <p
      v-else
      class="px-space-md py-space-xs text-body-sm break-words text-on-surface-variant md:px-space-sm"
      data-testid="search-note"
    >
      {{ t('palette.noCommands', { query: search.text }) }}
    </p>
  </section>
</template>
