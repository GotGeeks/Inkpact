import { describe, expect, it, vi } from 'vitest'
import { openOfflineDatabase } from './indexedDb'

describe('offline IndexedDB opening', () => {
  it('surfaces a blocked upgrade and closes a late successful connection', async () => {
    const close = vi.fn()
    const request = {
      onupgradeneeded: null,
      onblocked: null,
      onerror: null,
      onsuccess: null,
      result: { close },
    } as unknown as IDBOpenDBRequest
    const factory = { open: () => request } as unknown as IDBFactory
    const opened = openOfflineDatabase(factory)
    request.onblocked?.call(request, new Event('blocked') as IDBVersionChangeEvent)
    await expect(opened).rejects.toThrow('blocked')
    request.onsuccess?.call(request, new Event('success'))
    expect(close).toHaveBeenCalledOnce()
  })

  /** A database whose transactions complete at once; `connections` are the ones it handed out, the newest last. */
  function fakeDatabase() {
    const connections: {
      close: () => void
      onclose?: () => void
      onversionchange?: () => void
      transaction: ReturnType<typeof vi.fn>
    }[] = []
    const factory = {
      open: () => {
        const request = {} as { onsuccess?: () => void; result: unknown }
        const transaction = vi.fn(() => {
          const made = { objectStore: () => ({ delete: vi.fn() }) } as { oncomplete?: () => void }
          setTimeout(() => made.oncomplete?.())
          return made
        })
        const connection = { close: vi.fn(), transaction }
        request.result = connection
        connections.push(connection)
        setTimeout(() => request.onsuccess?.())
        return request
      },
    } as unknown as IDBFactory
    return { connections, factory }
  }

  it.each(['onclose', 'onversionchange'] as const)(
    'connects again after the browser closed the connection (%s)',
    async (event) => {
      const { connections, factory } = fakeDatabase()
      const repository = await openOfflineDatabase(factory)
      await repository.deleteRecovery('a')
      await repository.deleteRecovery('b')
      expect(connections).toHaveLength(1)

      connections[0]![event]!()
      await Promise.all([repository.deleteRecovery('c'), repository.deleteRecovery('d')])

      expect(connections).toHaveLength(2)
      expect(connections[0]!.transaction).toHaveBeenCalledTimes(2)
      expect(connections[1]!.transaction).toHaveBeenCalledTimes(2)
    },
  )

  it('connects again when the connection was lost without a word', async () => {
    const { connections, factory } = fakeDatabase()
    const repository = await openOfflineDatabase(factory)
    connections[0]!.transaction.mockImplementation(() => {
      throw new DOMException('The connection is closing', 'InvalidStateError')
    })

    await repository.deleteRecovery('a')

    expect(connections).toHaveLength(2)
    expect(connections[1]!.transaction).toHaveBeenCalledOnce()
  })

  it('surfaces an unavailable database', async () => {
    const failure = new DOMException('Unavailable', 'InvalidStateError')
    const factory = {
      open: () => {
        throw failure
      },
    } as unknown as IDBFactory
    await expect(openOfflineDatabase(factory)).rejects.toBe(failure)
  })
})
