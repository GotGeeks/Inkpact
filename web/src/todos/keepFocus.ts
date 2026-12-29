import { nextTick } from 'vue'

/**
 * A ticked to-do leaves its list, and the box that had the focus goes with it. The focus stays in that list, on the box
 * that took its place (or the one before it), or goes to the fallback when the list has no box left. A focus that is
 * still somewhere is left alone.
 */
export async function keepFocus(
  listTestId: string,
  index: number,
  fallback: () => HTMLElement | null | undefined,
) {
  await nextTick()
  const active = document.activeElement
  if (active && active !== document.body && document.contains(active)) return
  const boxes = [
    ...document.querySelectorAll<HTMLElement>(
      `[data-testid="${listTestId}"] [data-testid="todo-checkbox"]`,
    ),
  ]
  const next = boxes[Math.min(index, boxes.length - 1)] ?? fallback()
  next?.focus()
}
