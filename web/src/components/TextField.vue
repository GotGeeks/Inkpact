<script setup lang="ts">
defineProps<{
  id: string
  label: string
  type?: 'text' | 'email' | 'password' | 'date' | 'datetime-local'
  autocomplete?: string
  hint?: string
  error?: string
  required?: boolean
  /** Shown, not changed: the address an invite is for. */
  readonly?: boolean
  /** The first and last day a date field offers (`yyyy-mm-dd`; `yyyy-mm-ddThh:mm` for a date and a time). */
  min?: string
  max?: string
}>()

const model = defineModel<string>({ required: true })
</script>

<template>
  <div class="flex flex-col gap-space-sm">
    <label :for="id" class="text-label-md text-on-surface-variant">{{ label }}</label>
    <input
      :id="id"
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
    <p v-if="error" :id="`${id}-error`" class="text-body-sm text-error">{{ error }}</p>
    <p v-else-if="hint" :id="`${id}-hint`" class="text-body-sm text-on-surface-variant">
      {{ hint }}
    </p>
  </div>
</template>
