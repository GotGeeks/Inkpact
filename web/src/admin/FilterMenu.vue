<script setup lang="ts">
import {
  DropdownMenuRadioGroup,
  DropdownMenuRadioItem,
  DropdownMenuRoot,
  DropdownMenuTrigger,
} from 'reka-ui'
import { computed } from 'vue'
import AppButton from '../components/AppButton.vue'
import AppIcon from '../components/AppIcon.vue'
import AppMenu from '../components/AppMenu.vue'
import { menuItem } from '../components/menu'

/** A button that shows what a list is filtered by, with the choices in its menu. The first one is for no filter. */
defineOptions({ inheritAttrs: false })
const props = defineProps<{ label: string; options: { value: string; text: string }[] }>()
const model = defineModel<string>({ required: true })

const chosen = computed(() => props.options.find((option) => option.value === model.value)?.text)
</script>

<template>
  <DropdownMenuRoot>
    <DropdownMenuTrigger as-child>
      <AppButton v-bind="$attrs" class="max-w-full">
        <span class="sr-only">{{ label }}</span>
        <span class="min-w-0 truncate">{{ chosen }}</span>
        <AppIcon name="chevron" class="shrink-0 rotate-90 text-on-surface-variant" />
      </AppButton>
    </DropdownMenuTrigger>
    <AppMenu class="max-w-72">
      <DropdownMenuRadioGroup v-model="model">
        <DropdownMenuRadioItem
          v-for="option in options"
          :key="option.value"
          :value="option.value"
          :class="menuItem"
        >
          <span class="min-w-0 flex-1 truncate">{{ option.text }}</span>
          <AppIcon v-if="option.value === model" name="check" class="shrink-0 text-primary" />
        </DropdownMenuRadioItem>
      </DropdownMenuRadioGroup>
    </AppMenu>
  </DropdownMenuRoot>
</template>
