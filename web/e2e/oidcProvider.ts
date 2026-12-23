import { createHash, generateKeyPairSync, randomUUID, sign } from 'node:crypto'
import { createServer, type IncomingMessage, type ServerResponse } from 'node:http'
import { pathToFileURL } from 'node:url'

/**
 * A small identity provider for the end-to-end tests (run 2.8), with nothing but Node: OpenID Connect's code flow with PKCE,
 * and a page that asks who you are. Whoever types the same name is the same person. Started next to the server by
 * playwright.config.ts: `node e2e/oidcProvider.ts <port>`. Not for anything else: it lets everyone in.
 */
export const OIDC_CLIENT = {
  id: 'inkpact-e2e',
  secret: 'the client secret of the end-to-end tests',
  name: 'Test ID',
} as const

interface Flow {
  subject: string
  nonce: string
  challenge: string
  redirectUri: string
}

const base64url = (value: string | Buffer) => Buffer.from(value).toString('base64url')
const escape = (value: string) =>
  value.replace(/[&<>"']/g, (character) => `&#${character.charCodeAt(0)};`)

export function startProvider(port: number) {
  const issuer = `http://127.0.0.1:${port}/`
  const { privateKey, publicKey } = generateKeyPairSync('rsa', { modulusLength: 2048 })
  const flows = new Map<string, Flow>()

  function idToken(flow: Flow): string {
    const now = Math.floor(Date.now() / 1000)
    const head = base64url(JSON.stringify({ alg: 'RS256', typ: 'JWT', kid: 'e2e' }))
    const body = base64url(
      JSON.stringify({
        iss: issuer,
        aud: OIDC_CLIENT.id,
        sub: flow.subject,
        nonce: flow.nonce,
        iat: now,
        exp: now + 300,
      }),
    )
    return `${head}.${body}.${sign('RSA-SHA256', Buffer.from(`${head}.${body}`), privateKey).toString('base64url')}`
  }

  const json = (response: ServerResponse, status: number, body: unknown) =>
    response.writeHead(status, { 'Content-Type': 'application/json' }).end(JSON.stringify(body))

  /** The page of the provider: who are you, and may Inkpact know. What was asked goes along in hidden fields. */
  function askWho(response: ServerResponse, asked: URLSearchParams) {
    const hidden = [...asked].map(
      ([name, value]) => `<input type="hidden" name="${escape(name)}" value="${escape(value)}">`,
    )
    response.writeHead(200, { 'Content-Type': 'text/html; charset=utf-8' }).end(
      `<!doctype html><html lang="en"><title>Test ID</title><meta name="viewport" content="width=device-width">
      <h1>Test ID</h1><form action="/answer">${hidden.join('')}
      <p><label>Who are you? <input name="who"></label></p>
      <button name="say" value="yes">Continue to Inkpact</button> <button name="say" value="no">Refuse</button></form>`,
    )
  }

  function answer(response: ServerResponse, asked: URLSearchParams) {
    const back = new URL(asked.get('redirect_uri') ?? '')
    if (asked.get('say') === 'yes') {
      const code = randomUUID()
      flows.set(code, {
        subject: asked.get('who') ?? '',
        nonce: asked.get('nonce') ?? '',
        challenge: asked.get('code_challenge') ?? '',
        redirectUri: back.href,
      })
      back.searchParams.set('code', code)
    } else {
      back.searchParams.set('error', 'access_denied')
    }
    back.searchParams.set('state', asked.get('state') ?? '')
    response.writeHead(302, { Location: back.href }).end()
  }

  async function token(request: IncomingMessage, response: ServerResponse) {
    let text = ''
    for await (const chunk of request) text += String(chunk)
    const form = new URLSearchParams(text)
    const code = form.get('code') ?? ''
    const flow = flows.get(code)
    flows.delete(code)
    const challenge = createHash('sha256')
      .update(form.get('code_verifier') ?? '')
      .digest('base64url')
    if (
      form.get('client_id') !== OIDC_CLIENT.id ||
      form.get('client_secret') !== OIDC_CLIENT.secret ||
      !flow ||
      flow.challenge !== challenge ||
      flow.redirectUri !== form.get('redirect_uri')
    ) {
      return json(response, 400, { error: 'invalid_grant' })
    }
    return json(response, 200, {
      access_token: randomUUID(),
      token_type: 'Bearer',
      expires_in: 300,
      id_token: idToken(flow),
    })
  }

  const server = createServer((request, response) => {
    const url = new URL(request.url ?? '/', issuer)
    switch (url.pathname) {
      case '/.well-known/openid-configuration':
        return json(response, 200, {
          issuer,
          authorization_endpoint: `${issuer}authorize`,
          token_endpoint: `${issuer}token`,
          jwks_uri: `${issuer}keys`,
          response_types_supported: ['code'],
          subject_types_supported: ['public'],
          id_token_signing_alg_values_supported: ['RS256'],
        })
      case '/keys':
        return json(response, 200, {
          keys: [{ ...publicKey.export({ format: 'jwk' }), kid: 'e2e', use: 'sig', alg: 'RS256' }],
        })
      case '/authorize':
        return askWho(response, url.searchParams)
      case '/answer':
        return answer(response, url.searchParams)
      case '/token':
        return void token(request, response)
      default:
        return json(response, 404, { error: 'not_found' })
    }
  })
  return server.listen(port, '127.0.0.1')
}

if (process.argv[1] && import.meta.url === pathToFileURL(process.argv[1]).href) {
  startProvider(Number(process.argv[2] ?? 5091))
}
