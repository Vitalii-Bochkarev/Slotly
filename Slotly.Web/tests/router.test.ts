import { afterEach, describe, expect, it, vi } from 'vitest'
import { createMemoryHistory } from 'vue-router'
import { createAppRouter, safeReturn } from '../src/router'
import { createSession } from '../src/auth/session'
const user = (role: string) => ({ id: 1, login: 'test', role, isActive: true, masterId: role === 'Master' ? 5 : null, createdAtUtc: '2030-01-01T00:00:00Z' })
afterEach(() => { vi.unstubAllGlobals(); vi.clearAllTimers(); vi.useRealTimers() })
describe('Маршрутизация панели', () => {
  it('публичная запись открывается без входа, прямой URL панели отправляет на вход', async () => {
    const router = createAppRouter(createMemoryHistory(), createSession()); await router.push('/'); expect(router.currentRoute.value.path).toBe('/')
    await router.push('/staff/masters'); expect(router.currentRoute.value.path).toBe('/staff/login'); expect(router.currentRoute.value.query.return).toBe('/staff/masters')
  })
  it.each(['Administrator', 'Master'])('прямой URL административной страницы: %s', async role => {
    vi.useFakeTimers(); vi.stubGlobal('fetch', vi.fn().mockResolvedValue(new Response(JSON.stringify({ accessToken: 'synthetic-token', tokenType: 'Bearer', expiresAtUtc: new Date(Date.now() + 60000).toISOString(), user: user(role) }))))
    const auth = createSession(); await auth.login('test', 'test'); const router = createAppRouter(createMemoryHistory(), auth); await router.push('/staff/masters')
    expect(router.currentRoute.value.path).toBe(role === 'Administrator' ? '/staff/masters' : '/staff/forbidden'); auth.logout()
  })
  it.each(['https://evil.test', '//evil.test', '/staff/masters?redirect=https://evil.test', '/unknown', '/%2f%2fevil.test'])('отвергает внешний/неизвестный возврат %s', value => { expect(safeReturn(value, 'Administrator')).toBe('/staff/bookings') })
  it('возврат мастера ограничен его записями', () => { expect(safeReturn('/staff/schedules', 'Master')).toBe('/staff/my-bookings'); expect(safeReturn('/staff/services', 'Administrator')).toBe('/staff/services') })
})

it('прямой /staff выбирает домашнюю страницу после восстановления роли, без преждевременного redirect', async () => {
  vi.useFakeTimers()
  const saved = JSON.stringify({ token: 'synthetic-token', expires: Date.now() + 60000 })
  const storage: Storage = { length: 1, getItem: () => saved, removeItem: vi.fn(), setItem: vi.fn(), clear: vi.fn(), key: () => null }
  vi.stubGlobal('fetch', vi.fn().mockResolvedValue(new Response(JSON.stringify(user('Administrator')))))
  const auth = createSession(storage)
  expect(auth.user.value).toBeNull()
  const router = createAppRouter(createMemoryHistory(), auth)
  await router.push('/staff')
  expect(router.currentRoute.value.path).toBe('/staff/bookings')
  auth.logout()
})
