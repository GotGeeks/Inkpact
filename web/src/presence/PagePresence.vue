<script setup lang="ts">
import { PopoverContent, PopoverPortal, PopoverRoot, PopoverTrigger } from 'reka-ui'
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import { fillClass, initials, nameOf, type Person } from './people'

/**
 * Who else has the page open (run 2.7, decision 3): round initials that open the list of names. Nothing is said to a screen
 * reader when someone comes or goes; the button's name says who is here.
 */
const props = defineProps<{
  people: readonly Person[]
  /** This browser opened a share link: it is told no names. */
  seenByGuest?: boolean
}>()

const { t, locale } = useI18n()

/** Circles that fit beside the page's buttons, on a wide screen and on a phone; the rest is a number. */
const WIDE = 3
const PHONE = 1

const shown = computed(() =>
  props.people.map((person) => {
    const name = nameOf(person, props.seenByGuest, t)
    return { key: person.key, name, initials: initials(name, locale.value), colour: person.colour }
  }),
)
const names = computed(() => shown.value.map((person) => person.name).join(', '))

const circle =
  'flex size-6 shrink-0 items-center justify-center rounded-full text-label-xs text-presence-text'
const more =
  'size-6 shrink-0 items-center justify-center rounded-full bg-surface-container-highest text-label-xs text-on-surface ring-2 ring-surface-canvas'
</script>

<template>
  <PopoverRoot v-if="shown.length > 0">
    <PopoverTrigger as-child>
      <button
        type="button"
        data-testid="page-presence"
        class="flex min-h-11 min-w-11 shrink-0 items-center justify-center -space-x-space-xs rounded hover:bg-surface-elevated focus-visible:outline-2 focus-visible:outline-primary min-[360px]:px-space-xs md:min-h-9 md:min-w-9"
      >
        <span class="sr-only">{{ t('presence.alsoHere', { names }) }}</span>
        <span
          v-for="(person, index) in shown.slice(0, WIDE)"
          :key="person.key"
          aria-hidden="true"
          data-testid="presence-avatar"
          :class="[
            circle,
            fillClass[person.colour],
            'ring-2 ring-surface-canvas',
            index >= PHONE ? 'max-md:hidden' : '',
          ]"
          >{{ person.initials }}</span
        >
        <span v-if="shown.length > PHONE" aria-hidden="true" :class="[more, 'flex md:hidden']">{{
          t('presence.more', { count: shown.length - PHONE })
        }}</span>
        <span v-if="shown.length > WIDE" aria-hidden="true" :class="[more, 'hidden md:flex']">{{
          t('presence.more', { count: shown.length - WIDE })
        }}</span>
      </button>
    </PopoverTrigger>
    <PopoverPortal>
      <PopoverContent
        side="bottom"
        align="end"
        :side-offset="4"
        :collision-padding="8"
        data-testid="presence-list"
        class="z-50 max-h-[70dvh] max-w-[calc(100vw-1rem)] min-w-48 overflow-y-auto rounded-md border border-border-subtle bg-surface-elevated p-space-md text-on-surface shadow-lg outline-none"
      >
        <h2 class="pb-space-sm text-label-xs text-on-surface-variant">
          {{ t('presence.title') }}
        </h2>
        <ul class="flex flex-col gap-space-sm">
          <li
            v-for="person in shown"
            :key="person.key"
            class="flex items-center gap-space-sm text-body-sm"
          >
            <span aria-hidden="true" :class="[circle, fillClass[person.colour]]">{{
              person.initials
            }}</span>
            <span class="min-w-0 truncate">{{ person.name }}</span>
          </li>
        </ul>
      </PopoverContent>
    </PopoverPortal>
  </PopoverRoot>
</template>
