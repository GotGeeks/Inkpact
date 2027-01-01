<script setup lang="ts">
import { useTemplateRef } from 'vue'

defineProps<{
  id: string
  label: string
  type?: 'text' | 'email' | 'password' | 'date' | 'time'
  autocomplete?: string
  hint?: string
  error?: string
  /**
   * A screen reader says the error when it comes. For a field that keeps the focus then, as with Enter in the only field of
   * a dialog: what belongs to a field is read when someone comes to it, and nobody does.
   */
  announceError?: boolean
  required?: boolean
  /** Shown, not changed: the address an invite is for. */
  readonly?: boolean
  /** The label stands before the field, for a short one. */
  inline?: boolean
  /** The first and last day a date field offers (`yyyy-mm-dd`). */
  min?: string
  max?: string
}>()

const model = defineModel<string>({ required: true })

const input = useTemplateRef<HTMLInputElement>('input')
defineExpose({ focus: () => input.value?.focus() })
</script>

<template>
  <div class="flex gap-space-sm" :class="inline ? 'flex-wrap items-center' : 'flex-col'">
    <label :for="id" class="text-label-md text-on-surface-variant">{{ label }}</label>
    <input
      :id="id"
      ref="input"
      v-model="model"
      :type="type ?? 'text'"
      :autocomplete="autocomplete"
      :required="required"
      :readonly="readonly"
      :min="min"
      :max="max"
      :aria-invalid="error ? 'true' : undefined"
      :aria-describedby="error ? `${id}-error` : hint ? `${id}-hint` : undefined"
      spellcheck="false"
      autocapitalize="none"
      class="min-h-11 rounded border border-outline bg-surface-canvas px-space-md text-body-lg text-on-surface read-only:bg-surface-container-high read-only:text-on-surface-variant focus:border-primary focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-primary aria-[invalid=true]:border-error md:min-h-9"
    />
    <p
      v-if="error"
      :id="`${id}-error`"
      :role="announceError ? 'alert' : undefined"
      class="basis-full text-body-sm text-error"
    >
      {{ error }}
    </p>
    <p v-else-if="hint" :id="`${id}-hint`" class="text-body-sm text-on-surface-variant">
      {{ hint }}
    </p>
  </div>
</template>
