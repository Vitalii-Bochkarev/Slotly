import type { Shift } from '../types/staff'
/** API использует DayOfWeek .NET: воскресенье = 0; интерфейс начинает неделю с понедельника. */
export const weekDays = [{ id: 1, name: 'Понедельник' }, { id: 2, name: 'Вторник' }, { id: 3, name: 'Среда' }, { id: 4, name: 'Четверг' }, { id: 5, name: 'Пятница' }, { id: 6, name: 'Суббота' }, { id: 0, name: 'Воскресенье' }]
export const emptyShift = (): Shift => ({ isWorkingDay: false, startTime: null, endTime: null, endDayOffset: null, breakStartTime: null, breakEndTime: null })
const minutes = (value: string) => { const [h = 0, m = 0, s = 0] = value.split(':').map(Number); return h * 60 + m + s / 60 }
/** Повторяет проверку одной смены для обратной связи; пересечения с соседями окончательно проверяет API. */
export function validateShift(shift: Shift): string {
  if (!shift.isWorkingDay) return ''
  if (!shift.startTime || !shift.endTime || ![0, 1].includes(shift.endDayOffset ?? -1)) return 'Укажите начало, окончание и день окончания.'
  if ([shift.startTime, shift.endTime, shift.breakStartTime, shift.breakEndTime].some(v => v !== null && !/^(?:[01]\d|2[0-3]):[0-5]\d(?::[0-5]\d(?:\.\d{1,7})?)?$/.test(v))) return 'Укажите корректное время.'
  const start = minutes(shift.startTime), end = minutes(shift.endTime) + (shift.endDayOffset ?? 0) * 1440
  if (end <= start || end - start > 1440) return 'Смена должна длиться больше нуля и не более 24 часов.'
  if (!!shift.breakStartTime !== !!shift.breakEndTime) return 'Укажите обе границы перерыва.'
  if (shift.breakStartTime && shift.breakEndTime) {
    const a = minutes(shift.breakStartTime), b = minutes(shift.breakEndTime)
    const breakStart = a + (a < start ? 1440 : 0), breakEnd = b + (a < start ? 1440 : 0) + (b < a ? 1440 : 0)
    if (breakEnd <= breakStart || breakEnd > end) return 'Перерыв должен целиком находиться внутри смены и иметь положительную длительность.'
  }
  return ''
}
