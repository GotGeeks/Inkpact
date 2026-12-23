import { useI18n } from 'vue-i18n'

/** Why a dump was not made: the server's code as a sentence, with what to do about it. */
export function useBackupReason() {
  const { t } = useI18n()

  return function reasonText(reason: string | undefined): string {
    switch (reason) {
      case 'no_room':
        return t('admin.backups.reasons.no_room')
      case 'folder':
        return t('admin.backups.reasons.folder')
      case 'tool_missing':
        return t('admin.backups.reasons.tool_missing')
      default:
        return t('admin.backups.reasons.dump_failed')
    }
  }
}
