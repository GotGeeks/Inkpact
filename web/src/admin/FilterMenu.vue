<script setup lang="ts">
import {
  DropdownMenuContent,
  DropdownMenuPortal,
  DropdownMenuRadioGroup,
  DropdownMenuRadioItem,
  DropdownMenuRoot,
  DropdownMenuTrigger,
} from 'reka-ui'
import { computed } from 'vue'
import AppButton from '../components/AppButton.vue'
import AppIcon from '../components/AppIcon.vue'

/** A button that shows what a list is filtered by, with the choices in its menu. The first one is for no filter. */
defineOptions({ inheritAttrs: false })
const props = defineProps<{ label: string; options: { value: string; text: string }[] }>()
const model = defineModel<string>({ required: true })

const chosen = computed(() => props.options.find((option) => option.value === model.value)?.text)
</script>

<template>
  <DropdownMenuRoot>
    <DropdownMenuTrigger as-child>
      <AppButton v-bind="$attrs" class="flex max-w-full items-center gap-space-sm">
        <span class="sr-only">{{ label }}</span>
        <span class="min-w-0 truncate">{{ chosen }}</span>
        <AppIcon name="chevron" class="shrink-0 rotate-90 text-on-surface-variant" />
      </AppButton>
    </DropdownMenuTrigger>
    <DropdownMenuPortal>
      <DropdownMenuContent
        side="bottom"
        align="start"
        :side-offset="4"
        class="z-50 max-h-96 max-w-72 min-w-48 overflow-y-auto rounded-md border border-border-subtle bg-surface-elevated p-space-xs text-on-surface shadow-lg"
      >
        <DropdownMenuRadioGroup v-model="model">
          <DropdownMenuRadioItem
            v-for="option in options"
            :key="option.value"
            :value="option.value"
            class="flex min-h-11 cursor-pointer items-center gap-space-sm rounded px-space-md text-body-sm outline-none data-[highlighted]:bg-surface-container-high md:min-h-8"
          >
            <span class="min-w-0 flex-1 truncate">{{ option.text }}</span>
            <AppIcon v-if="option.value === model" name="check" class="shrink-0 text-primary" />
          </DropdownMenuRadioItem>
        </DropdownMenuRadioGroup>
      </DropdownMenuContent>
    </DropdownMenuPortal>
  </DropdownMenuRoot>
</template>
