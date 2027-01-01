<script setup lang="ts">
import { computed, ref, shallowRef } from 'vue'
import { useI18n } from 'vue-i18n'
import AppButton from '../components/AppButton.vue'
import AppIcon from '../components/AppIcon.vue'
import PageIcon from '../components/PageIcon.vue'
import { focusPlace, placeIn, vRowKeys, type Place } from '../components/rowKeys'
import { useTreeStore } from '../stores/tree'
import type { PageNode } from '../tree/types'
import DeleteForGoodDialog from './DeleteForGoodDialog.vue'

const { t, d, n } = useI18n()
const tree = useTreeStore()

/** Only the owner deletes for good before the time is up (run 2.9b, decision 2). */
const isOwner = computed(() => tree.workspace?.role === 'owner')
/** The server keeps the trash until someone empties it (`Trash__RetentionDays` is 0): then no page has a day. */
const keptForGood = computed(
  () => tree.trash.length > 0 && tree.trash.every((page) => page.deletesAt === undefined),
)

const DAY_MS = 24 * 60 * 60 * 1000
/** In how many days the page goes. The server looks once a day, so it can take up to a day more. */
function whenItGoes(deletesAt: string): string {
  const days = Math.max(0, Math.ceil((Date.parse(deletesAt) - Date.now()) / DAY_MS))
  return t('trash.deletesIn', { n: n(days) }, days)
}

const asking = shallowRef<PageNode | 'all' | null>(null)
const heading = ref<HTMLElement | null>(null)
const list = ref<HTMLElement | null>(null)
/** The button that asked, and where it was. Remembered here, as a tap does not focus a button in Safari on an iPhone. */
let asker: { button: HTMLElement; place: Place | null } | null = null
function ask(what: PageNode | 'all', event: MouseEvent) {
  const button = event.currentTarget as HTMLElement
  asker = { button, place: list.value && placeIn(list.value, button) }
  asking.value = what
  // The number in the question comes from the list, which can be of a while ago.
  void tree.refresh()
}
/** The focus goes back to the button that asked; when that went with its page, to the next page, or else to the heading. */
function focusAfter() {
  const from = asker
  asker = null
  if (from?.button.isConnected) from.button.focus()
  else if (!from?.place || !list.value || !focusPlace(list.value, from.place))
    heading.value?.focus()
}
</script>

<template>
  <section class="mx-auto flex max-w-3xl flex-col gap-space-lg p-margin md:p-margin-desktop">
    <header class="flex flex-col gap-space-xs">
      <h1
        ref="heading"
        tabindex="-1"
        class="text-headline-xl-mobile focus-visible:outline-2 focus-visible:outline-primary md:text-headline-xl"
      >
        {{ t('trash.title') }}
      </h1>
      <p class="text-body-sm text-on-surface-variant">{{ t('trash.intro') }}</p>
      <p
        v-if="tree.trash.length > 0"
        class="text-body-sm text-on-surface-variant"
        data-testid="trash-rule"
      >
        {{ keptForGood ? t('trash.kept') : t('trash.goes') }}
      </p>
    </header>

    <p v-if="tree.trash.length === 0" class="text-body-lg text-on-surface-variant">
      {{ t('trash.empty') }}
    </p>

    <template v-else>
      <AppButton
        v-if="isOwner"
        class="self-start"
        data-testid="trash-empty"
        @click="ask('all', $event)"
      >
        {{ t('trash.emptyAll') }}
      </AppButton>
      <ul
        ref="list"
        v-row-keys="() => heading"
        class="flex flex-col gap-space-sm"
        data-testid="trash-list"
      >
        <li
          v-for="page in tree.trash"
          :key="page.id"
          class="flex flex-wrap items-center gap-space-md rounded border border-border-subtle bg-surface-panel p-space-md"
        >
          <!-- The text keeps a readable width: on a phone the buttons go below it. -->
          <div class="flex min-w-48 flex-1 items-center gap-space-md">
            <PageIcon
              :icon="page.icon"
              :kind="page.kind"
              fallback
              :class="page.kind ? '' : 'text-on-surface-variant'"
            />
            <div class="min-w-0 flex-1">
              <p
                class="truncate text-body-lg"
                :class="page.title ? '' : 'text-on-surface-variant italic'"
              >
                {{ page.title || t('tree.untitled') }}
              </p>
              <p v-if="page.pagesBelow" class="text-body-sm text-on-surface-variant">
                {{ t('trash.below', { n: n(page.pagesBelow) }, page.pagesBelow) }}
              </p>
              <p v-if="page.deletedAt" class="text-body-sm text-on-surface-variant">
                {{ t('trash.deleted', { when: d(new Date(page.deletedAt), 'trash') }) }}
              </p>
              <p v-if="page.deletesAt" class="text-body-sm text-on-surface-variant">
                {{ whenItGoes(page.deletesAt) }}
              </p>
            </div>
          </div>
          <div v-if="tree.canEdit" class="flex flex-wrap gap-space-sm">
            <button
              type="button"
              class="flex min-h-11 items-center gap-space-xs rounded border border-border-strong px-space-md text-label-md hover:bg-surface-elevated focus-visible:outline-2 focus-visible:outline-primary md:min-h-9"
              :aria-label="t('trash.restoreNamed', { title: page.title || t('tree.untitled') })"
              @click="tree.restore(page.id)"
            >
              <AppIcon name="restore" />
              {{ t('trash.restore') }}
            </button>
            <button
              v-if="isOwner"
              type="button"
              class="flex min-h-11 items-center rounded px-space-md text-label-md text-error hover:bg-surface-elevated focus-visible:outline-2 focus-visible:outline-primary md:min-h-9"
              :aria-label="t('trash.deleteNowNamed', { title: page.title || t('tree.untitled') })"
              @click="ask(page, $event)"
            >
              {{ t('trash.deleteNow') }}
            </button>
          </div>
        </li>
      </ul>
    </template>

    <DeleteForGoodDialog :what="asking" @close="asking = null" @closed.prevent="focusAfter" />
  </section>
</template>
