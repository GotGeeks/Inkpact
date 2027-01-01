import { mount, type VueWrapper } from '@vue/test-utils'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { createAppI18n } from '../i18n'

let wrapper: VueWrapper | undefined
afterEach(() => {
  wrapper?.unmount()
  vi.unstubAllGlobals()
  vi.resetModules()
})

async function help(userAgent: string, locale: 'en' | 'nl' = 'en') {
  vi.stubGlobal('navigator', { userAgent, language: 'en' })
  const { default: ShortcutHelp } = await import('./ShortcutHelp.vue')
  wrapper = mount(ShortcutHelp, {
    global: { plugins: [createAppI18n(locale)] },
  })
  return wrapper.findAll('section').map((section) => ({
    title: section.get('h3').text(),
    keys: section.findAll('kbd').map((key) => key.text()),
  }))
}

describe('ShortcutHelp', () => {
  it('names every key, by the place where it works', async () => {
    expect(await help('Windows')).toEqual([
      { title: 'Everywhere', keys: ['Ctrl+K', 'Ctrl+Alt+K', 'Ctrl+Alt+N', 'F6'] },
      { title: 'In the search', keys: ['Enter', '↓', 'Esc'] },
      {
        title: 'In a page',
        keys: [
          '/',
          'Ctrl+B, Ctrl+I',
          'Ctrl+Z, Ctrl+Shift+Z',
          'Alt+↑, Alt+↓',
          'Tab, Shift+Tab',
          'Alt+F10',
        ],
      },
      {
        title: 'In the page list',
        keys: [
          '↑, ↓, Home, End',
          'A–Z',
          '→, ←',
          'Enter',
          'Space',
          'F2',
          'Shift+F10',
          'Alt+↑, Alt+↓',
          'Alt+→, Alt+←',
          'Delete',
          'Esc',
        ],
      },
      {
        title: 'In favorites, shared pages, to-dos, tags and the trash',
        keys: ['↑, ↓, Home, End', '→, ←', 'Enter', 'Space'],
      },
    ])
  })

  it('has the keys of a Mac on a Mac, and Dutch for a Dutch reader', async () => {
    const [everywhere, , , pageList] = await help('Macintosh; Intel Mac OS X', 'nl')
    expect(everywhere).toEqual({
      title: 'Overal',
      keys: ['⌘+K', '⌘+Option+K', '⌘+Option+N', 'F6'],
    })
    expect(pageList!.keys).toContain('Spatie')
  })

  it('can be scrolled with the keyboard', async () => {
    await help('Windows')
    const region = wrapper!.get('[data-testid="shortcut-help"]')
    expect(region.attributes('tabindex')).toBe('0')
    expect(region.attributes('aria-label')).toBe('Keyboard shortcuts')
  })
})
