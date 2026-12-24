import { defineStore } from 'pinia'
import { computed, ref, shallowRef } from 'vue'
import { api, ApiError } from '../api'
import { useAuthStore } from './auth'

/** `GET /api/account/mail` (run 2.10): whether this server sends mail, and whether the person wants their reminders by mail. */
export interface AccountMail {
  available: boolean
  reminders: boolean
  /** The language and time zone of the mails; null while they are off. */
  language: string | null
  timeZone: string | null
}

/** The time zone of this browser, by its IANA name. */
export const browserZone = () => Intl.DateTimeFormat().resolvedOptions().timeZone || 'UTC'

export const useAccountMailStore = defineStore('accountMail', () => {
  const auth = useAuthStore()
  /** The newest answer, and whose it is: nobody sees what was answered to someone else. */
  const answer = shallowRef<{ userId: string; mail: AccountMail } | null>(null)
  const error = ref<string | null>(null)
  /** The token of a link to a new address, kept in this tab only while the person signs in to use it. */
  const confirmToken = ref<string | null>(null)
  let pending: { userId: string; promise: Promise<void> } | null = null
  /** Reads and changes go one after the other: an earlier change could be stored last, and an older answer shown last. */
  let queue: Promise<unknown> = Promise.resolve()

  const current = computed(() =>
    auth.user && answer.value?.userId === auth.user.id ? answer.value.mail : null,
  )

  async function read(userId: string) {
    const mail = await api<AccountMail>('GET', '/api/account/mail')
    answer.value = { userId, mail }
  }

  /** Reads it again. Two parts of the settings ask at the same time, and get one answer. */
  function load(): Promise<void> {
    const userId = auth.user?.id
    if (!userId) return Promise.resolve()
    if (pending?.userId === userId) return pending.promise
    error.value = null
    const promise = inTurn(() => read(userId))
      .catch((caught: unknown) => {
        error.value = caught instanceof ApiError ? caught.code : 'unknown'
      })
      .finally(() => {
        if (pending?.promise === promise) pending = null
      })
    pending = { userId, promise }
    return promise
  }

  function inTurn<T>(action: () => Promise<T>): Promise<T> {
    const result = queue.then(action)
    queue = result.catch(() => undefined)
    return result
  }

  /** On, in this language and zone; also for whoever has it on and wants the mails in another one. */
  function turnOn(language: string, timeZone: string): Promise<void> {
    const userId = auth.user?.id
    return inTurn(async () => {
      const mail = await api<AccountMail>('PUT', '/api/account/mail/reminders', {
        language,
        timeZone,
      })
      if (userId) answer.value = { userId, mail }
    })
  }

  function turnOff(): Promise<void> {
    const userId = auth.user?.id
    return inTurn(async () => {
      await api('DELETE', '/api/account/mail/reminders')
      const mail = answer.value
      if (userId && mail?.userId === userId)
        answer.value = {
          userId,
          mail: { ...mail.mail, reminders: false, language: null, timeZone: null },
        }
    })
  }

  /**
   * The person chose another language for the app: their mails follow, when they get any. Read first, as another device may have
   * turned them on or off. A failure is not worth a message: the settings show the language, with a button.
   */
  async function followLanguage(language: string) {
    const userId = auth.user?.id
    if (!userId) return
    await inTurn(async () => {
      await read(userId)
      const mail = current.value
      if (!mail?.reminders || mail.language === language) return
      answer.value = {
        userId,
        mail: await api<AccountMail>('PUT', '/api/account/mail/reminders', {
          language,
          timeZone: mail.timeZone ?? browserZone(),
        }),
      }
    }).catch((caught: unknown) =>
      console.error('The language of the mails was not changed', caught),
    )
  }

  return { current, error, confirmToken, load, turnOn, turnOff, followLanguage }
})
