import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { setCsrfToken } from '../api'
import { jsonResponse } from '../testing/helpers'
import {
  ASK_ROOM_FROM,
  adoptAttachmentIds,
  forgetAttachmentLimit,
  uploadAttachment,
  uploadGuestAttachment,
} from './attachmentApi'

beforeEach(() => {
  forgetAttachmentLimit()
  setCsrfToken('token')
})
afterEach(() => vi.unstubAllGlobals())

/** Answers the limits with `limit` (or fails them), and an upload with an attachment. */
function server(limit: number | 'fails') {
  const fetchMock = vi.fn(async (path: string) => {
    if (path === '/api/attachments/limits') {
      return limit === 'fails'
        ? jsonResponse(500, { code: 'server_error' })
        : jsonResponse(200, { maxFileSize: limit })
    }
    return jsonResponse(201, { id: 'a', fileName: 'x', contentType: 'x', size: 1, inline: false })
  })
  vi.stubGlobal('fetch', fetchMock)
  const uploads = () => fetchMock.mock.calls.filter(([path]) => path.includes('/attachments?'))
  const limitAsks = () =>
    fetchMock.mock.calls.filter(([path]) => path === '/api/attachments/limits')
  return { uploads, limitAsks }
}

const sized = (bytes: number, name = 'f.bin') => new File([new Uint8Array(bytes)], name)

describe('uploadAttachment', () => {
  it('sends the file to the page, with its name in the address', async () => {
    const { uploads } = server(1000)

    await uploadAttachment('page-1', sized(10, 'Vakantie & foto?.png'))

    expect(uploads()).toHaveLength(1)
    expect(uploads()[0]![0]).toBe('/api/pages/page-1/attachments?name=Vakantie%20%26%20foto%3F.png')
  })

  it('refuses a file over the limit without sending any of it', async () => {
    const { uploads } = server(1000)

    await expect(uploadAttachment('p', sized(1001))).rejects.toMatchObject({
      status: 413,
      code: 'attachment_too_large',
    })
    expect(uploads()).toHaveLength(0)
    await expect(uploadAttachment('p', sized(1000))).resolves.toMatchObject({ id: 'a' })
  })

  it('refuses an empty file without asking anything', async () => {
    const { uploads, limitAsks } = server(1000)

    await expect(uploadAttachment('p', sized(0))).rejects.toMatchObject({
      code: 'attachment_empty',
    })
    expect(uploads()).toHaveLength(0)
    expect(limitAsks()).toHaveLength(0)
  })

  it('asks for the limit once', async () => {
    const { limitAsks } = server(1000)

    await uploadAttachment('p', sized(1))
    await uploadAttachment('p', sized(2))

    expect(limitAsks()).toHaveLength(1)
  })

  it('leaves the decision to the server when the limit cannot be asked, and asks again next time', async () => {
    const { uploads, limitAsks } = server('fails')

    await uploadAttachment('p', sized(5000))
    await uploadAttachment('p', sized(5000))

    expect(uploads()).toHaveLength(2)
    expect(limitAsks()).toHaveLength(2)
  })
})

describe('adoptAttachmentIds', () => {
  it('sends the ids to the page, and answers the ids the server gives', async () => {
    const fetchMock = vi.fn(async () => jsonResponse(200, { ids: { a: 'b' } }))
    vi.stubGlobal('fetch', fetchMock)

    const answer = await adoptAttachmentIds('page 1', ['a', 'c'])

    // From an older server, which says nothing of files that do not fit.
    expect(answer).toEqual({ ids: { a: 'b' }, noRoom: [] })
    const [path, init] = fetchMock.mock.calls[0] as unknown as [string, RequestInit]
    expect(path).toBe('/api/pages/page%201/attachments/adopt')
    expect(init.method).toBe('POST')
    expect(JSON.parse(String(init.body))).toEqual({ ids: ['a', 'c'] })
  })

  it('answers which files did not fit', async () => {
    vi.stubGlobal(
      'fetch',
      vi.fn(async () => jsonResponse(200, { ids: {}, noRoom: ['a'] })),
    )

    expect(await adoptAttachmentIds('p', ['a'])).toEqual({ ids: {}, noRoom: ['a'] })
  })

  it('throws what the server refuses with', async () => {
    vi.stubGlobal(
      'fetch',
      vi.fn(async () => jsonResponse(403, { code: 'forbidden' })),
    )

    await expect(adoptAttachmentIds('p', ['a'])).rejects.toMatchObject({ code: 'forbidden' })
  })
})

