/**
 * Fills the empty server of a demo with the sample notes (docs/guides/demo.md). It does what a person would: makes the first
 * account, imports the notes, invites a second person. So nothing in the server makes accounts with a password everyone knows.
 *
 * deploy/docker-compose.demo.yml runs it in the app's image, with the Node that is there for the sidecar: only what Node has,
 * and TypeScript that it can strip. By hand, against `dotnet run --launch-profile demo`: `pnpm demo:fill`.
 */
import { Buffer } from 'node:buffer'
import { NOTEBOOKS, WELCOME, WELCOME_PAGE, noteIcons, sampleJex } from './sample.ts'

export interface DemoOptions {
  /** The address of the server. */
  server: string
  setupCode: string
  request?: typeof fetch
  log?: (line: string) => void
  /** How long to wait between two questions, and how often to ask. */
  waitMs?: number
  attempts?: number
}

interface State {
  csrfToken: string
  demo?: {
    ready: boolean
    password: string
    accounts: { name: string; email: string }[]
  } | null
}

/** Fills the demo. False when it was filled already. */
export async function fillDemo(options: DemoOptions): Promise<boolean> {
  const { server, setupCode, request = fetch, log = console.log } = options
  const { waitMs = 1000, attempts = 180 } = options
  const visitor = () => new Visitor(server, request)

  /** Asks again until there is an answer. */
  async function until<T>(what: string, ask: () => Promise<T | null>): Promise<T> {
    for (let attempt = 0; attempt < attempts; attempt++) {
      const answer = await ask()
      if (answer !== null) return answer
      await new Promise((resolve) => setTimeout(resolve, waitMs))
    }
    throw new Error(`Waited too long for ${what}.`)
  }

  const owner = visitor()
  await until('the server', async () => ((await owner.reaches('/api/health/ready')) ? true : null))
  const { demo } = await owner.state()
  if (!demo)
    throw new Error('This server is not a demo: Demo__Enabled is not set. Nothing was changed.')
  if (demo.ready) {
    log('The demo is filled already.')
    return false
  }

  const [first, second] = demo.accounts
  if (!first || !second) throw new Error('The server names no accounts for the demo.')
  await owner.send('POST', '/api/auth/setup', {
    setupCode,
    email: first.email,
    displayName: first.name,
    password: demo.password,
    workspaceName: 'Home',
  })
  const [workspace] = await owner.get<{ id: string }[]>('/api/workspaces')
  const inWorkspace = `/api/workspaces/${workspace!.id}`

  // Before the notes: the server calls the demo ready once those are there.
  const { link } = await owner.send<{ link: string }>('POST', `${inWorkspace}/invites`, {
    email: second.email,
    role: 'editor',
  })
  const editor = visitor()
  await editor.send('POST', '/api/invites/sign-up', {
    token: new URL(link).hash.slice(1),
    displayName: second.name,
    password: demo.password,
    workspaceName: `${second.name.split(' ')[0]}'s notes`,
  })

  log('Putting the notes in…')
  const notebooks = [WELCOME, ...NOTEBOOKS]
  const copies = encodeURIComponent('{title} (Joplin)')
  const started = await owner.send<{ id: string }>(
    'POST',
    `${inWorkspace}/imports/joplin?name=demo.jex&copyTitle=${copies}`,
    sampleJex(notebooks),
  )
  const ended = await until('the notes', async () => {
    const run = await owner.get<{ state: string; errorCode: string | null }>(
      `/api/imports/${started.id}`,
    )
    return run.state === 'completed' || run.state === 'failed' ? run : null
  })
  if (ended.state === 'failed') throw new Error(`The notes did not go in: ${ended.errorCode}.`)

  const { pages } = await owner.get<{ pages: { id: string; title: string }[] }>(
    `${inWorkspace}/pages`,
  )
  const idOf = (title: string) => {
    const page = pages.find((item) => item.title === title)
    if (!page) throw new Error(`There is no page “${title}”.`)
    return page.id
  }
  for (const note of noteIcons(notebooks))
    await owner.send('PATCH', `/api/pages/${idOf(note.title)}/icon`, { icon: note.icon })
  await owner.send('POST', `/api/pages/${idOf('Paint colours')}/trash`, {})
  for (const person of [owner, editor]) {
    await person.send('PUT', `/api/pages/${idOf(WELCOME_PAGE)}/favorite`, {})
    // The last one opened is the first in the list of recent pages.
    for (const title of ['Kitchen', 'Norway by train', WELCOME_PAGE])
      await person.send('POST', `/api/pages/${idOf(title)}/visit`, {})
  }
  log('The demo is ready.')
  return true
}

/** One browser: it keeps its cookies, and sends the token that a change needs. */
class Visitor {
  private readonly cookies = new Map<string, string>()
  private readonly server: string
  private readonly request: typeof fetch

  constructor(server: string, request: typeof fetch) {
    this.server = server
    this.request = request
  }

  /** Whether the server answers and says yes. */
  async reaches(path: string): Promise<boolean> {
    try {
      return (await this.request(this.server + path)).ok
    } catch {
      return false
    }
  }

  state = () => this.get<State>('/api/auth/state')

  get = <T>(path: string) => this.ask<T>('GET', path)

  async send<T>(method: string, path: string, body: object): Promise<T> {
    const { csrfToken } = await this.state()
    return this.ask<T>(method, path, body, csrfToken)
  }

  private async ask<T>(method: string, path: string, body?: object, token?: string): Promise<T> {
    const file = Buffer.isBuffer(body)
    const response = await this.request(this.server + path, {
      method,
      headers: {
        Cookie: [...this.cookies].map(([name, value]) => `${name}=${value}`).join('; '),
        ...(token ? { 'X-CSRF-Token': token } : {}),
        ...(body ? { 'Content-Type': file ? 'application/octet-stream' : 'application/json' } : {}),
      },
      body: file ? new Uint8Array(body) : body && JSON.stringify(body),
    })
    for (const cookie of response.headers.getSetCookie()) {
      const [pair = ''] = cookie.split(';')
      const at = pair.indexOf('=')
      this.cookies.set(pair.slice(0, at), pair.slice(at + 1))
    }
    const text = await response.text()
    if (!response.ok) throw new Error(`${method} ${path} answered ${response.status}: ${text}`)
    return (text ? JSON.parse(text) : null) as T
  }
}

if (import.meta.main) {
  const server = process.env.INKPACT_URL ?? 'http://localhost:5036'
  try {
    await fillDemo({ server, setupCode: process.env.AUTH_SETUP_CODE ?? 'DEMO' })
  } catch (error) {
    console.error(error instanceof Error ? error.message : error)
    process.exit(1)
  }
}
