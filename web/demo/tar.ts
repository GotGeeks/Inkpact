import { Buffer } from 'node:buffer'

/** One file of a tar: a 512-byte header with its checksum, then the data padded to a whole block. */
function tarEntry(name: string, data: Buffer): Buffer {
  const header = Buffer.alloc(512)
  const put = (value: string, offset: number, length: number) =>
    header.write(value, offset, length, 'ascii')
  put(name, 0, 100)
  put('0000644\0', 100, 8)
  put('0000000\0', 108, 8)
  put('0000000\0', 116, 8)
  put(`${data.length.toString(8).padStart(11, '0')}\0`, 124, 12)
  put('00000000000\0', 136, 12)
  header.fill(0x20, 148, 156) // the checksum is counted with its own field as spaces
  put('0', 156, 1)
  put('ustar\0', 257, 6)
  put('00', 263, 2)
  const checksum = header.reduce((sum, byte) => sum + byte, 0)
  put(`${checksum.toString(8).padStart(6, '0')}\0 `, 148, 8)
  return Buffer.concat([header, data, Buffer.alloc((512 - (data.length % 512)) % 512)])
}

/** Node has no tar writer; this is all a JEX needs: the files, and two empty blocks at the end. */
export function tar(files: { name: string; data: Buffer }[]): Buffer {
  return Buffer.concat([...files.map((f) => tarEntry(f.name, f.data)), Buffer.alloc(1024)])
}
