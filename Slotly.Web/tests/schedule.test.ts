import { describe, expect, it } from 'vitest'
import { emptyShift, validateShift, weekDays } from '../src/utils/schedule'
import type { Shift } from '../src/types/staff'
const shift: Shift = { isWorkingDay: true, startTime: '22:00', endTime: '06:00', endDayOffset: 1, breakStartTime: '23:30', breakEndTime: '00:30' }
describe('Даты и смены', () => {
  it('показывает понедельник первым, воскресенье передаёт как 0', () => { expect(weekDays[0]?.id).toBe(1); expect(weekDays[6]?.id).toBe(0) })
  it('поддерживает ночную смену и переход перерыва через полночь', () => { expect(validateShift(shift)).toBe('') })
  it('выходной не требует часов', () => { expect(validateShift(emptyShift())).toBe('') })
  it.each([
    { endDayOffset: 0 }, { endTime: '23:00' }, { startTime: null }, { breakEndTime: null },
    { breakEndTime: '07:00' }, { breakStartTime: '23:30', breakEndTime: '23:30' }, { startTime: '25:00' },
  ])('отклоняет некорректную смену %j', patch => { expect(validateShift({ ...shift, ...patch })).not.toBe('') })
})
