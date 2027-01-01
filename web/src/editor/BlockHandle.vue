<script setup lang="ts">
import type { Editor } from '@tiptap/core'
import {
  DropdownMenuPortal,
  DropdownMenuRoot,
  DropdownMenuSub,
  DropdownMenuSubContent,
  DropdownMenuSubTrigger,
  DropdownMenuTrigger,
} from 'reka-ui'
import { ref } from 'vue'
import { useI18n } from 'vue-i18n'
import AppIcon from '../components/AppIcon.vue'
import AppMenu from '../components/AppMenu.vue'
import AppMenuItem from '../components/AppMenuItem.vue'
import { menuItem, menuPanel } from '../components/menu'
import {
  deleteBlock,
  duplicateBlock,
  moveBlock,
  selectBlock,
  topLevelBlockAt,
  type BlockRange,
} from './blockActions'
import { blockCommands, type BlockCommand } from './blockCommands'

const props = defineProps<{
  editor: Editor
  /** The element the drag handle extension moves along the page; this fills it. */
  element: HTMLElement
  /** The position of the top-level block the mouse is over, as the extension reports it. */
  hovered: () => number
}>()

const { t } = useI18n()
const open = ref(false)
/** The block the open menu works on, kept from when it was opened: the mouse moves on while it is open. */
let target: BlockRange | null = null

function toggle() {
  if (!open.value) target = topLevelBlockAt(props.editor.state.doc, props.hovered())
  open.value = !open.value && target !== null
}

/** A block may have changed under an open menu; act on what is at the same place now. */
function current(): BlockRange | null {
  return target ? topLevelBlockAt(props.editor.state.doc, target.from) : null
}

function run(action: (block: BlockRange) => void) {
  const block = current()
  if (block) action(block)
  props.editor.commands.focus()
}

const turnIntoCommands = blockCommands.filter((command) => !command.insertOnly)

function turnInto(command: BlockCommand) {
  run((block) => {
    selectBlock(props.editor, block)
    command.run(props.editor)
  })
}
</script>

<template>
  <Teleport :to="element">
    <DropdownMenuRoot
      :open="open"
      :modal="false"
      @update:open="(value) => !value && (open = false)"
    >
      <!-- Reka opens on the press, which would open it at the start of every drag: only the click opens it here. -->
      <DropdownMenuTrigger as-child>
        <div
          role="button"
          tabindex="-1"
          data-testid="block-handle"
          :aria-label="t('editor.handle.label')"
          class="flex size-6 cursor-grab items-center justify-center rounded-sm text-on-surface-variant hover:bg-surface-container-high active:cursor-grabbing"
          @click="toggle"
          @keydown.enter.prevent="toggle"
          @keydown.space.prevent="toggle"
        >
          <AppIcon name="grip" class="size-4" />
        </div>
      </DropdownMenuTrigger>
      <AppMenu data-testid="block-menu" @close-auto-focus.prevent>
        <DropdownMenuSub>
          <DropdownMenuSubTrigger :class="menuItem">
            <AppIcon name="turnInto" class="text-on-surface-variant" />
            <span class="flex-1">{{ t('editor.handle.turnInto') }}</span>
            <AppIcon name="chevron" class="text-on-surface-variant" />
          </DropdownMenuSubTrigger>
          <DropdownMenuPortal>
            <DropdownMenuSubContent :class="[menuPanel, 'p-space-xs']" :side-offset="4">
              <AppMenuItem
                v-for="command in turnIntoCommands"
                :key="command.id"
                :icon="command.icon"
                @select="turnInto(command)"
              >
                {{ command.label(t) }}
              </AppMenuItem>
            </DropdownMenuSubContent>
          </DropdownMenuPortal>
        </DropdownMenuSub>
        <AppMenuItem icon="copy" @select="run((block) => duplicateBlock(editor, block))">
          {{ t('editor.handle.duplicate') }}
        </AppMenuItem>
        <AppMenuItem icon="arrowUp" @select="run((block) => moveBlock(editor, -1, block))">
          {{ t('editor.handle.moveUp') }}
        </AppMenuItem>
        <AppMenuItem icon="arrowDown" @select="run((block) => moveBlock(editor, 1, block))">
          {{ t('editor.handle.moveDown') }}
        </AppMenuItem>
        <AppMenuItem icon="trash" danger @select="run((block) => deleteBlock(editor, block))">
          {{ t('editor.handle.delete') }}
        </AppMenuItem>
      </AppMenu>
    </DropdownMenuRoot>
  </Teleport>
</template>
