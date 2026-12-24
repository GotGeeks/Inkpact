import { flushPromises, mount, type VueWrapper } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { createAppI18n, type Locale } from '../i18n'
import { useAuthStore } from '../stores/auth'
import { jsonResponse, ok, refused, stubApi, type Route } from '../testing/helpers'
import EmailForm from './EmailForm.vue'

const path = '/api/account/email/change'
let wrapper: VueWrapper | null = null
afterEach(() => {
  wrapper?.unmount()
  wrapper = null
  document.body.innerHTML = ''
  vi.unstubAllGlobals()
})

async function fillIn(route: Route, locale: Locale = 'en') {
  const fetchMock = stubApi([route])
  const pinia = createPinia()
  setActivePinia(pinia)
  useAuthStore().user = { id: '1', email: 'jos@example.com', displayName: 'Jos', isAdmin: false }
  wrapper = mount(EmailForm, {
    global: { plugins: [pinia, createAppI18n(locale)] },
    attachTo: document.body,
  })
  await wrapper.get('#new-email').setValue(' new@example.net ')
  await wrapper.get('#email-password').setValue('my password')
  await wrapper.get('form').trigger('submit')
  await flushPromises()
  return { form: wrapper, fetchMock }
}

describe('EmailForm', () => {
  it('asks for a link to the new address, and says that nothing changed yet', async () => {
    const { form, fetchMock } = await fillIn(ok('POST', path), 'nl')

    expect(JSON.parse(String((fetchMock.mock.calls[0]![1] as RequestInit).body))).toEqual({
      newEmail: 'new@example.net',
      password: 'my password',
      language: 'nl',
    })
    const sent = form.get('[data-testid="email-sent"]').text()
    expect(sent).toContain('Er is een link onderweg naar new@example.net.')
    expect(sent).toContain('Tot dan blijft je adres zoals het is.')
    expect(form.text()).toContain('Je logt in met jos@example.com')
    expect(form.get<HTMLInputElement>('#email-password').element.value).toBe('')
  })

  it.each([
    ['newEmail', 'email_taken', 'new-email', 'There is already an account with this address.'],
    ['newEmail', 'password_same_as_email', 'new-email', 'The password cannot be your email'],
    ['currentPassword', 'current_password_invalid', 'email-password', 'password'],
  ])('shows what is wrong with %s (%s) under its field', async (field, code, id, text) => {
    const { form } = await fillIn(refused('POST', path, 400, code, field))
    expect(form.get(`#${id}-error`).text()).toContain(text)
    expect(document.activeElement).toBe(form.get(`#${id}`).element)
    expect(form.find('[data-testid="email-sent"]').exists()).toBe(false)
  })

  it('shows anything else above the fields, and keeps what was typed', async () => {
    const { form } = await fillIn({
      method: 'POST',
      path,
      respond: () => jsonResponse(429, { code: 'email_change_limit' }),
    })
    expect(form.get('[role="alert"]').text()).toContain('Try again tomorrow.')
    expect(form.get<HTMLInputElement>('#new-email').element.value).toContain('new@example.net')
  })
})
