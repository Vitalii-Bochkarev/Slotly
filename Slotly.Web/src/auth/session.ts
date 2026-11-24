import { readonly, shallowRef } from 'vue'
import { ApiError, record, request } from '../api/http'
import type { LoginResult, StaffUser } from '../types/staff'

const key = 'slotly.staff.session.v1'
const positive = (v: unknown) => typeof v === 'number' && Number.isInteger(v) && v > 0
/** Проверяем только безопасный контракт пользователя; подпись и актуальные права проверяет API. */
export const isStaffUser = (v: unknown): v is StaffUser => record(v) && positive(v.id) && typeof v.login === 'string'
  && (v.role === 'Administrator' || v.role === 'Master') && v.isActive === true
  && (v.masterId === null || positive(v.masterId)) && typeof v.createdAtUtc === 'string'
const isLogin = (v: unknown): v is LoginResult => record(v) && typeof v.accessToken === 'string' && v.accessToken.length > 0
  && v.tokenType === 'Bearer' && typeof v.expiresAtUtc === 'string' && Number.isFinite(Date.parse(v.expiresAtUtc)) && isStaffUser(v.user)

/** Сессия одной вкладки. Хранилище не содержит пароль/профиль; недоступное storage оставляет вход в памяти.
 * sessionStorage доступен JS: защита от XSS остаётся необходимой; refresh token намеренно отсутствует. */
export function createSession(storage?: Storage) {
  const user = shallowRef<StaffUser | null>(null)
  const notice = shallowRef('')
  let token = '', expires = 0, generation = 0, verified = false
  let timer: ReturnType<typeof setTimeout> | undefined
  let restoring: Promise<void> | undefined
  let onExpired: (() => void) | undefined
  try {
    const saved: unknown = JSON.parse(storage?.getItem(key) ?? 'null')
    if (record(saved) && typeof saved.token === 'string' && typeof saved.expires === 'number' && saved.expires > Date.now()) {
      token = saved.token; expires = saved.expires
    } else storage?.removeItem(key)
  } catch { try { storage?.removeItem(key) } catch { /* Вход в памяти доступен и при запрете storage. */ } }

  function logout(message = '') {
    generation++; token = ''; expires = 0; verified = false; user.value = null; notice.value = message
    clearTimeout(timer)
    try { storage?.removeItem(key) } catch { /* Не логируем содержимое storage. */ }
  }
  function expire() { logout('Сессия истекла или была отклонена. Войдите снова.'); onExpired?.() }
  function scheduleExpiry() { clearTimeout(timer); timer = setTimeout(expire, Math.max(0, expires - Date.now())) }

  /** Только закрытые запросы получают Bearer. Ответ 403 сохраняет сессию; 401 отзывает её.
   * Ответ старой сессии после повторного входа не может отозвать новую. */
  async function authorized<T>(path: string, validate: (v: unknown) => v is T, init: RequestInit = {}): Promise<T> {
    if (!token || expires <= Date.now()) { expire(); throw new ApiError('http', 'Войдите для продолжения.', 401) }
    const current = generation
    try {
      return await request(path, validate, { ...init, headers: { ...init.headers, Authorization: `Bearer ${token}` } })
    } catch (error) {
      if (error instanceof ApiError && error.status === 401 && current === generation) expire()
      throw error
    }
  }
  async function restore() {
    if (verified || !token) return
    if (restoring) return restoring
    const current = generation
    restoring = (async () => {
      const me = await authorized('/auth/me', isStaffUser)
      if (generation === current) { user.value = me; verified = true; scheduleExpiry() }
    })().finally(() => { restoring = undefined })
    return restoring
  }
  async function login(login: string, password: string) {
    const current = ++generation
    const result = await request('/auth/login', isLogin, { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ login, password }) })
    if (generation !== current) return
    const expiration = Date.parse(result.expiresAtUtc)
    if (expiration <= Date.now()) throw new ApiError('protocol', 'Срок сессии истёк. Повторите вход.')
    token = result.accessToken; expires = expiration; user.value = result.user; verified = true; notice.value = ''
    try { storage?.setItem(key, JSON.stringify({ token, expires })) } catch { notice.value = 'Хранилище недоступно: после обновления потребуется вход.' }
    scheduleExpiry()
  }
  return { user: readonly(user), notice: readonly(notice), login, logout, restore, authorized,
    setExpiredHandler(handler: () => void) { onExpired = handler } }
}
let storage: Storage | undefined
try { storage = globalThis.sessionStorage } catch { /* Браузер может запрещать storage. */ }
export const session = createSession(storage)
