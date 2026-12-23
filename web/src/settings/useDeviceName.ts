import { useI18n } from 'vue-i18n'
import { deviceOf } from './deviceName'

/** "Firefox on Windows", in the language of the page, for a browser's user agent. */
export function useDeviceName() {
  const { t } = useI18n()

  return function deviceName(userAgent: string | null): string {
    const { browser, system } = deviceOf(userAgent)
    return t('settings.account.deviceName', {
      browser: browser ?? t('settings.account.unknownBrowser'),
      system: system ?? t('settings.account.unknownSystem'),
    })
  }
}
