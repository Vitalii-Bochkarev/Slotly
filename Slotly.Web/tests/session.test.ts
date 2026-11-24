import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { createSession } from '../src/auth/session'
import { request } from '../src/api/http'

const admin = { id: 1, login: 'test-admin', role: 'Administrator', isActive: true, masterId: null, createdAtUtc: '2030-01-01T00:00:00Z' }
const result = () => ({ accessToken: 'synthetic-test-token', tokenType: 'Bearer', expiresAtUtc: new Date(Date.now() + 60000).toISOString(), user: admin })
const response = (value: unknown, status = 200) => new Response(JSON.stringify(value), { status })
function storage() {
  const data = new Map<string, string>()
  return { length: 0, clear: () => data.clear(), getItem: (key: string) => data.get(key) ?? null, key: () => null, removeItem: (key: string) => { data.delete(key) }, setItem: (key: string, value: string) => { data.set(key, value) } } satisfies Storage
}
beforeEach(() => vi.useFakeTimers())
afterEach(() => { vi.clearAllTimers(); vi.useRealTimers(); vi.unstubAllGlobals() })

describe('Сессия сотрудников', () => {
  it('вход, хранение только токена/срока и восстановление через актуальный /me', async () => {
    const saved = storage(), fetch = vi.fn().mockResolvedValueOnce(response(result())).mockResolvedValueOnce(response(admin))
    vi.stubGlobal('fetch', fetch)
    const first = createSession(saved); await first.login('test-admin', 'synthetic-password')
    const stored = saved.getItem('slotly.staff.session.v1')!
    expect(stored).not.toContain('password'); expect(stored).not.toContain('test-admin'); expect(first.user.value?.role).toBe('Administrator')
    const restored = createSession(saved); expect(restored.user.value).toBeNull(); await restored.restore()
    expect(restored.user.value?.id).toBe(1); expect(fetch.mock.calls[1]![0]).toBe('/api/auth/me')
    expect(fetch.mock.calls[1]![1].headers.Authorization).toBe('Bearer synthetic-test-token')
    restored.logout(); expect(saved.getItem('slotly.staff.session.v1')).toBeNull(); expect(restored.user.value).toBeNull()
  })
  it('неудачный вход не создаёт сессию', async () => {
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue(response({ message: 'Неверный логин или пароль.' }, 401)))
    const auth = createSession(storage()); await expect(auth.login('unknown', 'wrong')).rejects.toMatchObject({ status: 401 }); expect(auth.user.value).toBeNull()
  })
  it('401 отзывает сессию, 403 оставляет пользователя', async () => {
    const fetch = vi.fn().mockResolvedValueOnce(response(result())).mockResolvedValueOnce(response({}, 403)).mockResolvedValueOnce(response({}, 401)); vi.stubGlobal('fetch', fetch)
    const auth = createSession(storage()), expired = vi.fn(); auth.setExpiredHandler(expired); await auth.login('admin', 'test')
    const valid = (v: unknown): v is object => typeof v === 'object' && v !== null
    await expect(auth.authorized('/protected', valid)).rejects.toMatchObject({ status: 403 }); expect(auth.user.value).not.toBeNull(); expect(expired).not.toHaveBeenCalled()
    await expect(auth.authorized('/protected', valid)).rejects.toMatchObject({ status: 401 }); expect(auth.user.value).toBeNull(); expect(expired).toHaveBeenCalledOnce()
  })
  it('истечение сбрасывает открытую вкладку и не отправляет просроченный токен', async () => {
    const fetch = vi.fn().mockResolvedValue(response(result())); vi.stubGlobal('fetch', fetch)
    const auth = createSession(storage()); await auth.login('admin', 'test'); vi.advanceTimersByTime(60001)
    expect(auth.user.value).toBeNull(); await expect(auth.authorized('/protected', (v): v is string => typeof v === 'string')).rejects.toMatchObject({ status: 401 }); expect(fetch).toHaveBeenCalledOnce()
  })
  it('повреждённое/просроченное хранилище удаляется, при недоступном storage вход остаётся в памяти', async () => {
    const saved = storage(); saved.setItem('slotly.staff.session.v1', '{broken'); const auth = createSession(saved); await auth.restore(); expect(saved.getItem('slotly.staff.session.v1')).toBeNull()
    saved.setItem('slotly.staff.session.v1', JSON.stringify({ token: 'expired', expires: 1 })); await createSession(saved).restore(); expect(saved.getItem('slotly.staff.session.v1')).toBeNull()
    const unavailable = { ...saved, getItem: () => { throw Error('blocked') }, setItem: () => { throw Error('blocked') } }
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue(response(result()))); const memory = createSession(unavailable); await memory.login('admin', 'test'); expect(memory.user.value?.id).toBe(1); expect(memory.notice.value).toContain('Хранилище недоступно')
  })
  it('публичный запрос не получает токен вошедшего сотрудника', async () => {
    const fetch = vi.fn().mockResolvedValueOnce(response(result())).mockResolvedValueOnce(response('ok')); vi.stubGlobal('fetch', fetch)
    await createSession(storage()).login('admin', 'test'); await request('/public', (v): v is string => typeof v === 'string')
    expect(fetch.mock.calls[1]![1].headers).not.toHaveProperty('Authorization')
  })
  it('204 принимается только контрактом пустого ответа; ValidationProblemDetails сохраняет поля', async () => {
    vi.stubGlobal('fetch', vi.fn().mockResolvedValueOnce(new Response(null, { status: 204 })).mockResolvedValueOnce(response({ errors: { Name: ['Название обязательно.'] } }, 400)))
    await expect(request('/empty', (v): v is null => v === null)).resolves.toBeNull()
    await expect(request('/invalid', (v): v is string => typeof v === 'string')).rejects.toMatchObject({ status: 400, fields: { Name: 'Название обязательно.' } })
  })
})
