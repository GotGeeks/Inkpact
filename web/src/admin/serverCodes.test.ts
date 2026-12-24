import { mount } from '@vue/test-utils'
import { describe, expect, it } from 'vitest'
import { defineComponent } from 'vue'
import { createAppI18n, locales, type Locale } from '../i18n'
import { constantsOf, jos, robin, robins, work } from './testing'
import type { AuditLine } from './types'
import { useBackupReason } from './useBackupReason'
import { auditKinds, useEventText } from './useEventText'
import { useMailReason } from './useMailReason'

function using<T>(composable: () => T, locale: Locale): T {
  let result: T | undefined
  mount(
    defineComponent({
      setup() {
        result = composable()
        return () => null
      },
    }),
    { global: { plugins: [createAppI18n(locale)] } },
  )
  return result!
}

const line = (over: Partial<AuditLine>): AuditLine => ({
  id: 1,
  at: '2026-12-01T10:00:00Z',
  type: 'login_succeeded',
  person: robin,
  email: null,
  ip: null,
  userAgent: null,
  workspace: null,
  page: null,
  ...over,
})

const types = constantsOf('Inkpact.Data/Entities/AuditEvent.cs', 'AuditEventTypes')

describe('the sentences of the security log', () => {
  it('knows the server’s types', () => {
    expect(types.length).toBeGreaterThanOrEqual(38)
    expect(types).toContain('login_blocked')
  })

  describe.each([...locales])('in %s', (locale) => {
    it.each(types)('has one for %s', (type) => {
      const text = using(
        useEventText,
        locale,
      )(
        line({
          type,
          email: 'kim@example.com',
          workspace: work,
          page: { id: 'p', title: 'Budget' },
        }),
      )
      expect(text).not.toBe(type)
      expect(text).toContain(' ')
      // Neither a key that is missing nor a value that was not given.
      expect(text).not.toMatch(/admin\.log|[{}]/)
    })

    it('gives every type a sentence of its own', () => {
      const eventText = using(useEventText, locale)
      expect(new Set(types.map((type) => eventText(line({ type })))).size).toBe(types.length)
    })
  })

  it.each<[Partial<AuditLine>, string]>([
    [{ type: 'login_failed' }, 'A login failed for Robin'],
    [
      { type: 'login_failed', person: null, email: 'who@example.com' },
      'A login failed for who@example.com',
    ],
    [{ type: 'login_locked', person: null }, 'A login was refused for an unknown address, after'],
    [{ type: 'logout', person: null }, 'Someone signed out'],
    [{ type: 'password_reset', person: null }, 'The password of someone was reset'],
    [
      {
        type: 'share_created',
        person: jos,
        email: 'robin@example.com',
        workspace: work,
        page: { id: 'p', title: 'Budget' },
      },
      'Jos shared “Budget” in Work with robin@example.com',
    ],
    [
      { type: 'link_opened', person: null, workspace: robins, page: { id: 'p', title: null } },
      'A share link to a page in a workspace of Robin was opened',
    ],
    [
      { type: 'link_opened', person: null, workspace: work, page: { id: 'p', title: '' } },
      'A share link to “Untitled” in Work was opened',
    ],
    [
      { type: 'link_revoked', workspace: robins },
      'Robin revoked a share link to a page that is gone',
    ],
    [{ type: 'member_left' }, 'Robin left a workspace that is gone'],
    [{ type: 'member_left', workspace: work }, 'Robin left Work'],
  ])('says %o as "%s"', (event, expected) => {
    expect(using(useEventText, 'en')(line(event))).toContain(expected)
  })

  it('shows the code of a type it does not know', () => {
    expect(using(useEventText, 'en')(line({ type: 'something_new' }))).toBe('something_new')
  })

  it('filters by the kinds the server has', () => {
    const kinds = constantsOf('Inkpact.Api/Admin/AuditKinds.cs', 'AuditKinds')
    expect([...auditKinds]).toEqual(kinds)
  })
})

describe('why a backup was not made', () => {
  const reasons = constantsOf('Inkpact.Api/Backup/DatabaseBackups.cs', 'BackupFailureReasons')

  it.each([...locales])('has a sentence of its own for each reason, in %s', (locale) => {
    const reasonText = using(useBackupReason, locale)
    expect(reasons).toHaveLength(4)
    expect(new Set(reasons.map((reason) => reasonText(reason))).size).toBe(4)
  })
})

describe('why a mail did not go out', () => {
  const reasons = constantsOf('Inkpact.Api/Mail/MailSender.cs', 'MailFailureReasons')

  it.each([...locales])('has a sentence of its own for each reason, in %s', (locale) => {
    const reasonText = using(useMailReason, locale)
    expect(reasons).toHaveLength(9)
    expect(new Set(reasons.map((reason) => reasonText(reason))).size).toBe(9)
  })
})
