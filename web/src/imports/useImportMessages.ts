import { useI18n } from 'vue-i18n'
import type { ImportReason } from './importApi'

/**
 * Turns the codes of an import's report into text in the language of the page. The keys are written out so that the
 * lint rule that finds unused translations can see them. A reason's `detail` is data (a tag name, a file name) that goes
 * into the sentence; an unknown code gets the generic message, so a newer server never shows a raw code.
 */
export function useImportMessages() {
  const { t, n } = useI18n()

  function reason(item: ImportReason): string {
    const detail = item.detail ?? ''
    const text = reasonText(item.code, detail)
    return item.count > 1
      ? t('import.reasons.repeated', { message: text, count: n(item.count) })
      : text
  }

  function reasonText(code: string, detail: string): string {
    switch (code) {
      case 'unsupported_element':
        return t('import.reasons.unsupported_element', { detail })
      case 'removed_element':
        return t('import.reasons.removed_element', { detail })
      case 'link_removed':
        return detail === 'relative'
          ? t('import.reasons.link_removed_relative')
          : t('import.reasons.link_removed', { detail })
      case 'note_link_pending':
        return t('import.reasons.note_link_pending')
      case 'note_link_missing':
        return t('import.reasons.note_link_missing')
      case 'note_link_anchor_dropped':
        return t('import.reasons.note_link_anchor_dropped')
      case 'resource_missing':
        return t('import.reasons.resource_missing')
      case 'resource_link_text_lost':
        return t('import.reasons.resource_link_text_lost')
      case 'external_image':
        return t('import.reasons.external_image')
      case 'image_not_kept':
        return t('import.reasons.image_not_kept')
      case 'footnote':
        return t('import.reasons.footnote')
      case 'definition_list':
        return t('import.reasons.definition_list')
      case 'math':
        return t('import.reasons.math')
      case 'highlight':
        return t('import.reasons.highlight')
      case 'sub_superscript':
        return t('import.reasons.sub_superscript')
      case 'mermaid':
        return t('import.reasons.mermaid')
      case 'nesting_flattened':
        return t('import.reasons.nesting_flattened')
      case 'mark_dropped':
        return t('import.reasons.mark_dropped')
      case 'truncated':
        return t('import.reasons.truncated')
      case 'encrypted':
        return t('import.reasons.encrypted')
      case 'item_too_large':
        return t('import.reasons.item_too_large')
      case 'no_room':
        return t('import.reasons.no_room')
      case 'stored_as_file':
        return t('import.reasons.stored_as_file')
      case 'resource_too_large':
        return t('import.reasons.resource_too_large', { detail })
      case 'resource_empty':
        return t('import.reasons.resource_empty', { detail })
      case 'notebook_missing':
        return t('import.reasons.notebook_missing')
      case 'notebook_cycle':
        return t('import.reasons.notebook_cycle')
      case 'notebook_in_trash':
        return t('import.reasons.notebook_in_trash')
      case 'notebook_deleted':
        return t('import.reasons.notebook_deleted')
      case 'parent_failed':
        return t('import.reasons.parent_failed')
      case 'content_conflict':
        return t('import.reasons.content_conflict')
      case 'title_kept':
        return t('import.reasons.title_kept')
      case 'icon_kept':
        return t('import.reasons.icon_kept')
      case 'icon_not_supported':
        return t('import.reasons.icon_not_supported')
      case 'notebook_kept':
        return t('import.reasons.notebook_kept')
      case 'todo_kept':
        return t('import.reasons.todo_kept')
      case 'completed_kept':
        return t('import.reasons.completed_kept')
      case 'due_kept':
        return t('import.reasons.due_kept')
      case 'tag_name_kept':
        return t('import.reasons.tag_name_kept', { detail })
      case 'base_unknown':
        return t('import.reasons.base_unknown')
      case 'move_target_in_trash':
        return t('import.reasons.move_target_in_trash')
      case 'move_target_deleted':
        return t('import.reasons.move_target_deleted')
      case 'move_cycle':
        return t('import.reasons.move_cycle')
      case 'move_target_missing':
        return t('import.reasons.move_target_missing')
      case 'deleted_in_joplin_kept':
        return t('import.reasons.deleted_in_joplin_kept')
      case 'deleted_in_joplin_not_empty':
        return t('import.reasons.deleted_in_joplin_not_empty')
      case 'conversion_failed':
        return t('import.reasons.conversion_failed')
      case 'item_failed':
        return t('import.reasons.item_failed')
      default:
        return t('import.reasons.unknown')
    }
  }

  function status(value: string): string {
    switch (value) {
      case 'imperfect':
        return t('import.status.imperfect')
      case 'conflict':
        return t('import.status.conflict')
      case 'skipped':
        return t('import.status.skipped')
      case 'failed':
        return t('import.status.failed')
      case 'updated':
        return t('import.status.updated')
      case 'kept':
        return t('import.status.kept')
      case 'conflict_copy':
        return t('import.status.conflict_copy')
      default:
        return t('import.status.imperfect')
    }
  }

  function kind(value: string): string {
    switch (value) {
      case 'notebook':
        return t('import.kind.notebook')
      case 'tag':
        return t('import.kind.tag')
      default:
        return t('import.kind.note')
    }
  }

  return { reason, status, kind }
}
