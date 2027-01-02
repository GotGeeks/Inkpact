// Deeper levels are indented with classes that exist in the stylesheet; no style attribute is set. Every step is 16 px, which
// is what the lines between a folder and what is in it need (TreeGuides). On a touch screen the first level starts at the edge:
// the buttons there have room around their icon already. With a mouse 2 px stay free, between the bar of the open page and a
// to-do's box.
const indent = [
  'ps-0.5 pointer-coarse:ps-0',
  'ps-4.5 pointer-coarse:ps-4',
  'ps-8.5 pointer-coarse:ps-8',
  'ps-12.5 pointer-coarse:ps-12',
  'ps-16.5 pointer-coarse:ps-16',
  'ps-20.5 pointer-coarse:ps-20',
  'ps-24.5 pointer-coarse:ps-24',
  'ps-28.5 pointer-coarse:ps-28',
  'ps-32.5 pointer-coarse:ps-32',
  'ps-36.5 pointer-coarse:ps-36',
] as const
// The same steps past the column of the handles, which stays at the edge at every level.
const indentPastHandle = [
  'ps-10',
  'ps-14',
  'ps-18',
  'ps-22',
  'ps-26',
  'ps-30',
  'ps-34',
  'ps-38',
  'ps-42',
  'ps-46',
] as const
/** From this level on the lines are not indented any further. */
export const MAX_INDENT = indent.length

/** How far a line of the sidebar is indented at its level. `handles`: the column of the drag handles is there. */
export const indentClass = (level: number, handles: boolean | undefined) =>
  (handles ? indentPastHandle : indent)[Math.min(level, MAX_INDENT) - 1]
