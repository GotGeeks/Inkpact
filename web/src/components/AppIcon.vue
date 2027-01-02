<script setup lang="ts">
// A handful of 24 px outline icons, drawn here so that nothing is fetched and no icon font is needed. The paths are
// static; none of this comes from content.
defineProps<{
  name:
    | 'chevron'
    | 'plus'
    | 'trash'
    | 'close'
    | 'restore'
    | 'page'
    | 'folder'
    | 'folderOpen'
    | 'sliders'
    | 'enter'
    | 'user'
    | 'check'
    | 'text'
    | 'heading'
    | 'bulletList'
    | 'numberedList'
    | 'checklist'
    | 'quote'
    | 'code'
    | 'table'
    | 'divider'
    | 'undo'
    | 'redo'
    | 'bold'
    | 'italic'
    | 'slash'
    | 'link'
    | 'grip'
    | 'image'
    | 'file'
    | 'upload'
    | 'search'
    | 'tag'
    | 'star'
    | 'history'
    | 'todo'
    | 'todoDone'
    | 'completed'
    | 'bell'
    | 'share'
    | 'lock'
    | 'unlock'
    | 'calendar'
    | 'smile'
    | 'pencil'
    | 'moveTo'
    | 'turnInto'
    | 'copy'
    | 'arrowUp'
    | 'arrowDown'
    | 'shield'
    | 'signOut'
    | 'devices'
}>()

