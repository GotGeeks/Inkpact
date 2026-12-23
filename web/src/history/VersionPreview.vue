<script setup lang="ts">
import { getSchema, type JSONContent } from '@tiptap/core'
import { EditorContent, useEditor } from '@tiptap/vue-3'
import { computed, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { useContentOptions } from '../editor/contentOptions'
import { comparedClasses, editorClasses } from '../editor/editorClasses'
import { createExtensions } from '../editor/extensions'
import { ChangeMarks, type ChangeLabel } from './changeMarks'
import { compareVersions, type Comparison } from './compareVersions'

/**
 * A version's content, read-only, in an editor of its own built from the page editor's extensions and its content options
 * (`useContentOptions`): the same schema, the same rules for links (an address is checked when it is rendered, a link to a
 * page in the trash is struck through) and for files (by id, from the app's own address). It has no Yjs document and no
 * socket, so nothing it does reaches the page that is open.
 *
 * With the version before it (run 2.7), it shows what changed since: one document with what was added and what was removed
 * marked in it. That is worked out when the component is made, so the panel makes it again to compare or to stop comparing.
 *
 * Its words (the label, a checkbox's, a file's) are set when it is made: the panel makes it again when the language changes.
 */
const props = defineProps<{
  content: JSONContent
  /** What a screen reader calls the content. */
  label: string
  /** The version before it, to mark what changed since; without it the version is shown as it was. */
  before?: { content: JSONContent; title: string; time: string }
  title?: string
}>()

const { t } = useI18n()
const options = useContentOptions()

/** The content does not fit this app's schema (a newer app made it): it is not shown in part. */
const unreadable = ref(false)

const extensions = createExtensions({
  placeholder: '',
  checkboxLabel: options.checkboxLabel,
  brokenLinks: options.brokenLinks,
  files: options.files,
  // A click on a link is taken and does nothing: the panel is for looking at a version, and leaving the page from it
  // (or a new tab, or the mail program for a mailto: link) is not what a click there means. Without this the browser
  // would follow the link, as the editor is read-only.
  openLink: () => {},
})

/** What changed since the version before: null when that cannot be shown, and why. */
const comparison = ((): { result: Comparison | null; tooLarge: boolean } => {
  const { before, content } = props
  if (!before) return { result: null, tooLarge: false }
  try {
    const schema = getSchema(extensions)
    const [older, newer] = [before.content, content].map((json) => {
      const doc = schema.nodeFromJSON(json)
      doc.check()
      return doc
    }) as [ReturnType<typeof schema.nodeFromJSON>, ReturnType<typeof schema.nodeFromJSON>]
    const result = compareVersions(older, newer)
    return { result, tooLarge: result === null }
  } catch {
    // One of the two holds something this app does not know: the version itself is still shown, or says so.
    return { result: null, tooLarge: false }
  }
})()

// Written out, so the lint rule that finds unused translations can see the keys.
function changeLabel(name: ChangeLabel): string {
  switch (name) {
    case 'added':
      return t('history.changes.added')
    case 'removed':
      return t('history.changes.removed')
    case 'formatting':
      return t('history.changes.formatting')
    case 'ticked':
      return t('history.changes.ticked')
    case 'unticked':
      return t('history.changes.unticked')
    case 'changed':
      return t('history.changes.changed')
  }
}

const changesNote = computed(() => {
  if (!props.before) return null
  if (comparison.tooLarge) return t('history.changes.tooLarge')
  if (!comparison.result) return t('history.changes.unreadable')
  return comparison.result.changes.length === 0
    ? t('history.changes.none', { time: props.before.time })
    : t('history.changes.legend', { time: props.before.time })
})
const titleBefore = computed(() =>
  props.before && props.before.title !== props.title
    ? t('history.changes.title', { title: props.before.title || t('tree.untitled') })
    : null,
)

const editor = useEditor({
  extensions: comparison.result
    ? [
        ...extensions,
        ChangeMarks.configure({ changes: comparison.result.changes, label: changeLabel }),
      ]
    : extensions,
  content: comparison.result ? comparison.result.doc.toJSON() : props.content,
  editable: false,
  // As in the page's editor: TipTap's stylesheet would be a <style> element, which the strict policy blocks.
  injectCSS: false,
  enableContentCheck: true,
  onContentError: () => (unreadable.value = true),
  editorProps: {
    attributes: {
      role: 'document',
      'aria-label': props.label,
      class: comparison.result ? comparedClasses : editorClasses,
    },
  },
})
// useEditor destroys the editor when the component goes.
options.keepLinksCurrent(editor)
</script>

<template>
  <p v-if="unreadable" role="alert" class="text-body-sm text-error">
    {{ t('history.versionUnreadable') }}
  </p>
  <template v-else>
    <div
      v-if="changesNote"
      class="flex flex-col gap-space-xs text-body-sm text-on-surface-variant"
      data-testid="changes-note"
    >
      <p>{{ changesNote }}</p>
      <p v-if="titleBefore">{{ titleBefore }}</p>
    </div>
    <EditorContent :editor="editor" data-testid="version-content" />
  </template>
</template>
