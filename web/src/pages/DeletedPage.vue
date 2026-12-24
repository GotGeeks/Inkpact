<script setup lang="ts">
import { computed, defineAsyncComponent, h, nextTick, ref, useId, useTemplateRef } from 'vue'
import { useI18n } from 'vue-i18n'
import { RouterLink } from 'vue-router'
import AppButton from '../components/AppButton.vue'
import type { OfflineDocument } from '../offline/offlineDocument'

/**
 * A page that was deleted for good while it was open here, or that this device still has changes of (run 2.9b, decision
 * 9). What did not reach the server is only on this device: the page stays to be read and copied, and goes when the
 * person says so. `unsaved`: there is such a change. `kept`: this device has saved it, so it is still there after a reload.
 * `removing`: what this device had of it is on its way out.
 */
const props = defineProps<{
  pageId: string
  title: string
  unsaved: boolean
  kept: boolean
  removing: boolean
  document: OfflineDocument | null
}>()
const emit = defineEmits<{ discard: [] }>()

type PageEditorComponent = typeof import('../editor/PageEditor.vue').default
const PageEditor = defineAsyncComponent({
  loader: () => import('../editor/PageEditor.vue'),
  loadingComponent: { render: () => h('div', { class: 'min-h-48', 'aria-busy': 'true' }) },
  delay: 0,
})

const { t } = useI18n()
const id = useId()
const editor = useTemplateRef<InstanceType<PageEditorComponent>>('editor')
/** Until the editor has loaded, the ref holds its placeholder, which has nothing to copy. */
const editorReady = computed(() => typeof editor.value?.copyAll === 'function')
/** What became of the last copy: on the clipboard, or only selected, because the browser does not let the app copy. */
const copied = ref<'copied' | 'selected' | null>(null)
const asking = ref(false)

async function copy() {
  // Emptied first, so that a second copy is said again.
  copied.value = null
  await nextTick()
  copied.value = editor.value?.copyAll() ? 'copied' : 'selected'
}

async function ask() {
  asking.value = true
  await nextTick()
  document.getElementById(`${id}-question`)?.focus()
}

async function keep() {
  asking.value = false
  await nextTick()
  document.getElementById(`${id}-remove`)?.focus()
}

const heading = ref<HTMLElement | null>(null)
async function remove() {
  asking.value = false
  emit('discard')
  // The button goes with the change it was about.
  await nextTick()
  heading.value?.focus()
}
</script>

<template>
  <section
    class="mx-auto flex max-w-3xl flex-col gap-space-md p-margin md:p-margin-desktop"
    :aria-busy="props.removing || undefined"
    data-testid="page-deleted"
  >
    <h1
      ref="heading"
      tabindex="-1"
      class="text-headline-xl-mobile focus-visible:outline-2 focus-visible:outline-primary md:text-headline-xl"
    >
      {{ t('page.deleted.title') }}
    </h1>
    <p role="alert" class="wrap-anywhere">
      {{ t('page.deleted.text', { title: props.title || t('tree.untitled') }) }}
      <template v-if="props.unsaved">
        {{ props.kept ? t('page.deleted.unsaved') : t('page.deleted.unsavedTab') }}
      </template>
    </p>

    <template v-if="props.unsaved">
      <div v-if="!asking" class="flex flex-wrap gap-space-sm">
        <!-- Not before the text is there: it is what is copied. -->
        <AppButton variant="primary" :disabled="!editorReady" @click="copy">{{
          t('page.deleted.copy')
        }}</AppButton>
        <AppButton :id="`${id}-remove`" @click="ask">{{ t('page.deleted.remove') }}</AppButton>
      </div>
      <div
        v-else
        role="group"
        :aria-labelledby="`${id}-question`"
        class="flex flex-col gap-space-sm"
      >
        <p
          :id="`${id}-question`"
          tabindex="-1"
          class="focus-visible:outline-2 focus-visible:outline-primary"
        >
          {{ t('page.deleted.removeQuestion') }}
        </p>
        <div class="flex flex-wrap gap-space-sm">
          <AppButton variant="primary" @click="remove">
            {{ t('page.deleted.removeConfirm') }}
          </AppButton>
          <AppButton @click="keep">{{ t('sync.keep') }}</AppButton>
        </div>
      </div>
      <p role="status" class="text-body-sm" data-testid="deleted-copied">
        <template v-if="copied === 'copied'">{{ t('page.deleted.copied') }}</template>
        <template v-else-if="copied === 'selected'">{{ t('page.deleted.selected') }}</template>
      </p>
    </template>

    <RouterLink :to="{ name: 'home' }" class="self-start text-primary underline">{{
      t('page.backToStart')
    }}</RouterLink>

    <PageEditor
      v-if="props.unsaved"
      :key="props.pageId"
      ref="editor"
      class="rounded border border-border-subtle p-space-md"
      :page-id="props.pageId"
      read-only
      :document="props.document"
    />
  </section>
</template>
