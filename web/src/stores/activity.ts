import { defineStore } from 'pinia'
import { computed, onScopeDispose, ref, watch } from 'vue'

/** Longer work that goes on in this tab, such as an upload or an import, for the icon in the browser's tab. */
export const useActivityStore = defineStore('activity', () => {
  const running = ref(0)
  const busy = computed(() => running.value > 0)
  return { running, busy }
})

/** Counts as work for as long as `working` is true, until the component that says so is gone. */
export function useActivity(working: () => boolean) {
  const activity = useActivityStore()
  let counted = false

  function count(now: boolean) {
    if (now === counted) return
    counted = now
    activity.running += now ? 1 : -1
  }

  watch(working, count, { immediate: true })
  onScopeDispose(() => count(false))
}
