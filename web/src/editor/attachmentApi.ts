import { ApiError, api, uploadFile } from '../api'
import { cachedLimit } from '../limits'
import type { UploadedAttachment } from './attachmentUpload'

const limit = cachedLimit('/api/attachments/limits')
const maxFileSize = limit.get

/** For the tests: ask the server again, a member's limit and a guest's. */
export function forgetAttachmentLimit() {
  limit.forget()
  guestLimits.clear()
}

/**
 * Asks for the ids to use on a page for files that came from other pages (run 2.3): for each id the server can give the
 * page a row of its own for, the new id. An id it leaves out is not in the answer. At most 200 ids at a time.
 */
export async function adoptAttachmentIds(
  pageId: string,
  ids: string[],
): Promise<Record<string, string>> {
  const answer = await api<{ ids: Record<string, string> }>(
    'POST',
    `/api/pages/${encodeURIComponent(pageId)}/attachments/adopt`,
    { ids },
  )
  return answer.ids
}

/**
 * Uploads a file to a page. A file over the limit is refused here, before any of it is sent: the server refuses it
 * too, but a large body it does not read often reaches the browser as a reset connection instead of its answer.
 */
export function uploadAttachment(pageId: string, file: File): Promise<UploadedAttachment> {
  return send(`/api/pages/${encodeURIComponent(pageId)}/attachments`, file, maxFileSize)
}

/** The limit a guest is told under their link: the members' endpoint answers only people who are signed in. */
const guestLimits = new Map<string, () => Promise<number | null>>()

/**
 * Uploads a file to a page as someone who opened a share link (run 2.4), under the link's address (`linkBase`), where the
 * link's cookie is sent. Checked against the limit first, as a member's.
 */
export function uploadGuestAttachment(
  base: string,
  pageId: string,
  file: File,
): Promise<UploadedAttachment> {
  let limit = guestLimits.get(base)
  if (!limit) {
    limit = cachedLimit(`${base}/attachments/limits`).get
    guestLimits.set(base, limit)
  }
  return send(`${base}/pages/${encodeURIComponent(pageId)}/attachments`, file, limit)
}

async function send(
  path: string,
  file: File,
  limit: () => Promise<number | null>,
): Promise<UploadedAttachment> {
  if (file.size === 0) throw new ApiError(400, 'attachment_empty')
  const max = await limit()
  if (max !== null && file.size > max) throw new ApiError(413, 'attachment_too_large')
  return uploadFile<UploadedAttachment>(`${path}?name=${encodeURIComponent(file.name)}`, file)
}
