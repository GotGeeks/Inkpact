<script setup lang="ts">
import { DialogContent, DialogDescription, DialogPortal, DialogRoot, DialogTitle } from 'reka-ui'
import { ref, useId, useTemplateRef, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import AppButton from '../components/AppButton.vue'
import DialogBackdrop from '../components/DialogBackdrop.vue'
import PageIcon from '../components/PageIcon.vue'
import { useTreeStore } from '../stores/tree'
import { isOneEmoji, SUGGESTED_ICONS } from './pageIcon'
import type { PageChange, PageNode } from './types'

/** Gives a page an icon, or takes it away (issue 54): an emoji that is typed, pasted or picked. Open while there is a page. */
const props = defineProps<{ page: Pick<PageNode, 'id' | 'title' | 'icon'> | null }>()
const emit = defineEmits<{
  close: []
  /** The dialog is gone from the screen. Prevent it to give the focus a place other than where it was. */
  closed: [event: Event]
  /** The server's answer, for a page the tree does not hold. */
  changed: [change: PageChange]
}>()

const { t } = useI18n()
const tree = useTreeStore()

const fieldId = useId()
const field = useTemplateRef<HTMLInputElement>('field')
const draft = ref('')
const invalid = ref(false)

watch(
  () => props.page?.id,
  () => {
    draft.value = ''
    invalid.value = false
  },
)

async function set(icon: string | null) {
  const id = props.page?.id
  emit('close')
  if (!id) return
  const change = await tree.setIcon(id, icon)
  if (change) emit('changed', change)
}

function submit() {
  const icon = draft.value.trim()
  if (isOneEmoji(icon)) {
    void set(icon)
    return
  }
  invalid.value = true
  field.value?.focus()
}
</script>

<template>
  <DialogRoot :open="page !== null" @update:open="(open: boolean) => !open && emit('close')">
    <DialogPortal>
      <DialogBackdrop />
      <DialogContent
        class="fixed start-1/2 top-1/2 z-50 flex max-h-[80dvh] w-[min(28rem,calc(100vw-2rem))] -translate-x-1/2 -translate-y-1/2 flex-col gap-space-md scroll-p-space-sm overflow-y-auto rounded-lg border border-border-subtle bg-surface-panel p-space-lg text-on-surface shadow-lg"
        data-testid="icon-dialog"
        @close-auto-focus="emit('closed', $event)"
      >
        <DialogTitle class="text-headline-sm">{{
          t('icon.title', { title: page?.title || t('tree.untitled') })
        }}</DialogTitle>
        <DialogDescription class="text-body-sm text-on-surface-variant">{{
          t('icon.description')
        }}</DialogDescription>

        <form class="flex flex-col gap-space-xs" novalidate @submit.prevent="submit">
          <label :for="fieldId" class="text-label-md">{{ t('icon.field') }}</label>
          <div class="flex items-center gap-space-sm">
            <input
              :id="fieldId"
              ref="field"
              v-model="draft"
              type="text"
              autocomplete="off"
              :aria-invalid="invalid"
              :aria-describedby="invalid ? `${fieldId}-error` : undefined"
              data-testid="icon-field"
              class="min-h-11 min-w-0 flex-1 rounded border border-border-subtle bg-surface-canvas px-space-md text-body-lg text-on-surface focus-visible:outline-2 focus-visible:outline-primary md:min-h-9"
              @input="invalid = false"
            />
            <AppButton type="submit" variant="primary">{{ t('icon.save') }}</AppButton>
          </div>
          <p
            v-if="invalid"
            :id="`${fieldId}-error`"
            role="alert"
            class="text-body-sm text-error"
            data-testid="icon-error"
          >
            {{ t('icon.invalid') }}
          </p>
        </form>

        <div role="group" :aria-label="t('icon.suggestions')" class="flex flex-wrap">
          <button
            v-for="icon in SUGGESTED_ICONS"
            :key="icon"
            type="button"
            class="flex size-11 items-center justify-center rounded text-headline-sm hover:bg-surface-container-high focus-visible:outline-2 focus-visible:-outline-offset-2 focus-visible:outline-primary"
            @click="set(icon)"
          >
            {{ icon }}
          </button>
        </div>

        <div class="flex flex-wrap justify-end gap-space-sm">
          <AppButton v-if="page?.icon" data-testid="icon-remove" @click="set(null)">
            <PageIcon :icon="page.icon" />
            {{ t('icon.remove') }}
          </AppButton>
          <AppButton @click="emit('close')">{{ t('icon.cancel') }}</AppButton>
        </div>
      </DialogContent>
    </DialogPortal>
  </DialogRoot>
</template>
