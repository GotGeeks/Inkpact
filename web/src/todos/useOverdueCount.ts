import { computed, type ComputedRef } from 'vue'
import { useTreeStore } from '../stores/tree'
import { todoSections } from './overview'
import { useNow } from './useNow'

/** The open workspace's to-dos that are overdue (run 2.5), for the count beside the overview's entry in the menu. */
export function useOverdueCount(): ComputedRef<number> {
  const tree = useTreeStore()
  const now = useNow()
  return computed(() => todoSections(tree.pages, now.value).overdue.length)
}