describe('a large file (run 2.9c)', () => {
  const base = '/api/links/5b7e2c1a-0000-4000-8000-0000000000aa'
  const member = (file: File) => uploadAttachment('p', file)
  const guest = (file: File) => uploadGuestAttachment(base, 'p', file)

  function roomServer(status: number, code = '') {
    const fetchMock = vi.fn(async (path: string) => {
      if (path.endsWith('/limits')) return jsonResponse(200, { maxFileSize: 1e9 })
      if (path.includes('/room?')) return jsonResponse(status, code ? { code } : undefined)
      return jsonResponse(201, { id: 'a', fileName: 'x', contentType: 'x', size: 1, inline: false })
    })
    vi.stubGlobal('fetch', fetchMock)
    return () => fetchMock.mock.calls.map(([path]) => path).filter((p) => !p.endsWith('/limits'))
  }

  it.each([
    ['a member', member, '/api/pages/p/attachments'],
    ['a guest', guest, `${base}/pages/p/attachments`],
  ])('of %s that does not fit is refused before it is sent', async (_, upload, address) => {
    const paths = roomServer(409, 'quota_reached')

    await expect(upload(sized(ASK_ROOM_FROM))).rejects.toMatchObject({ code: 'quota_reached' })

    expect(paths()).toEqual([`${address}/room?size=${ASK_ROOM_FROM}`])
  })

  it('is sent when it fits, or when that cannot be asked, and a smaller one is sent at once', async () => {
    for (const [status, code] of [[204], [500, 'server_error']] as [number, string?][]) {
      const paths = roomServer(status, code)
      await expect(member(sized(ASK_ROOM_FROM))).resolves.toMatchObject({ id: 'a' })
      expect(paths()).toHaveLength(2)
    }

    const paths = roomServer(409, 'quota_reached')
    await member(sized(ASK_ROOM_FROM - 1))
    expect(paths()).toEqual(['/api/pages/p/attachments?name=f.bin'])
  })
})

describe('uploadGuestAttachment', () => {
  const base = '/api/links/5b7e2c1a-0000-4000-8000-0000000000aa'

  function linkServer(limit: number) {
    const fetchMock = vi.fn(async (path: string) =>
      path === `${base}/attachments/limits`
        ? jsonResponse(200, { maxFileSize: limit })
        : jsonResponse(201, { id: 'a', fileName: 'x', contentType: 'x', size: 1, inline: false }),
    )
    vi.stubGlobal('fetch', fetchMock)
    return () => fetchMock.mock.calls.map(([path]) => path)
  }

  it('asks the link’s limit and sends the file under the link, never to a member’s address', async () => {
    const paths = linkServer(1000)

    await uploadGuestAttachment(base, 'page-1', sized(10, 'foto.png'))

    expect(paths()).toEqual([
      `${base}/attachments/limits`,
      `${base}/pages/page-1/attachments?name=foto.png`,
    ])
  })

  it('refuses a file over the link’s limit without sending it', async () => {
    const paths = linkServer(100)

    await expect(uploadGuestAttachment(base, 'p', sized(101))).rejects.toMatchObject({
      code: 'attachment_too_large',
    })
    expect(paths().some((path) => path.includes('?name='))).toBe(false)
  })
})
