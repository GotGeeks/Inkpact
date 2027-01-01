import { describe, expect, it } from 'vitest'
import { NOTEBOOKS, WELCOME, noteIcons, sampleJex } from './sample'
import { fillDemo } from './seed'

const DEMO = {
  ready: false,
  password: 'only for the demo',
  accounts: [
    { name: 'Noor Visser', email: 'noor@example.com' },
    { name: 'Sam de Wit', email: 'sam@example.com' },
  ],
}

interface Call {
  method: string
  path: string
  cookie: string
  token: string | null
  body: unknown
}

/** A server that answers as Inkpact does, as far as the filling asks. `answers` come before its own. */
function fakeServer(answers: Record<string, () => Response> = {}) {
  const calls: Call[] = []
  const titles = [WELCOME, ...NOTEBOOKS].flatMap((notebook) => notebook.notes.map((n) => n.title))
  const json = (body: unknown, headers: HeadersInit = {}) =>
    new Response(JSON.stringify(body), { headers })
  const own: Record<string, () => Response> = {
    'GET /api/health/ready': () => json({}),
    'GET /api/auth/state': () =>
      json({ csrfToken: 'token', demo: DEMO }, { 'Set-Cookie': 'inkpact-csrf=c; path=/' }),
    'POST /api/auth/setup': () =>
      new Response(null, { status: 204, headers: { 'Set-Cookie': 'inkpact=noor; path=/' } }),
    'GET /api/workspaces': () => json([{ id: 'w' }]),
    'POST /api/workspaces/w/invites': () => json({ link: 'http://app/invite#the-key' }),
    'POST /api/invites/sign-up': () =>
      json({ workspaceId: 'w' }, { 'Set-Cookie': 'inkpact=sam; path=/' }),
    'POST /api/workspaces/w/imports/joplin': () => json({ id: 'i' }),
    'GET /api/imports/i': () => json({ state: 'completed', errorCode: null }),
    'GET /api/workspaces/w/pages': () =>
      json({ pages: titles.map((title) => ({ id: encodeURIComponent(title), title })) }),
  }
  const request = (async (input: string, init: RequestInit = {}) => {
    const path = new URL(input).pathname
    const method = init.method ?? 'GET'
    const headers = new Headers(init.headers)
    calls.push({
      method,
      path,
      cookie: headers.get('Cookie') ?? '',
      token: headers.get('X-CSRF-Token'),
      body: typeof init.body === 'string' ? JSON.parse(init.body) : init.body,
    })
    const answer = answers[`${method} ${path}`] ?? own[`${method} ${path}`]
    return answer?.() ?? new Response(null, { status: 204 })
  }) as typeof fetch
  const changes = () => calls.filter((call) => call.method !== 'GET')
  return { request, calls, changes }
}

const fill = (server: ReturnType<typeof fakeServer>, attempts = 5) =>
  fillDemo({
    server: 'http://app:8080',
    setupCode: 'DEMO',
    request: server.request,
    log: () => undefined,
    waitMs: 0,
    attempts,
  })

describe('filling the demo', () => {
  it('makes both people with what the server says, and then puts the notes in', async () => {
    const server = fakeServer()

    expect(await fill(server)).toBe(true)

    const [setup, invite, signUp, notes] = server.changes()
    expect(setup).toMatchObject({
      path: '/api/auth/setup',
      body: {
        setupCode: 'DEMO',
        email: 'noor@example.com',
        displayName: 'Noor Visser',
        password: DEMO.password,
      },
    })
    expect(invite!.body).toEqual({ email: 'sam@example.com', role: 'editor' })
    expect(signUp).toMatchObject({
      path: '/api/invites/sign-up',
      body: { token: 'the-key', displayName: 'Sam de Wit', password: DEMO.password },
    })
    expect(notes!.path).toBe('/api/workspaces/w/imports/joplin')
    expect((notes!.body as Uint8Array).length).toBeGreaterThan(40_000)
    expect(server.changes().every((call) => call.token === 'token')).toBe(true)
  })

  it('does the rest as each of them', async () => {
    const server = fakeServer()
    await fill(server)

    const by = (person: string, end: string) =>
      server
        .changes()
        .filter((call) => call.cookie.includes(`inkpact=${person}`) && call.path.endsWith(end))
        .map((call) => decodeURIComponent(call.path.split('/')[3]!))
    expect(by('noor', '/icon')).toHaveLength(noteIcons([WELCOME, ...NOTEBOOKS]).length)
    for (const person of ['noor', 'sam']) {
      expect(by(person, '/favorite')).toEqual(['What to try'])
      expect(by(person, '/visit').at(-1)).toBe('What to try')
    }
  })

  it('waits for a server that is still starting, and not for ever', async () => {
    let asked = 0
    const starting = fakeServer({
      'GET /api/health/ready': () => {
        asked++
        if (asked === 1) throw new TypeError('fetch failed')
        return new Response(null, { status: asked < 4 ? 503 : 200 })
      },
    })
    expect(await fill(starting)).toBe(true)
    expect(asked).toBe(4)

    const gone = fakeServer({
      'GET /api/health/ready': () => new Response(null, { status: 503 }),
    })
    await expect(fill(gone)).rejects.toThrow('Waited too long for the server.')
  })

  it('leaves a server alone that is no demo, or that is filled', async () => {
    const real = fakeServer({
      'GET /api/auth/state': () => new Response(JSON.stringify({ csrfToken: 't', demo: null })),
    })
    await expect(fill(real)).rejects.toThrow('This server is not a demo')
    expect(real.changes()).toEqual([])

    const filled = fakeServer({
      'GET /api/auth/state': () =>
        new Response(JSON.stringify({ csrfToken: 't', demo: { ...DEMO, ready: true } })),
    })
    expect(await fill(filled)).toBe(false)
    expect(filled.changes()).toEqual([])
  })

  it('says what went wrong', async () => {
    const failed = fakeServer({
      'GET /api/imports/i': () =>
        new Response(JSON.stringify({ state: 'failed', errorCode: 'import_invalid' })),
    })
    await expect(fill(failed)).rejects.toThrow('The notes did not go in: import_invalid.')

    const refused = fakeServer({
      'POST /api/auth/setup': () => new Response('{"code":"setup_code_invalid"}', { status: 400 }),
    })
    await expect(fill(refused)).rejects.toThrow(
      'POST /api/auth/setup answered 400: {"code":"setup_code_invalid"}',
    )
  })
})

describe('the sample notes', () => {
  const notebooks = [WELCOME, ...NOTEBOOKS]
  const notes = notebooks.flatMap((notebook) => notebook.notes)

  it('have a title of their own each, and link only to notes that are there', () => {
    const titles = notes.map((note) => note.title)
    expect(new Set(titles).size).toBe(titles.length)
    const linked = notes.flatMap((note) =>
      [...note.body.matchAll(/\(note:([^)]+)\)/g)].map((match) => match[1]!),
    )
    expect(linked.length).toBeGreaterThan(3)
    expect(linked.filter((title) => !titles.includes(title))).toEqual([])
  })

  it('carry the photo and the manual along', () => {
    const file = sampleJex(notebooks)
    expect(file.length % 512).toBe(0)
    expect(file.includes('fjord.png')).toBe(true)
    expect(file.includes(Buffer.from([0x89, 0x50, 0x4e, 0x47]))).toBe(true)
    expect(sampleJex().includes(WELCOME.notes[0]!.title)).toBe(false)
  })
})
