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
import { useNow } from '../todos/useNow'
import { groupByParent } from '../tree/treeModel'
import type { PageNode } from '../tree/types'

const props = defineProps<{ pageId: string }>()

const { t, n } = useI18n()
const tree = useTreeStore()
const now = useNow()
const dueText = useDueText()

// What the sidebar shows, so the list follows every change to the tree at once.
const groups = computed(() => groupByParent(tree.pages))
/** The live pages right under this one, in the sidebar's order: a notebook's notes, or a page's sub-pages. */
const children = computed(() => groups.value.get(props.pageId) ?? [])
const countOf = (id: string) => groups.value.get(id)?.length ?? 0

/** A to-do's due date, and whether it has passed (run 2.5): said in words too, not by its colour alone. */
function due(page: PageNode): { text: string; overdue: boolean } | null {
  if (!page.isTodo || !page.dueAt) return null
  const when = dueText(page.dueAt, now.value)
  const overdue = isOverdue(page, now.value)
  return { text: overdue ? t('todos.overdue', { when }) : when, overdue }
}
const dues = computed(() => new Map(children.value.map((child) => [child.id, due(child)])))
</script>

<template>
  <nav v-if="children.length > 0" :aria-labelledby="`children-${pageId}`" data-testid="child-pages">
    <h2
      :id="`children-${pageId}`"
      class="mb-space-xs text-label-md text-on-surface-variant uppercase"
    >
      {{ t('page.children') }}
    </h2>
    <ul class="flex flex-col">
      <li v-for="child in children" :key="child.id" class="flex items-center">
        <!-- A to-do has its box in front, as in Joplin's list of notes; a page that is not one has none (run 2.5). -->
        <TodoCheckbox v-if="child.isTodo" :page="child" :read-only="!tree.canEditPage(child.id)" />
        <RouterLink
          :to="{ name: 'page', params: { pageId: child.id } }"
          class="flex min-h-11 min-w-0 flex-1 items-center gap-space-sm rounded px-space-sm text-body-lg hover:bg-surface-container-high focus-visible:outline-2 focus-visible:outline-primary md:min-h-9"
        >
          <PageIcon :icon="child.icon" />
          <span
            class="min-w-0 flex-1 truncate"
            :class="isDone(child) ? 'text-outline line-through' : ''"
            >{{ child.title || t('tree.untitled') }}</span
          >
          <span
            v-if="dues.get(child.id)"
            class="shrink-0 text-label-md"
            :class="dues.get(child.id)!.overdue ? 'text-error' : 'text-on-surface-variant'"
            data-testid="todo-due"
            >{{ dues.get(child.id)!.text }}</span
          >
          <ReminderMark v-if="child.isTodo && child.reminder && !isDone(child)" />
          <!-- A page with pages of its own (a notebook) says how many, which is how it is told from a note here. -->
          <span v-if="countOf(child.id) > 0" class="shrink-0 text-label-md text-on-surface-variant">
            {{ t('page.childCount', { count: n(countOf(child.id)) }, countOf(child.id)) }}
          </span>
        </RouterLink>
      </li>
    </ul>
  </nav>
</template>
