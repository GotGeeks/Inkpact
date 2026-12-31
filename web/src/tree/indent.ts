// Deeper levels are indented with classes that exist in the stylesheet; no style attribute is set. On a touch screen
// the steps are smaller (12 instead of 16 px), since the expand and actions buttons are 44 px wide there and a deep
// row on a narrow phone would otherwise keep no room for its title.
const indent = [
  'ps-2',
  'ps-6 pointer-coarse:ps-5',
  'ps-10 pointer-coarse:ps-8',
  'ps-14 pointer-coarse:ps-11',
  'ps-18 pointer-coarse:ps-14',
  'ps-22 pointer-coarse:ps-17',
  'ps-26 pointer-coarse:ps-20',
  'ps-30 pointer-coarse:ps-23',
  'ps-34 pointer-coarse:ps-26',
  'ps-38 pointer-coarse:ps-29',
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
