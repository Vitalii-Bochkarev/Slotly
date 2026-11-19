/** Ошибка содержит только безопасное описание; тело ответа, контакты и заголовки не логируются. */
export class ApiError extends Error {
  constructor(public readonly kind: 'http' | 'network' | 'protocol', message: string, public readonly status = 0) { super(message) }
}
/** Общая граница fetch: проверяет HTTP-код и структуру JSON; никогда не повторяет POST автоматически. */
export async function request<T>(path: string, validate: (value: unknown) => value is T, init: RequestInit = {}): Promise<T> {
  let response: Response
  try { response = await fetch(`/api${path}`, { ...init, credentials: 'omit', headers: { Accept: 'application/json', ...init.headers } }) }
  catch (error) {
    if (error instanceof Error && error.name === 'AbortError') throw error
    throw new ApiError('network', 'Не удалось связаться с салоном. Проверьте соединение и попробуйте загрузить данные снова.')
  }
  let body: unknown
  try { body = await response.json() }
  catch { throw new ApiError(response.ok ? 'protocol' : 'http', 'Сервис вернул неожиданный ответ. Попробуйте позже.', response.status) }
  if (!response.ok) {
    const message = record(body) && typeof body.message === 'string' && body.message.length <= 500 && /[А-Яа-я]/.test(body.message)
      ? body.message : 'Не удалось выполнить запрос. Попробуйте позже.'
    throw new ApiError('http', message, response.status)
  }
  if (!validate(body)) throw new ApiError('protocol', 'Сервис вернул данные в неожиданном формате. Попробуйте позже.', response.status)
  return body
}
/** Безопасное сужение unknown после JSON, без отключения строгой типизации через any. */
export function record(value: unknown): value is Record<string, unknown> { return typeof value === 'object' && value !== null && !Array.isArray(value) }
