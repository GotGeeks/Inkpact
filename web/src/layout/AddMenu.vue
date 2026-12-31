<script setup lang="ts">
import {
  DropdownMenuContent,
  DropdownMenuItem,
  DropdownMenuLabel,
  DropdownMenuPortal,
  DropdownMenuRoot,
  DropdownMenuTrigger,
} from 'reka-ui'
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import AppIcon from '../components/AppIcon.vue'
import { useTreeStore } from '../stores/tree'
import type { NewPageKind } from '../tree/types'

/**
 * The button that asks what to add, and says into which folder when one is selected (run 2.10c). In the bar of the phone's menu
 * it is round and opens upwards, close to the thumb; `compact` is the small one above the list in the sidebar.
 */
defineProps<{ compact?: boolean }>()
const emit = defineEmits<{ add: [kind: NewPageKind] }>()

const { t } = useI18n()
const tree = useTreeStore()

const kinds = computed(() => [
  { kind: 'page' as const, icon: 'page' as const, title: t('add.page'), hint: t('add.pageHint') },
  {
    kind: 'todo' as const,
    icon: 'todoDone' as const,
    title: t('add.todo'),
    hint: t('add.todoHint'),
  },
  {
    kind: 'folder' as const,
    icon: 'folder' as const,
    title: t('add.folder'),
    hint: t('add.folderHint'),
  },
])

let chosen = false

function choose(kind: NewPageKind) {
  chosen = true
  emit('add', kind)
}

/** The title field of what was made takes the focus. When nothing was chosen, it goes back to the button. */
function onCloseAutoFocus(event: Event) {
  if (chosen) event.preventDefault()
  chosen = false
}
</script>

<template>
  <DropdownMenuRoot>
    <DropdownMenuTrigger as-child>
      <button
        type="button"
        :aria-label="t('add.button')"
        class="group flex shrink-0 items-center justify-center focus-visible:outline-2 focus-visible:outline-primary"
        :class="
          compact
            ? 'size-8 rounded border border-border-subtle text-on-surface hover:bg-surface-elevated focus-visible:-outline-offset-2'
            : 'size-11 rounded-full bg-primary-container text-on-primary-container focus-visible:outline-offset-2'
        "
        data-testid="add-menu-button"
      >
        <AppIcon
          name="plus"
          class="group-data-[state=open]:rotate-45 motion-safe:transition-transform"
          :class="compact ? '' : 'size-6'"
        />
      </button>
    </DropdownMenuTrigger>
    <DropdownMenuPortal>
      <DropdownMenuContent
        :side="compact ? 'bottom' : 'top'"
        :align="compact ? 'end' : 'center'"
        :side-offset="compact ? 4 : 12"
        :collision-padding="8"
        class="z-50 max-h-(--reka-dropdown-menu-content-available-height) w-72 max-w-[calc(100vw-1rem)] overflow-y-auto rounded-lg border border-border-subtle bg-surface-elevated p-space-sm text-on-surface shadow-lg"
        data-testid="add-menu"
        @close-auto-focus="onCloseAutoFocus"
      >
        <DropdownMenuLabel
          v-if="tree.selectedFolder"
          class="truncate px-space-sm pb-space-xs text-label-md text-on-surface-variant"
          data-testid="add-where"
          >{{
            t('add.in', { title: tree.selectedFolder.title || t('tree.untitled') })
          }}</DropdownMenuLabel
        >
        <DropdownMenuItem
          v-for="item in kinds"
          :key="item.kind"
          :text-value="item.title"
          class="flex min-h-14 cursor-pointer items-center gap-space-md rounded px-space-sm outline-none data-[highlighted]:bg-surface-container-high"
          :data-testid="`add-${item.kind}`"
          @select="choose(item.kind)"
        >
          <span
            class="flex size-10 shrink-0 items-center justify-center rounded-full bg-primary-container text-on-primary-container"
          >
            <AppIcon :name="item.icon" class="size-5" />
          </span>
          <span class="min-w-0 flex-1">
            <span class="block text-body-lg">{{ item.title }}</span>
            <span class="block text-label-md text-on-surface-variant">{{ item.hint }}</span>
          </span>
        </DropdownMenuItem>
      </DropdownMenuContent>
    </DropdownMenuPortal>
  </DropdownMenuRoot>
</template>
