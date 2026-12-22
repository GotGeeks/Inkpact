import { createServer, request, type IncomingMessage } from 'node:http'
import { connect, type AddressInfo, type Socket } from 'node:net'

/**
 * A reverse proxy in front of the server, as self-hosters have one, that can be told its server is gone: it then answers
 * 502 itself and ends the open sockets. A real one, not Playwright's `route`: in WebKit that does not see the requests of
 * a page with a service worker.
 */
export async function startProxy(target: string) {
  const { hostname, port } = new URL(target)
  const upstream = { host: hostname, port: Number(port || 80) }
  /** The browser's connections, all of them: `stop` waits for the last one to close. */
  const clients = new Set<Socket>()
  const webSockets = new Set<Socket>()
  let down = false

  const server = createServer((incoming, answer) => {
    const unavailable = () => {
      if (!answer.headersSent) answer.writeHead(502, { 'Content-Type': 'text/html' })
      answer.end('<h1>Bad Gateway</h1>')
    }
    if (down) {
      unavailable()
      return
    }
    const { method, url: path, headers } = incoming
    const forwarded = request({ ...upstream, method, path, headers }, (response) => {
      answer.writeHead(response.statusCode ?? 502, response.headers)
      response.pipe(answer)
    })
    forwarded.on('error', unavailable)
    incoming.pipe(forwarded)
  })

  server.on('connection', (client: Socket) => {
    clients.add(client)
    client.on('close', () => clients.delete(client))
  })

  server.on('upgrade', (incoming: IncomingMessage, client: Socket, head: Buffer) => {
    if (down) {
      client.end('HTTP/1.1 502 Bad Gateway\r\nConnection: close\r\n\r\n')
      return
    }
    const forwarded = connect(upstream, () => {
      const lines = [`${incoming.method} ${incoming.url} HTTP/1.1`]
      for (let i = 0; i < incoming.rawHeaders.length; i += 2)
        lines.push(`${incoming.rawHeaders[i]}: ${incoming.rawHeaders[i + 1]}`)
      forwarded.write(`${lines.join('\r\n')}\r\n\r\n`)
      forwarded.write(head)
      forwarded.pipe(client)
      client.pipe(forwarded)
    })
    for (const [socket, peer] of [
      [client, forwarded],
      [forwarded, client],
    ] as const) {
      webSockets.add(socket)
      socket.on('error', () => undefined)
      socket.on('close', () => {
        webSockets.delete(socket)
        peer.destroy()
      })
    }
  })

  await new Promise<void>((resolve) => server.listen(0, '127.0.0.1', resolve))
  return {
    url: `http://127.0.0.1:${(server.address() as AddressInfo).port}`,
    /** The server goes away or comes back; the proxy keeps answering. */
    setDown(value: boolean) {
      down = value
      if (down) for (const socket of webSockets) socket.destroy()
    },
    async stop() {
      const closed = new Promise((resolve) => server.close(resolve))
      for (const socket of [...clients, ...webSockets]) socket.destroy()
      await closed
    },
  }
}
