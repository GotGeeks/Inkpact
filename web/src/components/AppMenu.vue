<script setup lang="ts">
import { DropdownMenuArrow, DropdownMenuContent, DropdownMenuPortal } from 'reka-ui'
import { menuPanel } from './menu'

/**
 * What opens from a button or a row: every menu of the app is one of these, so that they look the same. Its arrow points at
 * what it belongs to. When it does not fit, what is in it scrolls. It goes in a DropdownMenuRoot; attributes, listeners and
 * the props of Reka's DropdownMenuContent (`side`, `align`, `reference`, …) go to that.
 */
defineOptions({ inheritAttrs: false })
defineSlots<{ default(): unknown }>()
</script>

<template>
  <DropdownMenuPortal>
    <!-- The browser's own menu has nothing to offer on this one. -->
    <DropdownMenuContent
      side="bottom"
      align="start"
      :side-offset="2"
      :collision-padding="8"
      :arrow-padding="12"
      v-bind="$attrs"
      class="flex max-h-[min(30rem,var(--reka-dropdown-menu-content-available-height))] max-w-[calc(100vw-1rem)] flex-col"
      :class="menuPanel"
      @contextmenu.prevent
    >
      <!-- The part that scrolls is inside the frame, which would otherwise cut off the arrow. -->
      <div class="min-h-0 overflow-y-auto p-space-xs">
        <slot />
      </div>
      <!-- It lies over the border of the frame, so that the line goes around both. -->
      <DropdownMenuArrow
        :width="16"
        :height="8"
        class="-translate-y-px overflow-visible"
        data-testid="menu-arrow"
      >
        <path d="M0 0L6 6L12 0Z" class="fill-surface-elevated" />
        <path
          d="M0 0L6 6L12 0"
          vector-effect="non-scaling-stroke"
          class="fill-none stroke-border-strong"
        />
      </DropdownMenuArrow>
    </DropdownMenuContent>
  </DropdownMenuPortal>
</template>
