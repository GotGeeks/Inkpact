// Deeper levels are indented with classes that exist in the stylesheet; no style attribute is set. On a touch screen
// the steps are smaller (12 instead of 16 px), since the expand and actions buttons are 44 px wide there and a deep
// row on a narrow phone would otherwise keep no room for its title. The first level starts almost at the edge: those buttons
// have room around their icon already. With a mouse 2 px stay free, between the bar of the open page and a to-do's box.
const indent = [
  'ps-0.5 pointer-coarse:ps-0',
  'ps-4.5 pointer-coarse:ps-3',
  'ps-8.5 pointer-coarse:ps-6',
  'ps-12.5 pointer-coarse:ps-9',
  'ps-16.5 pointer-coarse:ps-12',
  'ps-20.5 pointer-coarse:ps-15',
  'ps-24.5 pointer-coarse:ps-18',
  'ps-28.5 pointer-coarse:ps-21',
  'ps-32.5 pointer-coarse:ps-24',
  'ps-36.5 pointer-coarse:ps-27',
] as const
// The same steps past the column of the handles, which stays at the edge at every level.
const indentPastHandle = [
  'ps-10',
  'ps-13',
  'ps-16',
  'ps-19',
  'ps-22',
  'ps-25',
  'ps-28',
  'ps-31',
  'ps-34',
  'ps-37',
] as const
/** How far a line of the sidebar is indented at its level. `handles`: the column of the drag handles is there. */
export const indentClass = (level: number, handles: boolean | undefined) =>
  (handles ? indentPastHandle : indent)[Math.min(level - 1, indent.length - 1)]
