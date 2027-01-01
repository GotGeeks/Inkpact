<script setup lang="ts">
import { DialogContent, DialogDescription, DialogPortal, DialogRoot, DialogTitle } from 'reka-ui'
import { toRef } from 'vue'
import { useI18n } from 'vue-i18n'
import { useKeyboardInset } from '../composables/useKeyboardInset'
import AppButton from './AppButton.vue'
import DialogBackdrop from './DialogBackdrop.vue'

/**
 * The one dialog of the app: every question, form and list that opens over the page is one of these, so that they look and
 * work the same. From top to bottom: what it is about, what goes in it, and the buttons, with the one that closes it
 * always among them. When it does not fit, what is in it scrolls and the title and the buttons stay (on a very low
 * screen all of it scrolls). It stays above a phone's keyboard. Attributes and listeners go to the dialog itself.
 *
 * Around the button that closes it: `#extra` before it, for another thing to do here, and `#action` after it, for what
 * the dialog is for. With `form` the whole dialog is a form, so Enter in a field does what its submit button does.
 */
defineOptions({ inheritAttrs: false })

const props = withDefaults(
  defineProps<{
    open: boolean
    title: string
    description: string
    /** What it is for is clear from what is in it: only a screen reader says the description. */
    descriptionHidden?: boolean
    size?: 'small' | 'medium' | 'large'
    /** The button that closes it: `cancel` while something is still to be confirmed, `close` when all is done already. */
    dismiss?: 'cancel' | 'close'
    form?: boolean
    /** It is working: it stays open until it is done, as closing it would look like stopping that. */
    busy?: boolean
  }>(),
  { size: 'small', dismiss: 'cancel' },
)
const emit = defineEmits<{
  /** The person wants it gone: its button, Escape, or a press outside it. */
  close: []
  /** It is gone from the screen. Prevent it to give the focus a place other than where it was. */
  closed: [event: Event]
  /** Its form is sent. */
  submit: []
}>()
defineSlots<{ default?(): unknown; extra?(): unknown; action?(): unknown }>()

const { t } = useI18n()
useKeyboardInset(toRef(props, 'open'), 'dialog')

/** On the narrowest screens almost all of the width: what has to fit in it, such as the days of a week, needs that. */
const sizes = {
  small: 'w-[min(28rem,calc(100vw-2rem))]',
  medium: 'w-[min(32rem,calc(100vw-2rem))]',
  large: 'w-[min(40rem,calc(100vw-2rem))]',
}

function close() {
  if (!props.busy) emit('close')
}

/** Escape that stops an input method in the middle of a word belongs to that, and the dialog stays. */
function keepForInputMethod(event: KeyboardEvent) {
  if (event.isComposing) event.preventDefault()
}

/** Not of a form inside it (`form` is off then), whose event comes past here too. */
function submit(event: Event) {
  if (!props.form) return
  event.preventDefault()
  emit('submit')
}
</script>

<template>
  <DialogRoot :open="open" @update:open="(opening: boolean) => !opening && close()">
    <DialogPortal>
      <DialogBackdrop />
      <DialogContent
        v-bind="$attrs"
        class="fixed start-1/2 max-[22rem]:w-[calc(100vw-0.5rem)] top-[calc(50%-var(--dialog-inset,0px)/2)] z-50 flex max-h-[calc(100dvh-2rem-var(--dialog-inset,0px))] -translate-x-1/2 -translate-y-1/2 flex-col rounded-lg border border-border-subtle bg-surface-panel text-on-surface shadow-lg"
        :class="sizes[size]"
        @escape-key-down="keepForInputMethod"
        @close-auto-focus="emit('closed', $event)"
      >
        <component
          :is="form ? 'form' : 'div'"
          class="flex min-h-0 flex-col gap-space-md py-space-lg short:overflow-y-auto"
          :novalidate="form ? true : undefined"
          @submit="submit"
        >
          <div class="flex shrink-0 flex-col gap-space-sm px-space-lg">
            <DialogTitle class="line-clamp-3 text-headline-sm wrap-anywhere">{{
              title
            }}</DialogTitle>
            <DialogDescription
              :class="descriptionHidden ? 'sr-only' : 'text-body-sm text-on-surface-variant'"
              >{{ description }}</DialogDescription
            >
          </div>

          <!-- `relative` keeps texts for screen readers inside the part that scrolls, and the room around it a focus ring. -->
          <div
            v-if="$slots.default"
            class="relative flex min-h-0 scroll-p-space-sm flex-col gap-space-md overflow-y-auto px-space-lg py-space-xs short:shrink-0 short:overflow-visible"
          >
            <slot />
          </div>

          <div class="flex shrink-0 flex-wrap justify-end gap-space-sm px-space-lg">
            <slot name="extra" />
            <AppButton :disabled="busy" data-testid="dialog-dismiss" @click="close">{{
              dismiss === 'close' ? t('dialog.close') : t('dialog.cancel')
            }}</AppButton>
            <slot name="action" />
          </div>
        </component>
      </DialogContent>
    </DialogPortal>
  </DialogRoot>
</template>
