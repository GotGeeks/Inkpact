import { useI18n } from 'vue-i18n'
import { dueText } from './todo'

/** A due date as the lists show it, in the language of the page: "Today, 17:00", "Tomorrow, 09:30", "Mon 3 Mar, 10:30". */
export function useDueText() {
  const { t, locale } = useI18n()
  return function text(iso: string, now: Date): string {
    const due = dueText(iso, now, locale.value)
    switch (due.day) {
      case 'today':
        return t('todos.dueToday', { time: due.time })
      case 'tomorrow':
        return t('todos.dueTomorrow', { time: due.time })
      case 'yesterday':
        return t('todos.dueYesterday', { time: due.time })
      default:
        return due.text
    }
  }
}
