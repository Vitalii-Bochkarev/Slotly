import { afterEach, describe, expect, it, vi } from 'vitest'
import { ApiError, request } from '../src/api/http'
import { salonApi } from '../src/api/salon'
import { formatDate, formatTime, isSalonDate, validateContacts } from '../src/utils/format'
afterEach(() => vi.unstubAllGlobals())
const valid = (value: unknown): value is { ok: boolean } => typeof value === 'object' && value !== null && 'ok' in value

describe('Граница HTTP', () => {
  it('проверяет Response.ok и возвращает безопасную серверную ошибку', async () => {
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue(new Response(JSON.stringify({ message: 'Слот занят.' }), { status: 409 })))
    await expect(request('/bookings', valid)).rejects.toMatchObject({ kind: 'http', status: 409, message: 'Слот занят.' })
  })
  it.each(['html', 'shape'])('отклоняет неожиданный успешный формат: %s', async kind => {
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue(new Response(kind === 'html' ? '<html>bad</html>' : '{}')))
    await expect(request('/services', valid)).rejects.toBeInstanceOf(ApiError)
  })
  it('не логирует внутреннюю сетевую ошибку и не повторяет POST', async () => {
    const fetch = vi.fn().mockRejectedValue(new Error('private transport details')); vi.stubGlobal('fetch', fetch)
    await expect(request('/bookings', valid, { method: 'POST' })).rejects.toMatchObject({ kind: 'network' })
    expect(fetch).toHaveBeenCalledTimes(1)
  })
  it('использует относительный /api, без JWT и credentials', async () => {
    const fetch = vi.fn().mockResolvedValue(new Response(JSON.stringify({ timeZoneId: 'Asia/Barnaul', today: '2030-01-07' }))); vi.stubGlobal('fetch', fetch)
    await salonApi.info(new AbortController().signal)
    expect(fetch.mock.calls[0]![0]).toBe('/api/salon/info')
    expect(fetch.mock.calls[0]![1]).toMatchObject({ credentials: 'omit' })
    expect(fetch.mock.calls[0]![1].headers).not.toHaveProperty('Authorization')
  })
  it('runtime-проверка отвергает некорректный каталог', async () => {
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue(new Response('[{"id":"bad"}]')))
    await expect(salonApi.services(new AbortController().signal)).rejects.toMatchObject({ kind: 'protocol' })
  })
  it('не выбирает часовой пояс по умолчанию при ошибочных метаданных', async () => {
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue(new Response('{"timeZoneId":"Not/AZone","today":"2030-01-07"}')))
    await expect(salonApi.info(new AbortController().signal)).rejects.toMatchObject({ kind: 'protocol' })
  })
})

describe('Формат API и контакты', () => {
  it('календарная дата и часы не зависят от зоны браузера', () => {
    expect(formatDate('2030-01-07')).toBe('07.01.2030'); expect(formatTime('00:30:00')).toBe('00:30')
  })
  it.each(['+7 (000) 123-45-67', '1234567', '123456789012345'])('принимает разрешённый телефон %s', phone => {
    expect(validateContacts('Анна', phone).phone).toBe('')
  })
  it.each(['123456', '1234567890123456', '123+4567', '1234567abc'])('отклоняет запрещённый телефон %s', phone => {
    expect(validateContacts('Анна', phone).phone).not.toBe('')
  })
})

it.each(['2030-02-30', '2030-13-01', '2030-01-00', '0001-01-01', '9999-12-31'])('отклоняет недопустимую дату %s', value => { expect(isSalonDate(value)).toBe(false) })
it('учитывает високосные даты без UTC-конверсии', () => { expect(isSalonDate('2032-02-29')).toBe(true); expect(isSalonDate('2030-02-29')).toBe(false) })
