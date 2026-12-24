import type { APIRequestContext, Page, TestInfo } from '@playwright/test'
import { ADMIN, SIGNED_OUT } from './credentials'
import { expect, test, watchPage } from './fixtures'
import {
  chooseLanguage,
  closeDrawer,
  expectHome,
  expectLoginPage,
  openUserMenu,
  secondPerson,
  signInThroughTheForm,
  signOut,
} from './helpers'
import type { Mail } from './mailServer'

/**
 * What goes by mail (run 2.10), from the screen through the server to a mailbox and back with the link in it. The mailbox is a small
 * one that runs next to the server (`mailServer.ts`). Every test makes somebody of its own.
 */
const MAILBOX = 'http://127.0.0.1:5093'

const unique = (testInfo: TestInfo, name: string) =>
  `${name}-${testInfo.project.name}-${Date.now().toString(36)}-${Math.random().toString(36).slice(2, 6)}@example.com`

// A server that was started without mail (E2E_BASE_URL, such as the container) has nothing to test here.
test.beforeEach(async ({ request }) => {
  const state = (await (await request.get('/api/auth/state')).json()) as { passwordReset: boolean }
  test.skip(!state.passwordReset, 'this server sends no mail')
})

/** The newest mail to an address, once there are this many. */
async function mailTo(request: APIRequestContext, address: string, count = 1): Promise<string> {
  let mails: Mail[] = []
  await expect
    .poll(
      async () => {
        const answer = await request.get(`${MAILBOX}/mails?to=${encodeURIComponent(address)}`)
        mails = (await answer.json()) as Mail[]
        return mails.length
      },
      { timeout: 15_000 },
    )
    .toBe(count)
  return mails.at(-1)!.text
}

function linkIn(text: string, path: string): string {
  const link = new RegExp(`${path}#[A-Za-z0-9_-]{43}`).exec(text)?.[0]
  expect(link, `a link to ${path} in: ${text}`).toBeDefined()
  return link!
}

async function openSettings(page: Page) {
  await openUserMenu(page)
  await page.getByRole('menuitem', { name: 'Settings', exact: true }).click()
  await closeDrawer(page)
  await expect(page.getByTestId('email-form')).toBeVisible()
}

test('someone who forgot their password signs in with a new one, and is signed out elsewhere', async ({
  page,
  browser,
  request,
}, testInfo) => {
  const email = unique(testInfo, 'forgot')
  const person = await secondPerson(browser, page, 'Robin', email)
  const elsewhere = await browser.newContext({ storageState: SIGNED_OUT })
  const phone = await elsewhere.newPage()
  const watch = await watchPage(phone)

  await phone.goto('/login')
  await phone.getByRole('link', { name: 'Forgot your password?' }).click()
  // The page to come has a field with the same name.
  await expect(phone.getByRole('heading', { level: 1, name: 'Forgot your password' })).toBeVisible()
  await phone.getByLabel('Email').fill(email)
  await phone.getByRole('button', { name: 'Send the link' }).click()
  await expect(phone.getByTestId('forgot-asked')).toContainText(`If ${email} has an account here`)

  await phone.goto(linkIn(await mailTo(request, email), '/reset-password'))
  await expect(phone.getByTestId('reset-form')).toBeVisible()
  // Not in the address bar any more.
  await expect(phone).toHaveURL(/\/reset-password$/)
  await phone.getByLabel('New password').fill('short')
  await phone.getByRole('button', { name: 'Save the new password' }).click()
  await expect(phone.getByLabel('New password')).toBeFocused()
  await phone.getByLabel('New password').fill('a whole new passphrase')
  await phone.getByRole('button', { name: 'Save the new password' }).click()
  await expect(phone.getByTestId('reset-done')).toBeFocused()

  await phone.getByRole('link', { name: 'Sign in' }).click()
  await expectLoginPage(phone)
  await signInThroughTheForm(phone, 'a whole new passphrase', email)
  await expectHome(phone)
  await person.page.reload()
  await expectLoginPage(person.page)
  // And they hear that it was changed.
  await mailTo(request, email, 2)

  expect(watch.violations).toEqual([])
  expect(watch.errors).toEqual([])
  await elsewhere.close()
  await person.leave()
})