const paths = {
  chevron: 'm9 6 6 6-6 6',
  plus: 'M12 5v14M5 12h14',
  trash: 'M4 7h16M10 11v6M14 11v6M6 7l1 12a2 2 0 0 0 2 2h6a2 2 0 0 0 2-2l1-12M9 7V4h6v3',
  close: 'M6 6l12 12M18 6 6 18',
  restore: 'M4 12a8 8 0 1 0 3-6.2M4 4v4h4',
  page: 'M7 3h7l5 5v13H7zM14 3v5h5',
  folder: 'M4 6a1 1 0 0 1 1-1h4.5l2 2.5H19a1 1 0 0 1 1 1V18a1 1 0 0 1-1 1H5a1 1 0 0 1-1-1z',
  folderOpen:
    'M4 18V6a1 1 0 0 1 1-1h4.5l2 2.5H18a1 1 0 0 1 1 1V11M4 18l2.6-6.3a1 1 0 0 1 .9-.7H21l-2.7 7.3a1 1 0 0 1-.9.7H5a1 1 0 0 1-1-1z',
  sliders:
    'M4 8h7M17 8h3M14 5a3 3 0 1 0 0 6 3 3 0 0 0 0-6M4 16h3M13 16h7M10 13a3 3 0 1 0 0 6 3 3 0 0 0 0-6',
  enter: 'M19 6v5a2 2 0 0 1-2 2H6M10 9l-4 4 4 4',
  check: 'm5 12 5 5 9-10',
  user: 'M12 12a4 4 0 1 0 0-8 4 4 0 0 0 0 8M4 21a8 8 0 0 1 16 0',
  text: 'M5 6V5h14v1M12 5v14M9 19h6',
  heading: 'M6 5v14M18 5v14M6 12h12',
  bulletList: 'M9 6h11M9 12h11M9 18h11M4.5 6h.01M4.5 12h.01M4.5 18h.01',
  numberedList: 'M10 6h10M10 12h10M10 18h10M4 5l1.5-1v4M4 14h3l-3 3h3',
  checklist: 'M4 6l1.5 1.5L8 5M4 15l1.5 1.5L8 14M11 7h9M11 16h9',
  quote: 'M5 17v-4a4 4 0 0 1 4-4M13 17v-4a4 4 0 0 1 4-4M5 17h4v-4H5M13 17h4v-4h-4',
  code: 'm8 8-4 4 4 4M16 8l4 4-4 4M13.5 5l-3 14',
  table: 'M4 5h16v14H4zM4 10h16M4 15h16M10 5v14',
  divider: 'M4 12h16M8 7h8M8 17h8',
  undo: 'M9 14 4 9l5-5M4 9h10a6 6 0 0 1 0 12h-3',
  redo: 'm15 14 5-5-5-5M20 9H10a6 6 0 0 0 0 12h3',
  bold: 'M7 5h6a3.5 3.5 0 0 1 0 7H7zM7 12h7a3.5 3.5 0 0 1 0 7H7z',
  italic: 'M14 5h-4M14 19h-4M15 5l-6 14',
  slash: 'M16 4 8 20',
  link: 'M10 14a4 4 0 0 0 5.7 0l3-3a4 4 0 0 0-5.7-5.7l-1 1M14 10a4 4 0 0 0-5.7 0l-3 3a4 4 0 0 0 5.7 5.7l1-1',
  grip: 'M9 6h.01M15 6h.01M9 12h.01M15 12h.01M9 18h.01M15 18h.01',
  image: 'M4 5h16v14H4zM4 16l5-5 4 4 2-2 5 5M15 9h.01',
  file: 'm20 11-8.5 8.5a5 5 0 0 1-7-7L13 4a3.5 3.5 0 0 1 5 5l-8.5 8.5a2 2 0 0 1-3-3L14 7',
  upload: 'M12 16V4M7 9l5-5 5 5M4 20h16',
  search: 'M11 4a7 7 0 1 0 0 14 7 7 0 0 0 0-14ZM21 21l-4.3-4.3',
  tag: 'M12.6 3H6a2 2 0 0 0-2 2v6.6a2 2 0 0 0 .6 1.4l8.4 8.4a2 2 0 0 0 2.8 0l6-6a2 2 0 0 0 0-2.8L13.4 3.6A2 2 0 0 0 12.6 3ZM7.5 8h.01',
  star: 'm12 3 2.7 5.6 6.1.9-4.4 4.3 1 6.1L12 17l-5.4 2.9 1-6.1L3.2 9.5l6.1-.9z',
  history: 'M3 12a9 9 0 1 0 2.6-6.4M3 4v4h4M12 7v5l3 2',
  todo: 'M5 5h14v14H5z',
  todoDone: 'M5 5h14v14H5zM8.5 12l2.5 2.5 4.5-5',
  completed: 'M12 3a9 9 0 1 0 0 18 9 9 0 0 0 0-18ZM8 12.5l2.5 2.5 5-5.5',
  bell: 'M6 16v-5a6 6 0 0 1 12 0v5l2 2H4zM10 20a2 2 0 0 0 4 0',
  share:
    'M18 8a3 3 0 1 0 0-6 3 3 0 0 0 0 6M6 15a3 3 0 1 0 0-6 3 3 0 0 0 0 6M18 22a3 3 0 1 0 0-6 3 3 0 0 0 0 6M8.6 13.5l6.8 4M15.4 6.5l-6.8 4',
  lock: 'M6 11h12v9H6zM8 11V8a4 4 0 0 1 8 0v3',
  unlock: 'M6 11h12v9H6zM8 11V8a4 4 0 0 1 7.7-1.5',
  calendar: 'M5 6h14v14H5zM5 10.5h14M9 3.5V6M15 3.5V6',
  smile: 'M12 3a9 9 0 1 0 0 18 9 9 0 0 0 0-18ZM8.5 14a4 4 0 0 0 7 0M9 9.5h.01M15 9.5h.01',
  pencil: 'M4 20l1-4.5L16.5 4a2.1 2.1 0 0 1 3 3L8 18.5zM14 6.5l3 3',
  moveTo: 'M4 12h11M11 8l4 4-4 4M20 5v14',
  turnInto: 'M4 8h15M16 5l3 3-3 3M20 16H5M8 13l-3 3 3 3',
  copy: 'M9 9h11v11H9zM5 15H4V4h11v1',
  arrowUp: 'M12 19V5M6 11l6-6 6 6',
  arrowDown: 'M12 5v14M6 13l6 6 6-6',
  shield: 'm12 3 7 3v5c0 4.5-3 8-7 10-4-2-7-5.5-7-10V6z',
  signOut: 'M14 4H5v16h9M10 12h10M16 8l4 4-4 4',
  devices: 'M15 16H3V5h14v3M7 20h5M15 11h6v9h-6z',
} as const
</script>

<template>
  <svg
    aria-hidden="true"
    focusable="false"
    class="size-4 shrink-0"
    viewBox="0 0 24 24"
    fill="none"
    stroke="currentColor"
    stroke-width="2"
    stroke-linecap="round"
    stroke-linejoin="round"
  >
    <path :d="paths[name]" />
  </svg>
</template>
