import { mkdirSync } from 'node:fs'
import { dirname } from 'node:path'
import { ADMIN, AUTH_STATE_FILE, SIGNED_OUT, SOLO, SOLO_STATE_FILE } from './credentials'
import { expect, test } from './fixtures'
import { csrf, expectHome, inviteThroughApi, sharedWorkspaceId } from './helpers'

/**
 * The first run of a fresh installation, which is also how every other project gets its signed-in account.
 * It runs once, before the others, against an empty database.
 */
test('the first visit asks for the administrator account, and creating it signs in', async ({
  page,
  browser,
}) => {
  await page.goto('/')

  // A fresh install sends everything to the setup page, in the browser's language.
  await expect(page).toHaveURL(/\/setup$/)
  await expect(page.getByRole('heading', { level: 1, name: 'Welcome to Inkpact' })).toBeVisible()

  // The language can be switched before there is an account, and the choice is kept.
  await page.getByRole('button', { name: 'Nederlands' }).click()
  await expect(page.getByRole('heading', { level: 1, name: 'Welkom bij Inkpact' })).toBeVisible()
  await page.getByRole('button', { name: 'English' }).click()
  await expect(page.getByRole('heading', { level: 1, name: 'Welcome to Inkpact' })).toBeVisible()

  const code = page.getByLabel('Setup code')
  const name = page.getByLabel('Your name')
  const email = page.getByLabel('Email')
  const password = page.getByLabel('Password')
  const workspace = page.getByLabel('Name of your first workspace')
  const submit = page.getByRole('button', { name: 'Create account' })

  await name.fill(ADMIN.displayName)
  await email.fill(ADMIN.email)
  await workspace.fill(ADMIN.workspaceName)

  // A wrong setup code is refused and shown under its own field.
  await code.fill('NOTTHECODE')
  await password.fill(ADMIN.password)
  await submit.click()
  await expect(page.getByText('That setup code is not right')).toBeVisible()
  await expect(code).toHaveAttribute('aria-invalid', 'true')
  await expect(password).toHaveValue('')

  // A short password is refused, under its field, and nothing was created.
  await code.fill(ADMIN.setupCode)
  await password.fill('too short')
  await submit.click()
  await expect(page.getByText('The password needs at least 12 characters.')).toBeVisible()
  await expect(page).toHaveURL(/\/setup$/)

  // The right details create the account and sign in.
  await password.fill(ADMIN.password)
  await submit.click()
  await expectHome(page)
  await expect(page).not.toHaveURL(/\/setup$/)

  mkdirSync(dirname(AUTH_STATE_FILE), { recursive: true })
  await page.context().storageState({ path: AUTH_STATE_FILE })

  // The second account comes in through an invite, the only way in, and leaves that workspace again, so that its members
  // are what the other specs expect.
  const shared = await sharedWorkspaceId(page.request)
  const invite = await inviteThroughApi(page, shared, SOLO.email, 'viewer')
  const context = await browser.newContext({ storageState: SIGNED_OUT })
  const solo = await context.newPage()
  await solo.goto(invite)
  await solo.getByLabel('Your name').fill(SOLO.displayName)
  await solo.getByLabel('Password').fill(SOLO.password)
  await solo.getByRole('button', { name: 'Create account and join' }).click()
  await expectHome(solo)
  await context.storageState({ path: SOLO_STATE_FILE })
  await context.close()

  const listed = await page.request.get(`/api/workspaces/${shared}/members`)
  const members = (await listed.json()) as { userId: string; email: string }[]
  const { userId } = members.find((member) => member.email === SOLO.email)!
  const left = await page.request.delete(`/api/workspaces/${shared}/members/${userId}`, {
    headers: await csrf(page),
    data: {},
  })
  expect(left.ok()).toBe(true)
})
