import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { keepFresh } from './keepFresh'

/** A read that the test answers itself. */
function slowRead() {
  const answers: ((worked: boolean) => void)[] = []
  const read = vi.fn(() => new Promise<boolean>((resolve) => answers.push(resolve)))
  return {
    read,
    answer: async (worked: boolean) => {
      answers.shift()!(worked)
      await vi.advanceTimersByTimeAsync(0)
    },
  }
}

beforeEach(() => vi.useFakeTimers())
afterEach(() => vi.useRealTimers())

describe('keepFresh', () => {
  it('reads at once, and once more for everything that was asked during the read', async () => {
    const { read, answer } = slowRead()
    const fresh = keepFresh(read)

    fresh.ask()
    fresh.ask()
    fresh.ask()
    expect(read).toHaveBeenCalledTimes(1)

    await answer(true)
    await vi.advanceTimersByTimeAsync(300)
    expect(read).toHaveBeenCalledTimes(2)

    await answer(true)
    await vi.advanceTimersByTimeAsync(60_000)
    expect(read).toHaveBeenCalledTimes(2)
  })

  it('waits four times as long as the last read took', async () => {
    const { read, answer } = slowRead()
    const fresh = keepFresh(read)
    fresh.ask()
    await vi.advanceTimersByTimeAsync(1000)
    await answer(true)

    fresh.ask()
    await vi.advanceTimersByTimeAsync(3900)
    expect(read).toHaveBeenCalledTimes(1)
    await vi.advanceTimersByTimeAsync(200)
    expect(read).toHaveBeenCalledTimes(2)
  })

  it('tries a failed read again, later each time, until it works', async () => {
    const read = vi.fn<() => Promise<boolean>>()
    read.mockResolvedValueOnce(false).mockRejectedValueOnce(new Error('x')).mockResolvedValue(true)
    keepFresh(read).ask()

    await vi.advanceTimersByTimeAsync(999)
    expect(read).toHaveBeenCalledTimes(1)
    await vi.advanceTimersByTimeAsync(1)
    expect(read).toHaveBeenCalledTimes(2)
    await vi.advanceTimersByTimeAsync(2000)
    expect(read).toHaveBeenCalledTimes(3)
    await vi.advanceTimersByTimeAsync(120_000)
    expect(read).toHaveBeenCalledTimes(3)
  })

  it('gives up after about a minute, and reads again when it is asked to', async () => {
    const read = vi.fn(async () => false)
    const fresh = keepFresh(read)
    fresh.ask()
    await vi.advanceTimersByTimeAsync(600_000)
    expect(read).toHaveBeenCalledTimes(7)

    fresh.ask()
    await vi.advanceTimersByTimeAsync(0)
    expect(read).toHaveBeenCalledTimes(8)
  })

  it('does not let a new question wait for the long pause after failures', async () => {
    const read = vi.fn(async () => false)
    const fresh = keepFresh(read)
    fresh.ask()
    // After the fifth failure, sixteen seconds are to go.
    await vi.advanceTimersByTimeAsync(1000 + 2000 + 4000 + 8000)
    expect(read).toHaveBeenCalledTimes(5)

    fresh.ask()
    await vi.advanceTimersByTimeAsync(1000)
    expect(read).toHaveBeenCalledTimes(6)
  })

  it('forgets everything when it is stopped, and can be asked again', async () => {
    const { read, answer } = slowRead()
    const fresh = keepFresh(read)
    fresh.ask()
    fresh.ask()
    fresh.stop()
    await answer(false)
    await vi.advanceTimersByTimeAsync(60_000)
    expect(read).toHaveBeenCalledTimes(1)

    fresh.ask()
    expect(read).toHaveBeenCalledTimes(2)
  })
})
