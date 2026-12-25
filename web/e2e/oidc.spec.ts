import type { Page, TestInfo } from '@playwright/test'
import { SIGNED_OUT } from './credentials'
import { expect, test, watchPage } from './fixtures'
import {
  closeDrawer,
  expectHome,
  expectLoginPage,
  inviteThroughApi,
  keyOf,
  openUserMenu,
  recordAddresses,
  removeFromShared,
  secondPerson,
  sharedWorkspaceId,
  signOut,
} from './helpers'

/**
 * Signing in through an identity provider (run 2.8), against a small one that runs next to the server (`oidcProvider.ts`).
 * Whoever types the same name there is the same person, so every test uses names of its own.
 */

const unique = (testInfo: TestInfo, name: string) =>
  `${name}-${testInfo.project.name}-${Date.now().toString(36)}-${Math.random().toString(36).slice(2, 6)}`

// A server that was started without the provider (E2E_BASE_URL, such as the container) has no button to test.
test.beforeEach(async ({ request }) => {
  const state = (await (await request.get('/api/auth/state')).json()) as { oidc: unknown }
  test.skip(!state.oidc, 'this server has no identity provider')
})

const providerButton = (page: Page) => page.getByRole('button', { name: 'Continue with Test ID' })

/** On the provider's own page: who the person says they are. */
async function continueAs(page: Page, who: string) {
  await expect(page.getByRole('heading', { name: 'Test ID' })).toBeVisible()
  await page.getByLabel('Who are you?').fill(who)
  await page.getByRole('button', { name: 'Continue to Inkpact' }).click()
}

async function openSettings(page: Page) {
  await openUserMenu(page)
  await page.getByRole('menuitem', { name: 'Settings', exact: true }).click()
  await closeDrawer(page)
  await expect(page.getByTestId('sign-in-methods')).toBeVisible()
}

test('someone links their account, signs out, signs in with the button and removes the link', async ({
  page,
  browser,
}, testInfo) => {
  const who = unique(testInfo, 'bea')
  const person = await secondPerson(browser, page, 'Bea', `${who}@example.com`)
  const watch = await watchPage(person.page)
  const bea = person.page
  const section = bea.getByTestId('sign-in-methods')

  await openSettings(bea)
  await section.getByRole('button', { name: 'Link with Test ID' }).click()
  await section.getByLabel('Your Inkpact password').fill('a long passphrase for the second')
  await section.getByRole('button', { name: 'Link with Test ID' }).click()
  await continueAs(bea, who)
  await expect(section.getByTestId('link-done')).toHaveText(
    'Your account is linked now. From now on you can sign in with Test ID.',
  )
  await expect(bea).toHaveURL(/\/settings$/)

  await signOut(bea)
  await expectLoginPage(bea)
  await providerButton(bea).click()
  await continueAs(bea, who)
  await expectHome(bea)

  await openSettings(bea)
  await section.getByRole('button', { name: 'Remove the link' }).click()
  await section.getByLabel('Your Inkpact password').fill('a long passphrase for the second')
  await section.getByRole('button', { name: 'Remove the link' }).click()
  await expect(section.getByTestId('link-done')).toContainText('The link is removed.')
  await signOut(bea)
  await providerButton(bea).click()
  await continueAs(bea, who)
  await expect(bea.getByRole('alert')).toContainText('No Inkpact account belongs to this login.')

  expect(watch).toEqual({ violations: [], errors: [] })
  await person.leave()
})

test('someone new takes an invite with the button and is in the shared workspace', async ({
  page,
  browser,
}, testInfo) => {
  const who = unique(testInfo, 'cas')
  const email = `${who}@example.com`
  const link = await inviteThroughApi(page, await sharedWorkspaceId(page.request), email, 'viewer')
  const context = await browser.newContext({ storageState: SIGNED_OUT })
  const cas = await context.newPage()
  const watch = await watchPage(cas)
  const seen = recordAddresses(cas)

  await cas.goto(link)
  await cas.getByLabel('Your name').fill('Cas')
  await providerButton(cas).click()
  // Changed their mind: the invite is still there to take.
  await cas.getByRole('button', { name: 'Refuse' }).click()
  await expect(cas.getByTestId('invite-error')).toContainText('Signing in was cancelled')
  await cas.getByLabel('Your name').fill('Cas')
  await providerButton(cas).click()
  await continueAs(cas, who)

  await expectHome(cas)
  await openUserMenu(cas)
  await cas.keyboard.press('Escape')
  await expect(cas.getByTestId('workspace-name')).toHaveText('E2E workspace')
  await closeDrawer(cas)
  // No password, so the link cannot go and there is none to change.
  await openSettings(cas)
  await expect(cas.getByTestId('sign-in-methods')).toContainText(
    'It is the only way into your account',
  )
  await expect(cas.getByTestId('password-form')).toHaveCount(0)

  // Again, now that Cas has an account: signing in first leaves the app as well, and the invite waits in the tab.
  await removeFromShared(page, email)
  const again = await inviteThroughApi(page, await sharedWorkspaceId(page.request), email, 'viewer')
  await signOut(cas)
  await expectLoginPage(cas)
  await cas.goto(again)
  await cas.getByRole('button', { name: 'Sign in to accept' }).click()
  await expectLoginPage(cas)
  await providerButton(cas).click()
  await continueAs(cas, who)
  await cas.getByRole('button', { name: /^Join / }).click()
  await expectHome(cas)

  // The key was in no address, also not in those that the provider and proxies log (run 2.10a).
  expect(seen.some((at) => at.includes('/api/auth/oidc/callback'))).toBe(true)
  const keys = [keyOf(link), keyOf(again)]
  expect(seen.filter((at) => keys.some((key) => at.includes(key)))).toEqual([])
  expect(watch).toEqual({ violations: [], errors: [] })
  await removeFromShared(page, email)
  await context.close()
})

test.describe('signed out', () => {
  test.use({ storageState: SIGNED_OUT })

  test('the button leads back to the page someone was going to, and says why when it did not work', async ({
    page,
  }, testInfo) => {
    await page.goto('/trash')
    await expectLoginPage(page)

    await providerButton(page).click()
    await page.getByRole('button', { name: 'Refuse' }).click()
    await expect(page.getByRole('alert')).toContainText('Signing in was cancelled')
    await expect(page).toHaveURL(/\/login\?redirect=\/trash$/)

    await providerButton(page).click()
    await continueAs(page, unique(testInfo, 'nobody'))
    await expect(page.getByRole('alert')).toContainText('No Inkpact account belongs to this login.')
    await expect(page).toHaveURL(/\/login\?redirect=\/trash$/)
  })
})
