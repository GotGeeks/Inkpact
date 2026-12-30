<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import { RouterLink } from 'vue-router'
import PageIcon from '../components/PageIcon.vue'
import { useTreeStore } from '../stores/tree'
import ReminderMark from '../todos/ReminderMark.vue'
import TodoCheckbox from '../todos/TodoCheckbox.vue'
import { isDone, isOverdue } from '../todos/todo'
import { useDueText } from '../todos/useDueText'
import type { PageNode } from '../tree/types'

/** One page in the list of the pages in a page. The list has the clock, so that a hundred rows do not each have one. */
const props = defineProps<{ page: PageNode; count: number; now: Date }>()
/** The to-do was ticked or unticked: its row may move to the other list. */
defineEmits<{ toggled: [] }>()

const { t, n } = useI18n()
const tree = useTreeStore()
const dueText = useDueText()

const done = computed(() => isDone(props.page))
/** A to-do's due date, and whether it has passed (run 2.5): said in words too, not by its colour alone. */
const due = computed(() => {
  if (!props.page.isTodo || !props.page.dueAt) return null
  const when = dueText(props.page.dueAt, props.now)
  const overdue = isOverdue(props.page, props.now)
  return { text: overdue ? t('todos.overdue', { when }) : when, overdue }
})
</script>

<template>
  <li class="flex items-center">
    <!-- A to-do has its box in front, as in Joplin's list of notes; a page that is not one has none (run 2.5). -->
    <TodoCheckbox
      v-if="page.isTodo"
      :page="page"
      :read-only="!tree.canEditPage(page.id)"
      @toggled="$emit('toggled')"
    />
    <RouterLink
      :to="{ name: 'page', params: { pageId: page.id } }"
      class="flex min-h-11 min-w-0 flex-1 items-center gap-space-sm rounded px-space-sm text-body-lg hover:bg-surface-container-high focus-visible:outline-2 focus-visible:outline-primary md:min-h-9"
    >
      <PageIcon :icon="page.icon" />
      <span class="min-w-0 flex-1 truncate" :class="done ? 'text-outline line-through' : ''">{{
        page.title || t('tree.untitled')
      }}</span>
      <span
        v-if="due"
        class="shrink-0 text-label-md"
        :class="due.overdue ? 'text-error' : 'text-on-surface-variant'"
        data-testid="todo-due"
        >{{ due.text }}</span
      >
      <ReminderMark v-if="page.isTodo && page.reminder && !done" />
      <!-- A page with pages of its own (a notebook) says how many, which is how it is told from a note here. -->
      <span v-if="count > 0" class="shrink-0 text-label-md text-on-surface-variant">
        {{ t('page.childCount', { count: n(count) }, count) }}
      </span>
    </RouterLink>
  </li>
</template>
