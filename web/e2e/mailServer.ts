import { createServer } from 'node:http'
import { createServer as createSocketServer, type Socket } from 'node:net'
import { pathToFileURL } from 'node:url'

/**
 * A small mail server for the end-to-end tests (run 2.10), with nothing but Node: it takes every mail, sends none on, and shows over
 * HTTP what came for an address (`GET /mails?to=…`). Started next to the server by playwright.config.ts:
 * `node e2e/mailServer.ts <port for mail> <port for HTTP>`.
 */
export interface Mail {
  to: string
  text: string
}

/** The text of a mail as it was sent: one part, in one of the encodings mail knows. */
function textOf(raw: string): string {
  const end = raw.indexOf('\r\n\r\n')
  const encoding = /^content-transfer-encoding:\s*(\S+)/im.exec(raw.slice(0, end))?.[1]
  const body = raw.slice(end + 4)
  switch (encoding?.toLowerCase()) {
    case 'base64':
      return Buffer.from(body, 'base64').toString('utf8')
    case 'quoted-printable':
      return Buffer.from(
        body
          .replace(/=\r\n/g, '')
          .replace(/=([0-9A-F]{2})/gi, (_, hex: string) => String.fromCharCode(parseInt(hex, 16))),
        'latin1',
      ).toString('utf8')
    default:
      return Buffer.from(body, 'latin1').toString('utf8')
  }
}

export function startMailServer(mailPort: number, httpPort: number) {
  const mails: Mail[] = []

  function talk(socket: Socket) {
    const say = (line: string) => socket.write(`${line}\r\n`)
    let waiting = ''
    let to = ''
    let inMail = false
    // One character for each byte, so that nothing is lost where a packet ends.
    socket.setEncoding('latin1')
    socket.on('error', () => undefined)
    socket.on('data', (data: string) => {
      waiting += data
      for (;;) {
        const mark = inMail ? '\r\n.\r\n' : '\r\n'
        const end = waiting.indexOf(mark)
        if (end < 0) return
        const part = waiting.slice(0, end)
        waiting = waiting.slice(end + mark.length)
        if (inMail) {
          mails.push({ to, text: textOf(part.replace(/^\.\./gm, '.')) })
          inMail = false
          say('250 taken')
          continue
        }
        const command = part.split(/[ :]/)[0]!.toUpperCase()
        if (command === 'RCPT') to = /<(.*)>/.exec(part)?.[1]?.toLowerCase() ?? ''
        if (command === 'DATA') inMail = true
        if (command === 'QUIT') {
          socket.end('221 bye\r\n')
          return
        }
        say(command === 'DATA' ? '354 go on' : '250 fine')
      }
    })
    say('220 mail for the tests')
  }

  createSocketServer(talk).listen(mailPort, '127.0.0.1')
  createServer((request, response) => {
    const asked = new URL(request.url ?? '/', 'http://127.0.0.1').searchParams.get('to')
    response
      .writeHead(200, { 'Content-Type': 'application/json' })
      .end(JSON.stringify(mails.filter((mail) => mail.to === asked?.toLowerCase())))
  }).listen(httpPort, '127.0.0.1')
}

if (process.argv[1] && import.meta.url === pathToFileURL(process.argv[1]).href) {
  startMailServer(Number(process.argv[2]), Number(process.argv[3]))
}
