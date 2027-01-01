import { mount } from '@vue/test-utils'
import { describe, expect, it } from 'vitest'
import { LOGO_FILE, MIRROR, TINE } from '../brand/mark'
import { createAppI18n } from '../i18n'
import BrandLogo from './BrandLogo.vue'

const logo = (props: { tile?: boolean } = {}) =>
  mount(BrandLogo, { props, global: { plugins: [createAppI18n()] } })

describe('BrandLogo', () => {
  it('is one word in two tones, and one picture with that name for a screen reader', () => {
    const wrapper = logo()
    expect(wrapper.text()).toBe('Inkpact')
    expect(wrapper.get('.text-primary').text()).toBe('pact')
    expect(wrapper.attributes()).toMatchObject({ role: 'img', 'aria-label': 'Inkpact' })
  })

  it('draws the two halves of the nib, the right one as the mirror image of the left', () => {
    const [left, right] = logo().findAll('path')
    expect(left!.attributes('d')).toBe(TINE)
    expect(left!.attributes('transform')).toBeUndefined()
    expect(right!.attributes('d')).toBe(TINE)
    expect(right!.attributes('transform')).toBe(MIRROR)
  })

  it('has the mark on its tile when asked, from the same file as the favicon', () => {
    const wrapper = logo({ tile: true })
    expect(wrapper.find('svg').exists()).toBe(false)
    expect(wrapper.get('img').attributes()).toMatchObject({ src: LOGO_FILE, alt: '' })
    expect(wrapper.text()).toBe('Inkpact')
  })
})
