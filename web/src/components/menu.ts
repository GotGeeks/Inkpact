// What the parts of a menu look like (AppMenu.vue), for those that are no AppMenuItem: a choice with a check mark, a
// heading, a line between two groups, and a menu that opens from another one.

/** One line of a menu. On a touch screen it is as high as a finger needs. */
export const menuItem =
  'flex min-h-8 cursor-pointer items-center gap-space-sm rounded px-space-md text-body-sm outline-none data-[highlighted]:bg-primary/10 pointer-coarse:min-h-11'

export const menuLabel = 'px-space-md py-space-xs text-label-xs text-on-surface-variant'

export const menuSeparator = 'my-space-xs h-px bg-border-strong'

export const menuPanel =
  'z-50 min-w-48 rounded-md border border-border-strong bg-surface-elevated text-body-sm text-on-surface shadow-lg'
