/** Ошибка содержит только безопасное описание; тело ответа, контакты и заголовки не логируются. */
export class ApiError extends Error {
  constructor(public readonly kind: 'http' | 'network' | 'protocol', message: string, public readonly status = 0, public readonly fields: Record<string, string> = {}) { super(message) }
}
/** Общая граница fetch: проверяет HTTP-код и структуру JSON; никогда не повторяет POST автоматически. */
export async function request<T>(path: string, validate: (value: unknown) => value is T, init: RequestInit = {}): Promise<T> {
  let response: Response
  try { response = await fetch(`/api${path}`, { ...init, credentials: 'omit', headers: { Accept: 'application/json', ...init.headers } }) }
  catch (error) {
    if (error instanceof Error && error.name === 'AbortError') throw error
    throw new ApiError('network', 'Не удалось связаться с салоном. Проверьте соединение и попробуйте загрузить данные снова.')
  }
  if (response.status === 204 && response.ok) {
    const empty: unknown = null
    if (validate(empty)) return empty
    throw new ApiError('protocol', 'Сервис вернул пустой ответ.', response.status)
  }
  let body: unknown
  try { body = await response.json() }
  catch { throw new ApiError(response.ok ? 'protocol' : 'http', 'Сервис вернул неожиданный ответ. Попробуйте позже.', response.status) }
  if (!response.ok) {
    const message = record(body) && typeof body.message === 'string' && body.message.length <= 500 && /[А-Яа-я]/.test(body.message)
      ? body.message : 'Не удалось выполнить запрос. Попробуйте позже.'
    // ValidationProblemDetails позволяет привязать только известные строковые ошибки к полям.
    const fields: Record<string, string> = {}
    if (record(body) && record(body.errors)) {
      for (const [key, value] of Object.entries(body.errors)) {
        if (Array.isArray(value) && value.every(v => typeof v === 'string') && value.join(' ').length <= 500)
          fields[key.replace(/^\$\./, '')] = value.join(' ')
      }
    }
    throw new ApiError('http', response.status === 403 ? 'Недостаточно прав для операции. Если у мастера нет корректной привязки, обратитесь к администратору.' : message, response.status, fields)
  }
  if (!validate(body)) throw new ApiError('protocol', 'Сервис вернул данные в неожиданном формате. Попробуйте позже.', response.status)
  return body
}
/** Безопасное сужение unknown после JSON, без отключения строгой типизации через any. */
export function record(value: unknown): value is Record<string, unknown> { return typeof value === 'object' && value !== null && !Array.isArray(value) }
