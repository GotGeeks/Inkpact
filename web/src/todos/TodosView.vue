<script setup lang="ts">
import {
  DropdownMenuContent,
  DropdownMenuPortal,
  DropdownMenuRadioGroup,
  DropdownMenuRadioItem,
  DropdownMenuRoot,
  DropdownMenuTrigger,
} from 'reka-ui'
import { computed, nextTick, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { RouterLink, useRoute, useRouter } from 'vue-router'
import AppButton from '../components/AppButton.vue'
import AppIcon from '../components/AppIcon.vue'
import PageIcon from '../components/PageIcon.vue'
import { useCurrentPageStore } from '../stores/currentPage'
import { useNotificationsStore } from '../stores/notifications'
import { useTreeStore } from '../stores/tree'
import type { PageNode } from '../tree/types'
import ReminderMark from './ReminderMark.vue'
import TodoCheckbox from './TodoCheckbox.vue'
import { isDone } from './todo'
import { notebookOf, notebooksWithTodos, todoSections, type TodoSections } from './overview'
import { useDueText } from './useDueText'
import { useNow } from './useNow'

/**
 * The to-do overview (run 2.5): the open workspace's to-dos, overdue, today, upcoming, without a date and completed,
 * computed from the tree in the browser's time zone, so it shows what the person may see, shared pages included. It can
 * be narrowed to one notebook (a top-level page), kept in the address, and makes a new to-do there.
 */
const { t, n } = useI18n()
const tree = useTreeStore()
const route = useRoute()
const router = useRouter()
const current = useCurrentPageStore()
const notifications = useNotificationsStore()
const now = useNow()
const dueText = useDueText()

/** How many done to-dos are shown at a time. */
const COMPLETED_STEP = 50

const notebooks = computed(() => notebooksWithTodos(tree.pages))
/** The notebook in the address, when the tree has it with to-dos below it; otherwise all of them. */
const notebookId = computed(() => {
  const wanted = route.query.notebook
  return typeof wanted === 'string' && notebooks.value.some((page) => page.id === wanted)
    ? wanted
    : null
})
const notebookTitle = (id: string) => tree.byId.get(id)?.title || t('tree.untitled')

const sections = computed(() => todoSections(tree.pages, now.value, notebookId.value))
const total = computed(() =>
  Object.values(sections.value).reduce((sum: number, list: PageNode[]) => sum + list.length, 0),
)
const open = computed(() => [
  { key: 'overdue' as const, title: t('todos.sections.overdue') },
  { key: 'today' as const, title: t('todos.sections.today') },
  { key: 'upcoming' as const, title: t('todos.sections.upcoming') },
  { key: 'noDate' as const, title: t('todos.sections.noDate') },
])
const visible = (key: keyof TodoSections) => sections.value[key].length > 0

const showCompleted = ref(false)
const completedShown = ref(COMPLETED_STEP)

function chooseNotebook(id: string) {
  completedShown.value = COMPLETED_STEP
  void router.replace({ name: 'todos', query: id === 'all' ? {} : { notebook: id } })
}

/** The notebook a to-do is in, when that is not the to-do itself, nor the one the list is narrowed to. */
function placeOf(page: PageNode): string | null {
  if (notebookId.value) return null
  const notebook = notebookOf(tree.byId, page.id)
  return notebook === page.id ? null : notebookTitle(notebook)
}

function dueOf(page: PageNode): string | null {
  return page.dueAt ? dueText(page.dueAt, now.value) : null
}

/** Where a new to-do goes: the end of the chosen notebook, or the top level. Only where the person may make a page. */
const mayCreate = computed(() =>
  notebookId.value ? tree.canEditPage(notebookId.value) : tree.canEdit,
)

async function newTodo() {
  const result = await tree.create('', { parentId: notebookId.value }, { isTodo: true })
  if (!result) return
  const pageId = result.page.id
  current.requestTitleFocus(pageId)
  await router.push({ name: 'page', params: { pageId } })
  if (route.name !== 'page' || route.params.pageId !== pageId) {
    current.cancelTitleFocus(pageId)
    notifications.post({ type: 'pageCreated', pageId, title: result.page.title })
  }
}

/**
 * A ticked to-do leaves its section, and the box that had the focus goes with it: the focus stays in the section, on the
 * box that took its place (or the one before it), or on the section's heading when it is empty, or on the view's title.
 */
async function keepFocus(section: string, index: number) {
  await nextTick()
  const active = document.activeElement
  if (active && active !== document.body && document.contains(active)) return
  const boxes = [
    ...document.querySelectorAll<HTMLElement>(
      `[data-testid="todos-${section}"] [data-testid="todo-checkbox"]`,
    ),
  ]
  const next = boxes[Math.min(index, boxes.length - 1)]
  if (next) next.focus()
  else document.getElementById('todos-title')?.focus()
}

const menuItem =
  'flex min-h-11 cursor-pointer items-center gap-space-sm rounded px-space-md text-body-sm outline-none data-[highlighted]:bg-surface-container-high md:min-h-8'
</script>

<template>
  <section class="mx-auto flex max-w-3xl flex-col gap-space-lg p-margin md:p-margin-desktop">
    <header class="flex flex-col gap-space-xs">
      <h1
        id="todos-title"
        tabindex="-1"
        class="text-headline-xl-mobile outline-none md:text-headline-xl"
      >
        {{ t('todos.title') }}
      </h1>
      <p class="text-body-sm text-on-surface-variant">{{ t('todos.intro') }}</p>
    </header>

    <div class="flex flex-wrap items-center gap-space-sm">
      <DropdownMenuRoot v-if="notebooks.length > 0">
        <DropdownMenuTrigger as-child>
          <AppButton data-testid="todos-notebook">
            <span class="sr-only">{{ t('todos.notebookLabel') }}</span>
            {{ notebookId ? notebookTitle(notebookId) : t('todos.allNotebooks') }}
            <AppIcon name="chevron" class="shrink-0 rotate-90 text-on-surface-variant" />
          </AppButton>
        </DropdownMenuTrigger>
        <DropdownMenuPortal>
          <DropdownMenuContent
            side="bottom"
            align="start"
            :side-offset="4"
            class="z-50 max-h-96 min-w-48 overflow-y-auto rounded-md border border-border-subtle bg-surface-elevated p-space-xs text-on-surface shadow-lg"
          >
            <DropdownMenuRadioGroup
              :model-value="notebookId ?? 'all'"
              @update:model-value="chooseNotebook(String($event))"
            >
              <DropdownMenuRadioItem value="all" :class="menuItem">
                <span class="flex-1">{{ t('todos.allNotebooks') }}</span>
                <AppIcon v-if="!notebookId" name="check" class="shrink-0 text-primary" />
              </DropdownMenuRadioItem>
              <DropdownMenuRadioItem
                v-for="notebook in notebooks"
                :key="notebook.id"
                :value="notebook.id"
                :class="menuItem"
              >
                <PageIcon :icon="notebook.icon" class="me-space-xs" />
                <span class="min-w-0 flex-1 truncate">{{
                  notebook.title || t('tree.untitled')
                }}</span>
                <AppIcon
                  v-if="notebook.id === notebookId"
                  name="check"
                  class="shrink-0 text-primary"
                />
              </DropdownMenuRadioItem>
            </DropdownMenuRadioGroup>
          </DropdownMenuContent>
        </DropdownMenuPortal>
      </DropdownMenuRoot>
      <AppButton v-if="mayCreate" variant="primary" data-testid="todos-new" @click="newTodo">
        <AppIcon name="plus" />
        {{ t('todos.new') }}
      </AppButton>
    </div>

    <p v-if="!tree.loaded" role="status" class="text-body-lg text-on-surface-variant">
      {{ t('todos.loading') }}
    </p>
    <p
      v-else-if="total === 0"
      class="text-body-lg text-on-surface-variant"
      data-testid="todos-empty"
    >
      {{ t('todos.empty') }}
    </p>

    <template v-else>
      <section
        v-for="section in open.filter((item) => visible(item.key))"
        :key="section.key"
        :aria-labelledby="`todos-${section.key}`"
        :data-testid="`todos-${section.key}`"
        class="flex flex-col gap-space-xs"
      >
        <h2
          :id="`todos-${section.key}`"
          class="text-label-md uppercase"
          :class="section.key === 'overdue' ? 'text-error' : 'text-on-surface-variant'"
        >
          {{ section.title }}
          <span
            class="rounded-full bg-surface-container-high px-space-sm text-label-xs text-on-surface-variant"
            >{{ n(sections[section.key].length) }}</span
          >
        </h2>
        <ul class="flex flex-col">
          <li
            v-for="(page, index) in sections[section.key]"
            :key="page.id"
            class="flex items-center"
          >
            <TodoCheckbox
              :page="page"
              :read-only="!tree.canEditPage(page.id)"
              @toggled="keepFocus(section.key, index)"
            />
            <RouterLink
              :to="{ name: 'page', params: { pageId: page.id } }"
              class="flex min-h-11 min-w-0 flex-1 flex-wrap items-center gap-x-space-sm rounded px-space-sm text-body-lg hover:bg-surface-container-high focus-visible:outline-2 focus-visible:outline-primary md:min-h-9"
            >
              <PageIcon :icon="page.icon" />
              <span class="min-w-0 flex-1 truncate">{{ page.title || t('tree.untitled') }}</span>
              <span
                v-if="placeOf(page)"
                class="max-w-full truncate text-label-md text-on-surface-variant"
                >{{ t('todos.inNotebook', { notebook: placeOf(page) }) }}</span
              >
              <span
                v-if="dueOf(page)"
                class="shrink-0 text-label-md"
                :class="section.key === 'overdue' ? 'text-error' : 'text-on-surface-variant'"
                data-testid="todo-due"
                >{{ dueOf(page) }}</span
              >
              <ReminderMark v-if="page.reminder" />
            </RouterLink>
          </li>
        </ul>
      </section>

      <section
        v-if="visible('completed')"
        aria-labelledby="todos-completed"
        data-testid="todos-completed"
        class="flex flex-col gap-space-xs"
      >
        <h2 id="todos-completed" class="text-label-md text-on-surface-variant uppercase">
          <button
            type="button"
            :aria-expanded="showCompleted"
            aria-controls="todos-completed-list"
            class="flex min-h-11 items-center gap-space-xs rounded uppercase focus-visible:outline-2 focus-visible:outline-primary md:min-h-8"
            data-testid="todos-completed-toggle"
            @click="showCompleted = !showCompleted"
          >
            <AppIcon name="chevron" :class="showCompleted ? 'rotate-90' : ''" />
            {{ t('todos.sections.completed') }}
            <span class="rounded-full bg-surface-container-high px-space-sm text-label-xs">{{
              n(sections.completed.length)
            }}</span>
          </button>
        </h2>
        <ul v-if="showCompleted" id="todos-completed-list" class="flex flex-col">
          <li
            v-for="(page, index) in sections.completed.slice(0, completedShown)"
            :key="page.id"
            class="flex items-center"
          >
            <TodoCheckbox
              :page="page"
              :read-only="!tree.canEditPage(page.id)"
              @toggled="keepFocus('completed', index)"
            />
            <RouterLink
              :to="{ name: 'page', params: { pageId: page.id } }"
              class="flex min-h-11 min-w-0 flex-1 flex-wrap items-center gap-x-space-sm rounded px-space-sm text-body-lg hover:bg-surface-container-high focus-visible:outline-2 focus-visible:outline-primary md:min-h-9"
            >
              <PageIcon :icon="page.icon" />
              <span
                class="min-w-0 flex-1 truncate"
                :class="isDone(page) ? 'text-outline line-through' : ''"
                >{{ page.title || t('tree.untitled') }}</span
              >
              <span
                v-if="placeOf(page)"
                class="max-w-full truncate text-label-md text-on-surface-variant"
                >{{ t('todos.inNotebook', { notebook: placeOf(page) }) }}</span
              >
            </RouterLink>
          </li>
        </ul>
        <AppButton
          v-if="showCompleted && sections.completed.length > completedShown"
          class="self-start"
          data-testid="todos-more"
          @click="completedShown += COMPLETED_STEP"
        >
          {{ t('todos.showMore') }}
        </AppButton>
      </section>
    </template>
  </section>
</template>
