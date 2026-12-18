import { onScopeDispose, ref, type Ref } from 'vue'

/**
 * The time now, moved on every minute and when the tab comes back to the foreground (run 2.5), so a to-do whose time
 * passes is shown as overdue without a reload. Stops with the component or scope that asked for it.
 */
export function useNow(): Ref<Date> {
  const now = ref(new Date())
  const tick = () => {
    now.value = new Date()
  }
  const timer = setInterval(tick, 60_000)
  const onVisible = () => {
    if (document.visibilityState === 'visible') tick()
  }
  document.addEventListener('visibilitychange', onVisible)
  onScopeDispose(() => {
    clearInterval(timer)
    document.removeEventListener('visibilitychange', onVisible)
  })
  return now
}
