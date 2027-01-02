// What the parts of a menu look like (AppMenu.vue), for those that are no AppMenuItem: a choice with a check mark, a
// heading, a line between two groups, and a menu that opens from another one.

const line =
  'flex min-h-8 cursor-pointer items-center gap-space-sm rounded px-space-md text-body-sm pointer-coarse:min-h-11'

/** One line of a menu. On a touch screen it is as high as a finger needs. */
export const menuItem = `${line} outline-none data-[highlighted]:bg-primary/10`

/** The same for a link in a list that looks like a menu and is none: the browser's own focus goes through it. */
export const menuLink = `${line} hover:bg-primary/10 focus-visible:bg-primary/10 focus-visible:outline-2 focus-visible:-outline-offset-2 focus-visible:outline-primary`

export const menuLabel = 'px-space-md py-space-xs text-label-xs text-on-surface-variant'

export const menuSeparator = 'my-space-xs h-px bg-border-strong'

/** The frame, for a list that looks like a menu and has a width and a layer of its own. */
export const menuFrame =
  'rounded-md border border-border-strong bg-surface-elevated text-body-sm text-on-surface shadow-lg'

export const menuPanel = `z-50 min-w-48 ${menuFrame}`
