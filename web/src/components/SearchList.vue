<script setup lang="ts" generic="Option extends { id: string }">
import { computed, nextTick, ref, useId, useTemplateRef, watch } from 'vue'
import AppIcon from './AppIcon.vue'

/**
 * A field with a list under it, for a dialog to choose in: type to find, the arrow keys to go, Enter or a press to
 * choose. The list is as high when it is short or empty as when it is long, so that nothing moves while someone types. The
 * focus stays in the field, and the field tells a screen reader which option the arrow keys are on. Attributes go to the
 * field.
 *
 * With `chosen` more than one can be: an option in it has a check mark, and choosing it again is up to the parent.
 */
defineOptions({ inheritAttrs: false })

const props = withDefaults(
  defineProps<{
    options: readonly Option[]
    /** What to type in the field. */
    label: string
    /** What the list holds. */
    listLabel: string
    /** Said in place of the list when there is nothing in it. */
    empty: string
    /** What a screen reader hears when the list, or what is chosen in it, changes. */
    status: string
    icon?: InstanceType<typeof AppIcon>['$props']['name']
    chosen?: ReadonlySet<string>
    /** The first option is the one Enter takes, until the person moves. */
    startAtFirst?: boolean
  }>(),
  { icon: 'search', chosen: undefined, startAtFirst: true },
)
const query = defineModel<string>('query', { required: true })
const emit = defineEmits<{
  choose: [option: Option]
  /** Enter, with no option to take. */
  done: []
}>()
defineSlots<{ default(props: { option: Option }): unknown }>()

const listId = useId()
const list = useTemplateRef<HTMLElement>('list')
const optionId = (index: number) => `${listId}-${index}`

/** Where the person moved to. Another text starts the list again. */
const movedTo = ref<string | null>(null)
const highlighted = computed(() => {
  const index = props.options.findIndex((option) => option.id === movedTo.value)
  return index === -1 && props.startAtFirst && props.options.length > 0 ? 0 : index
})

// At once: an Enter right after the last letter is for the list of that text, and not for where the person was before it.
watch(
  query,
  () => {
    movedTo.value = null
    if (list.value) list.value.scrollTop = 0
  },
  { flush: 'sync' },
)

function move(step: 1 | -1) {
  const count = props.options.length
  if (count === 0) return
  const from = highlighted.value === -1 && step === -1 ? 0 : highlighted.value
  movedTo.value = props.options[(from + step + count) % count]!.id
  void nextTick(() =>
    document.getElementById(optionId(highlighted.value))?.scrollIntoView?.({ block: 'nearest' }),
  )
}

function onKeydown(event: KeyboardEvent) {
  // A key that confirms or moves in an input method's own list belongs to it, not to this one.
  if (event.isComposing || event.keyCode === 229) return
  if (event.key === 'ArrowDown') move(1)
  else if (event.key === 'ArrowUp') move(-1)
  else if (event.key === 'Enter') void take()
  else return
  event.preventDefault()
}

/** Once the list is that of what is in the field: it follows a moment after the last letter. */
async function take() {
  await nextTick()
  const option = props.options[highlighted.value]
  if (option) emit('choose', option)
  else emit('done')
}

/** The mouse moves the highlight too, when it is the mouse that moves and not the list under it. */
function onPointerMove(event: PointerEvent, option: Option) {
  if (event.pointerType === 'mouse' && (event.movementX || event.movementY))
    movedTo.value = option.id
}
</script>

<template>
  <div class="relative shrink-0">
    <AppIcon
      :name="icon"
      class="pointer-events-none absolute start-space-md top-1/2 -translate-y-1/2 text-on-surface-variant"
    />
    <input
      v-bind="$attrs"
      :value="query"
      type="text"
      role="combobox"
      aria-autocomplete="list"
      :aria-expanded="options.length > 0"
      :aria-controls="listId"
      :aria-activedescendant="highlighted === -1 ? undefined : optionId(highlighted)"
      :aria-label="label"
      :placeholder="label"
      autocomplete="off"
      autocapitalize="off"
      spellcheck="false"
      enterkeyhint="done"
      class="min-h-11 w-full rounded border border-outline bg-surface-canvas ps-9 pe-space-md text-body-lg text-on-surface placeholder:text-on-surface-variant focus:border-primary focus-visible:outline-2 focus-visible:outline-primary md:min-h-9"
      @input="query = ($event.target as HTMLInputElement).value"
      @keydown="onKeydown"
    />
  </div>

  <div class="flex h-72 min-h-22 flex-col">
    <!-- Always there, also empty, so that the field's aria-controls points at it. -->
    <div
      :id="listId"
      ref="list"
      role="listbox"
      :aria-label="listLabel"
      :aria-multiselectable="chosen ? 'true' : undefined"
      class="min-h-0 overflow-y-auto"
    >
      <!-- A press on an option leaves the focus where it is: in the field, or nowhere, so that no keyboard comes up. -->
      <div
        v-for="(option, index) in options"
        :id="optionId(index)"
        :key="option.id"
        role="option"
        :aria-selected="chosen ? chosen.has(option.id) : index === highlighted"
        :data-highlighted="index === highlighted ? '' : undefined"
        class="flex min-h-11 cursor-pointer items-center gap-space-md rounded px-space-md py-space-xs text-start text-body-lg text-on-surface data-highlighted:bg-surface-container-high md:min-h-9"
        @mousedown.prevent
        @pointermove="onPointerMove($event, option)"
        @click="emit('choose', option)"
      >
        <slot :option="option" />
        <AppIcon
          v-if="chosen?.has(option.id)"
          name="check"
          class="ms-auto size-5 shrink-0 text-primary"
        />
      </div>
    </div>
    <p
      v-if="options.length === 0"
      class="p-space-md text-body-sm text-on-surface-variant"
      data-testid="search-list-empty"
    >
      {{ empty }}
    </p>
  </div>

  <p role="status" class="sr-only">{{ status }}</p>
</template>
