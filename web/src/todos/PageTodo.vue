<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import AppButton from '../components/AppButton.vue'
import TextField from '../components/TextField.vue'
import { useTreeStore } from '../stores/tree'
import type { PageChange, PageNode, TodoFields } from '../tree/types'
import { DUE_MAX, DUE_MIN, fromLocalInput, isDone, isOverdue, toLocalInput } from './todo'
import { useNow } from './useNow'

/**
 * A to-do's line under its title (run 2.5): whether it is done, and its due date, a date and a time. Someone who may only
 * read the page sees both and changes neither. The fields come from the tree, so a tick elsewhere shows here at once.
 */
const props = defineProps<{ page: PageNode; readOnly?: boolean }>()
/** The server's answer, for a page the tree does not hold (one shared from another workspace). */
const emit = defineEmits<{ changed: [change: PageChange] }>()

const { t } = useI18n()
const tree = useTreeStore()
const now = useNow()

const done = computed(() => isDone(props.page))
const overdue = computed(() => isOverdue(props.page, now.value))
const dueError = ref('')

// What the field shows: the due date as this browser's time, until the person picks another.
const draft = ref(props.page.dueAt ? toLocalInput(props.page.dueAt) : '')
watch(
  () => props.page.dueAt,
  (dueAt) => {
    draft.value = dueAt ? toLocalInput(dueAt) : ''
    dueError.value = ''
  },
)

async function send(fields: TodoFields) {
  const change = await tree.setTodo(props.page.id, fields)
  if (change) emit('changed', change)
}

async function toggleDone(event: Event) {
  const box = event.target as HTMLInputElement
  await send({ completed: box.checked })
  // The box shows what the page is now: after a refusal the binding may not have changed, so the box is set here.
  box.checked = done.value
}

/** Saved when the field is left with a whole date and time, or emptied; never while the person is still picking. */
function saveDue(event: Event) {
  const field = event.target as HTMLInputElement
  if (field.validity.badInput) {
    dueError.value = t('todos.dueInvalid')
    return
  }
  if (draft.value === '') {
    dueError.value = ''
    if (props.page.dueAt) void send({ dueAt: null })
    return
  }
  const dueAt = fromLocalInput(draft.value)
  if (!dueAt) {
    dueError.value = t('todos.dueInvalid')
    return
  }
  dueError.value = ''
  if (dueAt !== props.page.dueAt) void send({ dueAt })
}

function clearDue() {
  draft.value = ''
  dueError.value = ''
  void send({ dueAt: null })
}
</script>

<template>
  <div class="flex flex-wrap items-end gap-x-space-lg gap-y-space-sm" data-testid="page-todo">
    <label class="flex min-h-11 items-center gap-space-sm text-body-lg md:min-h-9">
      <input
        type="checkbox"
        :checked="done"
        :disabled="readOnly"
        class="size-11 accent-primary md:size-5"
        data-testid="page-todo-done"
        @change="toggleDone"
      />
      {{ t('todos.done') }}
    </label>
    <TextField
      id="page-todo-due"
      v-model="draft"
      type="datetime-local"
      :min="DUE_MIN"
      :max="DUE_MAX"
      :readonly="readOnly"
      :label="t('todos.due')"
      :error="dueError"
      :hint="overdue ? t('todos.overdueHint') : undefined"
      @change="saveDue"
    />
    <AppButton v-if="!readOnly && page.dueAt" data-testid="page-todo-clear" @click="clearDue">
      {{ t('todos.clearDue') }}
    </AppButton>
  </div>
</template>