test('a new address takes effect with the link that went there, after signing in for it', async ({
  page,
  browser,
  request,
}, testInfo) => {
  const [before, after] = [unique(testInfo, 'before'), unique(testInfo, 'after')]
  const person = await secondPerson(browser, page, 'Kim', before)
  const kim = person.page
  const watch = await watchPage(kim)

  await openSettings(kim)
  const form = kim.getByTestId('email-form')
  await form.getByLabel('New address').fill(after)
  await form.getByLabel('Your password').fill('a long passphrase for the second')
  await form.getByRole('button', { name: 'Change address' }).click()
  await expect(kim.getByTestId('email-sent')).toContainText(`A link is on its way to ${after}.`)
  const link = linkIn(await mailTo(request, after), '/confirm-email')

  // Whoever is not signed in does that first, and comes back to the link.
  await signOut(kim)
  await expectLoginPage(kim)
  await kim.goto(link)
  await kim.getByRole('button', { name: 'Sign in' }).click()
  await expect(kim).toHaveURL(/\/login\?redirect=(\/|%2F)confirm-email$/)
  await kim.getByLabel('Email').fill(before)
  await kim.getByLabel('Password').fill('a long passphrase for the second')
  await kim.getByRole('button', { name: 'Sign in' }).click()
  await expect(kim.getByTestId('confirm-who')).toContainText(before)
  await kim.getByRole('button', { name: 'Use the new address' }).click()
  await expect(kim.getByTestId('confirm-done')).toContainText(`Your address is ${after} now.`)
  // The old mailbox hears of it, without the new address.
  expect(await mailTo(request, before)).not.toContain(after)

  await kim.getByRole('link', { name: 'Go to your notes' }).click()
  await expectHome(kim)
  await signOut(kim)
  await expectLoginPage(kim)
  await signInThroughTheForm(kim, 'a long passphrase for the second', after)
  await expectHome(kim)

  expect(watch.violations).toEqual([])
  expect(watch.errors).toEqual([])
  await person.leave()
})

test('reminders by mail are turned on for the account, and follow the language of the app', async ({
  page,
  browser,
}, testInfo) => {
  const person = await secondPerson(browser, page, 'Sam', unique(testInfo, 'reminded'))
  const sam = person.page
  const section = sam.getByTestId('mail-reminders')

  await openSettings(sam)
  await expect(section).toContainText('every mail server on the way can read that')
  await section.getByRole('switch', { name: 'Send my reminders by mail' }).check()
  await expect(sam.getByTestId('mail-reminders-how')).toContainText('English')

  const stored = sam.waitForResponse(
    (response) =>
      response.request().method() === 'PUT' && response.url().endsWith('/mail/reminders'),
  )
  await chooseLanguage(sam, 'Nederlands')
  expect((await stored).ok()).toBe(true)
  await sam.reload()
  await expect(sam.getByTestId('mail-reminders-how')).toContainText('Nederlands')
  await expect(section.getByRole('switch')).toBeChecked()

  await section.getByRole('switch').uncheck()
  await expect(sam.getByTestId('mail-reminders-how')).toHaveCount(0)
  await sam.reload()
  await expect(section.getByRole('switch')).not.toBeChecked()
  await person.leave()
})

test('the administrator tries out the mail, and has a link mailed to someone', async ({
  page,
  browser,
  request,
}, testInfo) => {
  const email = unique(testInfo, 'helped')
  const person = await secondPerson(browser, page, 'Bo', email)

  await page.goto('/admin/people')
  const mail = page.getByTestId('mail-test')
  await mail.getByRole('button', { name: 'Send a test mail' }).click()
  await expect(mail.getByRole('status')).toContainText(`arrives at ${ADMIN.email}`)

  const row = page.getByTestId('person').filter({ hasText: email })
  await row.getByRole('button', { name: 'Mail a link for a new password: Bo' }).click()
  await expect(page.getByTestId('people-done')).toContainText(email)
  linkIn(await mailTo(request, email), '/reset-password')
  await person.leave()
})
