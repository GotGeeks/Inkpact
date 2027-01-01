<script setup lang="ts">
import { ref, useTemplateRef, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import AppButton from '../components/AppButton.vue'
import AppDialog from '../components/AppDialog.vue'
import PageIcon from '../components/PageIcon.vue'
import SubmitButton from '../components/SubmitButton.vue'
import TextField from '../components/TextField.vue'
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

const field = useTemplateRef<InstanceType<typeof TextField>>('field')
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
  <AppDialog
    form
    :open="page !== null"
    :title="t('icon.title', { title: page?.title || t('tree.untitled') })"
    :description="t('icon.description')"
    data-testid="icon-dialog"
    @close="emit('close')"
    @closed="emit('closed', $event)"
    @submit="submit"
  >
    <TextField
      id="page-icon"
      ref="field"
      v-model="draft"
      :label="t('icon.field')"
      autocomplete="off"
      announce-error
      :error="invalid ? t('icon.invalid') : undefined"
      @update:model-value="invalid = false"
    />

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

    <template v-if="page?.icon" #extra>
      <AppButton data-testid="icon-remove" @click="set(null)">
        <PageIcon :icon="page.icon" />
        {{ t('icon.remove') }}
      </AppButton>
    </template>
    <template #action>
      <SubmitButton>{{ t('icon.save') }}</SubmitButton>
    </template>
  </AppDialog>
</template>
