<script setup lang="ts">
import { CalendarDate, parseDate, type DateValue } from '@internationalized/date'
import {
  CalendarCell,
  CalendarCellTrigger,
  CalendarGrid,
  CalendarGridBody,
  CalendarGridHead,
  CalendarGridRow,
  CalendarHeadCell,
  CalendarHeader,
  CalendarHeading,
  CalendarNext,
  CalendarPrev,
  CalendarRoot,
} from 'reka-ui'
import { ref, shallowRef, useTemplateRef, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import AppDialog from '../components/AppDialog.vue'
import AppIcon from '../components/AppIcon.vue'
import SubmitButton from '../components/SubmitButton.vue'
import TextField from '../components/TextField.vue'
import { fromLocalInput, toLocalInput } from './todo'

/**
 * Asks when a to-do is due: a day from a calendar, in the language of the app, and a time. The browser's own field for the
 * two has neither its language nor its looks. Loaded when someone first asks for it, as the calendar is not small.
 */
const props = defineProps<{ open: boolean; dueAt?: string }>()
const emit = defineEmits<{ save: [dueAt: string]; close: []; closed: [event: Event] }>()

const { t, locale } = useI18n()

/** What the server takes: 1970 up to the year 9999, with a day to spare for the time zones. */
const FIRST_DAY = new CalendarDate(1970, 1, 2)
const LAST_DAY = new CalendarDate(9999, 12, 30)

const day = shallowRef<DateValue>()
const time = ref('')
const incomplete = ref(false)
const timeField = useTemplateRef<InstanceType<typeof TextField>>('timeField')

/** Where a first due date starts: tomorrow, as people mostly plan ahead. */
function tomorrowMorning(): string {
  const now = new Date()
  return new Date(now.getFullYear(), now.getMonth(), now.getDate() + 1, 9).toISOString()
}

watch(
  () => props.open,
  (open) => {
    if (!open) return
    const [date, clock] = toLocalInput(props.dueAt ?? tomorrowMorning()).split('T')
    day.value = parseDate(date!)
    time.value = clock!
    incomplete.value = false
  },
  { immediate: true },
)

function save() {
  const dueAt = day.value ? fromLocalInput(`${day.value.toString()}T${time.value}`) : null
  if (dueAt) emit('save', dueAt)
  else {
    incomplete.value = true
    timeField.value?.focus()
  }
}

/** The day that is chosen has the focus, so that the arrow keys work at once. */
function focusDay(event: Event) {
  const chosen = (event.currentTarget as HTMLElement | null)?.querySelector<HTMLElement>(
    '[role="gridcell"] [data-selected]:not([data-outside-view])',
  )
  if (!chosen) return
  event.preventDefault()
  chosen.focus()
}

const step =
  'flex size-11 items-center justify-center rounded text-on-surface-variant hover:bg-surface-container-high focus-visible:outline-2 focus-visible:-outline-offset-2 focus-visible:outline-primary disabled:opacity-50 md:size-9'
</script>

<template>
  <AppDialog
    form
    :open="open"
    :title="t('todos.dueDialog.title')"
    :description="t('todos.dueDialog.description')"
    description-hidden
    data-testid="due-dialog"
    @open-auto-focus="focusDay"
    @close="emit('close')"
    @closed="emit('closed', $event)"
    @submit="save"
  >
    <!-- Six weeks in every month, so that the time and the buttons stay where they are. The week starts on a Monday. -->
    <CalendarRoot
      v-slot="{ weekDays, grid }"
      v-model="day"
      :locale="locale"
      :week-starts-on="1"
      :min-value="FIRST_DAY"
      :max-value="LAST_DAY"
      :calendar-label="t('todos.due')"
      weekday-format="short"
      fixed-weeks
      prevent-deselect
      class="flex flex-col gap-space-xs"
    >
      <CalendarHeader class="flex items-center justify-between">
        <CalendarPrev :aria-label="t('todos.dueDialog.previousMonth')" :class="step">
          <AppIcon name="chevron" class="size-5 rotate-180" />
        </CalendarPrev>
        <CalendarHeading class="text-label-md first-letter:uppercase" data-testid="due-month" />
        <CalendarNext :aria-label="t('todos.dueDialog.nextMonth')" :class="step">
          <AppIcon name="chevron" class="size-5" />
        </CalendarNext>
      </CalendarHeader>
      <!-- On a narrow phone it goes up to the edges, or a day is too small for a finger. -->
      <div v-for="month in grid" :key="month.value.toString()" class="max-[23.5rem]:-mx-3.5">
        <CalendarGrid class="w-full table-fixed border-collapse">
          <CalendarGridHead>
            <CalendarGridRow>
              <CalendarHeadCell
                v-for="weekDay in weekDays"
                :key="weekDay"
                class="pb-space-xs text-label-xs text-on-surface-variant"
                >{{ weekDay }}</CalendarHeadCell
              >
            </CalendarGridRow>
          </CalendarGridHead>
          <CalendarGridBody>
            <CalendarGridRow v-for="week in month.rows" :key="week[0]!.toString()">
              <CalendarCell v-for="date in week" :key="date.toString()" :date="date" class="p-0">
                <CalendarCellTrigger
                  :day="date"
                  :month="month.value"
                  class="flex h-11 cursor-pointer items-center justify-center rounded text-body-sm hover:bg-surface-container-high focus-visible:outline-2 focus-visible:-outline-offset-2 focus-visible:outline-primary data-disabled:pointer-events-none data-disabled:opacity-50 data-outside-view:text-outline not-data-selected:data-today:font-bold not-data-selected:data-today:text-primary data-selected:bg-primary-container data-selected:text-on-primary-container data-selected:hover:opacity-90 md:h-9"
                />
              </CalendarCell>
            </CalendarGridRow>
          </CalendarGridBody>
        </CalendarGrid>
      </div>
    </CalendarRoot>

    <TextField
      id="due-time"
      ref="timeField"
      v-model="time"
      type="time"
      inline
      required
      :label="t('todos.dueDialog.time')"
      announce-error
      :error="incomplete ? t('todos.dueInvalid') : undefined"
      @update:model-value="incomplete = false"
    />

    <template #action>
      <SubmitButton>{{ t('todos.dueDialog.save') }}</SubmitButton>
    </template>
  </AppDialog>
</template>
