/** DateOnly форматируется как календарная дата: не парсится через Date/UTC и не сдвигается браузером. */
export function formatDate(date: string): string {
  const [year, month, day] = date.split('-')
  return `${day}.${month}.${year}`
}
/** Часы TimeOnly показываются в семантике салона; исходная строка остаётся в запросе без потери точности. */
export function formatTime(time: string): string { return time.slice(0, 5) }
/** Валюта не определена контрактом API, поэтому символ валюты не придумывается клиентом. */
export function formatPrice(price: number): string { return new Intl.NumberFormat('ru-RU', { minimumFractionDigits: 2, maximumFractionDigits: 2 }).format(price) }
/** Длительность берётся из Service/Availability, а не вычисляется из расписаний. */
export function formatDuration(minutes: number): string {
  const hours = Math.floor(minutes / 60), rest = minutes % 60
  return [hours ? `${hours} ч` : '', rest ? `${rest} мин` : ''].filter(Boolean).join(' ')
}
/** Валидация контактов повторяет разрешённый сервером формат, не навязывая маску или страну. */
export function validateContacts(name: string, phone: string): { name: string; phone: string } {
  const trimmed = phone.trim(), digits = (trimmed.match(/[0-9]/g) ?? []).length
  return {
    name: name.trim().length < 2 || name.trim().length > 100 ? 'Имя должно содержать от 2 до 100 символов.' : '',
    phone: !trimmed || trimmed.length > 32 || digits < 7 || digits > 15 || !/^[+0-9 ()-]+$/.test(trimmed) || trimmed.slice(1).includes('+')
      ? 'Укажите от 7 до 15 цифр. Допустимы ведущий +, пробелы, скобки и дефисы.' : '',
  }
}

/** Проверяет DateOnly без UTC-конверсии, включая високосный год и невозможные даты. */
export function isSalonDate(value: unknown): value is string {
  if (typeof value !== 'string' || !/^\d{4}-\d{2}-\d{2}$/.test(value) || value <= '0001-01-01' || value >= '9999-12-31') return false
  const [year = 0, month = 0, day = 0] = value.split('-').map(Number)
  const leap = year % 4 === 0 && (year % 100 !== 0 || year % 400 === 0)
  const days = [31, leap ? 29 : 28, 31, 30, 31, 30, 31, 31, 30, 31, 30, 31]
  return month >= 1 && month <= 12 && day >= 1 && day <= (days[month - 1] ?? 0)
}
