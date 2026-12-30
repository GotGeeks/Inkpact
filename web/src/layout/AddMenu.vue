<script setup lang="ts">
import {
  DropdownMenuContent,
  DropdownMenuItem,
  DropdownMenuPortal,
  DropdownMenuRoot,
  DropdownMenuTrigger,
} from 'reka-ui'
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import AppIcon from '../components/AppIcon.vue'
import type { NewPageKind } from '../tree/types'

/** The round button in the bar of the phone's menu: it asks what to add, and opens upwards, close to the thumb. */
const emit = defineEmits<{ add: [kind: NewPageKind] }>()

const { t } = useI18n()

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
        class="group flex size-11 shrink-0 items-center justify-center rounded-full bg-primary-container text-on-primary-container focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-primary"
        data-testid="add-menu-button"
      >
        <AppIcon
          name="plus"
          class="size-6 group-data-[state=open]:rotate-45 motion-safe:transition-transform"
        />
      </button>
    </DropdownMenuTrigger>
    <DropdownMenuPortal>
      <DropdownMenuContent
        side="top"
        align="center"
        :side-offset="12"
        :collision-padding="8"
        class="z-50 max-h-(--reka-dropdown-menu-content-available-height) w-72 max-w-[calc(100vw-1rem)] overflow-y-auto rounded-lg border border-border-subtle bg-surface-elevated p-space-sm text-on-surface shadow-lg"
        data-testid="add-menu"
        @close-auto-focus="onCloseAutoFocus"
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
