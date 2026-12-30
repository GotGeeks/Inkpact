/** The longest icon the server keeps, in UTF-16 units (`PageIcon.MaxLength`). */
const MAX_LENGTH = 32

const picture =
  '\\p{Extended_Pictographic}(?:\\uFE0F|\\p{Emoji_Modifier}|[\\u{E0020}-\\u{E007E}]+\\u{E007F})?'
const emoji = new RegExp(
  `^(?:\\p{Regional_Indicator}{2}|[0-9#*]\\uFE0F\\u20E3|${picture}(?:\\u200D${picture})*)$`,
  'u',
)

/** Whether a text is one emoji, by the rule the server has (`PageIcon.cs`), which decides: this is to say it before sending. */
export function isOneEmoji(text: string): boolean {
  return text.length <= MAX_LENGTH && emoji.test(text)
}

/** The icon a new folder starts with. */
export const FOLDER_ICON = '📁'

/** What the picker offers, for a keyboard without emoji: a few for the notebooks people make. Any other can be typed. */
export const SUGGESTED_ICONS = [
  FOLDER_ICON,
  '📓',
  '📅',
  '📌',
  '💡',
  '✅',
  '⭐',
  '❤️',
  '🏠',
  '💼',
  '💶',
  '🛒',
  '🍳',
  '🧳',
  '🚗',
  '🌱',
  '🐾',
  '🎓',
  '📚',
  '🎵',
  '🎮',
  '🏃',
  '👪',
  '🔧',
] as const
