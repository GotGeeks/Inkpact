<script setup lang="ts">
import { computed, defineAsyncComponent, nextTick, ref, useTemplateRef, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { RouterLink } from 'vue-router'
import AppIcon from '../components/AppIcon.vue'
import DetailButton from '../components/DetailButton.vue'
import { browserEnvironment, showsReminders } from '../push/devicePush'
import { useTreeStore } from '../stores/tree'
import type { PageChange, PageNode, TodoFields } from '../tree/types'
import { isOverdue, toLocalInput } from './todo'
import { useDueText } from './useDueText'
import { useNow } from './useNow'

/**
 * A to-do's due date (run 2.5), a date and a time, among the details under its title; the box that ticks it stands before
 * the title (`TodoCheckbox`). It is written as the lists write it. Pressing it opens a dialog with a calendar. Someone who
 * may only read the page sees the date and does not change it. It comes from the tree, so a change elsewhere shows here at
 * once.
 *
 * With a due date, the bell (run 2.6) turns the person's own reminder on or off, also for someone who may only read the
 * page. It is shown only where the tree says whether the person has one (`remindable`): not for a page the tree does
 * not hold (the server's answer for one page does not say), nor in the trash. When it is turned on and this device does not show
 * reminders, a line under it says so and leads to Settings.
 */
const props = defineProps<{ page: PageNode; readOnly?: boolean; remindable?: boolean }>()
/** The server's answer, for a page the tree does not hold (one shared from another workspace). */
const emit = defineEmits<{ changed: [change: PageChange] }>()

const { t } = useI18n()
const tree = useTreeStore()
const now = useNow()

const dueText = useDueText()

const overdue = computed(() => isOverdue(props.page, now.value))
/** The due date as the pill shows it, with a word for one that has passed: never by its colour alone. */
const dueLabel = computed(() => {
  if (!props.page.dueAt) return ''
  const when = dueText(props.page.dueAt, now.value)
  return overdue.value ? t('todos.overdue', { when }) : when
})

// The calendar is loaded when it is first asked for, and then stays.
const DueDateDialog = defineAsyncComponent(() => import('./DueDateDialog.vue'))
const choosing = ref(false)
const chosenBefore = ref(false)
const dueButton = useTemplateRef<HTMLButtonElement>('dueButton')
const addButton = useTemplateRef<InstanceType<typeof DetailButton>>('addButton')

const reminder = computed(() => props.page.reminder === true)
/** This device shows no reminders, found when the bell went on; cleared when it goes off. */
const deviceOff = ref(false)
let asked = 0

async function checkDevice() {
  const ask = ++asked
  // When it cannot be told, nothing is said: the line is a hint, not a warning.
  const on = await showsReminders(browserEnvironment()).catch(() => true)
  if (ask === asked && reminder.value) deviceOff.value = !on
}

// Not when the page opens with the bell on: only when it goes on here, by the bell or by a first due date.
watch(reminder, (on) => {
  if (on) void checkDevice()
  else {
    asked++
    deviceOff.value = false
  }
})

function toggleReminder() {
  void tree.setReminder(props.page.id, !reminder.value)
}

async function send(fields: TodoFields) {
  const change = await tree.setTodo(props.page.id, fields)
  if (change) emit('changed', change)
}

function chooseDue() {
  chosenBefore.value = true
  choosing.value = true
}

// A page that can no longer be changed (offline, another role) takes the question away, and does not ask it again later.
watch(
  () => props.readOnly,
  (readOnly) => {
    if (readOnly) choosing.value = false
  },
)

function saveDue(dueAt: string) {
  choosing.value = false
  // To the minute, as the dialog has it: a time with seconds is not another one for that.
  const before = props.page.dueAt
  if (!before || toLocalInput(before) !== toLocalInput(dueAt)) void send({ dueAt })
}

/** The button that opened the dialog can be another one by now: a first due date has taken the place of "Add due date". */
async function focusDue() {
  await nextTick()
  ;(dueButton.value ?? addButton.value)?.focus()
}

async function clearDue() {
  void send({ dueAt: null })
  // The button that had the focus is gone with the date.
  await nextTick()
  addButton.value?.focus()
}
</script>

<template>
  <div class="flex flex-wrap items-center gap-x-space-xs empty:hidden" data-testid="page-todo">
    <!-- Drawn as the pill of a tag is (PageTags): 32 pixels high, and 44 to touch. -->
    <span
      v-if="page.dueAt"
      class="relative isolate inline-flex min-h-8 items-center text-label-md before:absolute before:inset-0 before:-z-10 before:rounded-full before:bg-surface-container-high pointer-coarse:min-h-11 pointer-coarse:before:inset-y-1.5"
      :class="overdue ? 'text-error' : 'text-on-surface'"
      data-testid="page-todo-due-pill"
    >
      <span v-if="readOnly" class="flex items-center gap-1.5 px-space-md">
        <AppIcon name="calendar" />
        <span class="sr-only">{{ t('todos.due') }}</span>
        {{ dueLabel }}
      </span>
      <template v-else>
        <button
          ref="dueButton"
          type="button"
          aria-haspopup="dialog"
          :aria-label="t('todos.changeDue', { when: dueLabel })"
          class="flex min-h-8 items-center gap-1.5 rounded-full ps-space-md pe-space-xs text-start focus-visible:outline-2 focus-visible:outline-primary pointer-coarse:min-h-11"
          data-testid="page-todo-due-change"
          @click="chooseDue"
        >
          <AppIcon name="calendar" />
          {{ dueLabel }}
        </button>
        <button
          type="button"
          :aria-label="t('todos.clearDue')"
          class="me-space-xs flex size-6 shrink-0 items-center justify-center rounded-full text-on-surface-variant hover:text-on-surface focus-visible:outline-2 focus-visible:outline-primary pointer-coarse:-ms-space-sm pointer-coarse:-me-space-sm pointer-coarse:size-11"
          data-testid="page-todo-clear"
          @click="clearDue"
        >
          <AppIcon name="close" class="size-3" />
        </button>
      </template>
    </span>
    <DetailButton
      v-else-if="!readOnly"
      ref="addButton"
      icon="calendar"
      aria-haspopup="dialog"
      data-testid="page-todo-due-add"
      @click="chooseDue"
    >
      {{ t('todos.addDue') }}
    </DetailButton>
    <!-- The name stays the same; the state is said by aria-pressed. -->
    <button
      v-if="remindable && page.dueAt"
      type="button"
      :aria-label="t('todos.remind')"
      :title="t('todos.remind')"
      :aria-pressed="reminder"
      class="flex size-8 shrink-0 items-center justify-center rounded hover:bg-surface-elevated focus-visible:outline-2 focus-visible:outline-primary pointer-coarse:size-11"
      :class="reminder ? 'text-primary' : 'text-outline hover:text-on-surface'"
      data-testid="page-todo-reminder"
      @click="toggleReminder"
    >
      <AppIcon name="bell" :class="reminder ? 'fill-current' : ''" />
    </button>
    <p
      v-if="remindable && page.dueAt && reminder && deviceOff"
      class="basis-full text-body-sm text-on-surface-variant"
      data-testid="page-todo-device-off"
    >
      {{ t('todos.deviceOff') }}
      <RouterLink
        :to="{ name: 'settingsReminders' }"
        class="rounded text-primary underline focus-visible:outline-2 focus-visible:outline-primary"
        >{{ t('todos.deviceOffLink') }}</RouterLink
      >
    </p>
  </div>
  <DueDateDialog
    v-if="chosenBefore"
    :open="choosing"
    :due-at="page.dueAt"
    @save="saveDue"
    @close="choosing = false"
    @closed.prevent="focusDue"
  />
</template>
