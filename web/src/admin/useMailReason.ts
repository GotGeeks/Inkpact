import { useI18n } from 'vue-i18n'

/** Why a mail did not go out (run 2.10): the server's code as a sentence, with what to do about it. */
export function useMailReason() {
  const { t } = useI18n()

  return function mailReasonText(reason: string | undefined): string {
    switch (reason) {
      case 'unreachable':
        return t('admin.mail.reasons.unreachable')
      case 'timeout':
        return t('admin.mail.reasons.timeout')
      case 'no_encryption':
        return t('admin.mail.reasons.no_encryption')
      case 'certificate':
        return t('admin.mail.reasons.certificate')
      case 'credentials':
        return t('admin.mail.reasons.credentials')
      case 'sender_refused':
        return t('admin.mail.reasons.sender_refused')
      case 'recipient_refused':
        return t('admin.mail.reasons.recipient_refused')
      case 'refused':
        return t('admin.mail.reasons.refused')
      default:
        return t('admin.mail.reasons.failed')
    }
  }
}
