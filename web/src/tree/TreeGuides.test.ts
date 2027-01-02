import { mount } from '@vue/test-utils'
import { describe, expect, it } from 'vitest'
import { MAX_INDENT } from './indent'
import TreeGuides from './TreeGuides.vue'

describe('TreeGuides', () => {
  const draw = (guides: boolean[], open = false) => {
    const wrapper = mount(TreeGuides, { props: { guides, open, to: 'icon' } })
    const count = (name: string) => wrapper.findAll(`[data-testid="${name}"]`).length
    return [count('guide-down'), count('guide-branch'), count('guide-begin')]
  }

  it('draws nothing at the top level, but for the start of the line of a folder that is open', () => {
    expect(draw([])).toEqual([0, 0, 0])
    expect(draw([], true)).toEqual([0, 0, 1])
  })

  it('has one branch, and leaves out the line of a folder that ended above', () => {
    expect(draw([true, true])).toEqual([2, 1, 0])
    expect(draw([false, true])).toEqual([1, 1, 0])
    expect(draw([true, false], true)).toEqual([2, 1, 1])
  })

  it('adds no line past the deepest indent', () => {
    const deepest = Array<boolean>(MAX_INDENT - 1).fill(true)
    expect(draw(deepest, true)).toEqual([MAX_INDENT - 1, 1, 0])
    expect(draw([...deepest, true, true], true)).toEqual([MAX_INDENT - 1, 1, 0])
  })

  it('is hidden from a screen reader, which has the level of the row', () => {
    const guides = mount(TreeGuides, { props: { guides: [false], to: 'title' } })
    expect(guides.get('[data-testid="tree-guides"]').attributes('aria-hidden')).toBe('true')
  })
})
