import { effectScope, nextTick } from 'vue'
import { describe, expect, it, vi } from 'vitest'
import { useAppointments } from '../src/composables/useAppointments'
import { staffApi } from '../src/api/staff'
import { ApiError } from '../src/api/http'
import type { BookingPage, StaffBooking } from '../src/types/staff'
const booking: StaffBooking = { id: 7, masterId: 2, serviceId: 1, clientName: 'Тест', clientPhone: '1234567', date: '2030-01-07', startTime: '10:00:00', endTime: '11:00:00', status: 0, createdAtUtc: '2030-01-01T00:00:00Z' }
const page: BookingPage = { page: 1, pageSize: 20, totalCount: 1, items: [booking] }
const settle = async () => { await nextTick(); for (let i = 0; i < 8; i++) await Promise.resolve() }
function setup(administrator = true) {
  const api = { ...staffApi, bookings: vi.fn().mockResolvedValue(page), booking: vi.fn().mockResolvedValue(booking), changeStatus: vi.fn().mockResolvedValue({ ...booking, status: 1 }) }
  const scope = effectScope(), list = scope.run(() => useAppointments(administrator, api))!
  return { api, list, scope }
}
describe('Записи', () => {
  it('передаёт дату/фильтры/страницу серверу и сбрасывает страницу при смене фильтра', async () => {
    const { list, api, scope } = setup(); list.date.value = booking.date; await settle(); list.changePage(3); await settle(); list.status.value = '1'; await settle(); list.masterId.value = '2'; await settle()
    expect(api.bookings).toHaveBeenLastCalledWith({ date: booking.date, status: '1', masterId: '2', page: 1 }, true); expect(list.rows.value[0]?.clientName).toBe('Тест'); scope.stop()
  })
  it('не грузит неограниченную историю при пустой дате', async () => {
    const { list, api, scope } = setup(); await list.load(); expect(api.bookings).not.toHaveBeenCalled(); expect(list.error.value).toContain('дату'); scope.stop()
  })
  it('устаревший ответ не заменяет новую выборку', async () => {
    const { list, api, scope } = setup(); let resolve!: (page: BookingPage) => void
    api.bookings.mockReturnValueOnce(new Promise<BookingPage>(r => { resolve = r })).mockResolvedValueOnce({ ...page, items: [], totalCount: 0 })
    list.date.value = booking.date; list.date.value = '2030-01-08'; await settle(); resolve(page); await settle(); expect(list.rows.value).toEqual([]); expect(list.total.value).toBe(0); expect(api.booking).not.toHaveBeenCalled(); scope.stop()
  })
  it('пустое состояние и ошибка загрузки не сохраняют старые записи', async () => {
    const { list, api, scope } = setup(); list.date.value = booking.date; await settle(); api.bookings.mockRejectedValueOnce(new ApiError('network', 'Нет соединения.')); await list.load(); expect(list.rows.value).toEqual([]); expect(list.error.value).toBe('Нет соединения.')
    api.bookings.mockResolvedValueOnce({ ...page, items: [], totalCount: 0 }); await list.load(); expect(list.error.value).toBe(''); expect(list.total.value).toBe(0); scope.stop()
  })
  it('успешная смена статуса перечитывает активную выборку и блокирует повтор', async () => {
    const { list, api, scope } = setup(); list.date.value = booking.date; await settle(); let resolve!: (value: StaffBooking) => void; api.changeStatus.mockReturnValueOnce(new Promise<StaffBooking>(r => { resolve = r }))
    const change = list.change('cancel', booking); await list.change('cancel', booking); expect(api.changeStatus).toHaveBeenCalledOnce(); expect(list.busy.value).toBe(true); resolve({ ...booking, status: 1 }); await change; expect(list.busy.value).toBe(false); expect(api.bookings).toHaveBeenCalledTimes(2); scope.stop()
  })
  it('отклонённая смена показывает ошибку и актуальный статус', async () => {
    const { list, api, scope } = setup(); list.date.value = booking.date; await settle(); api.changeStatus.mockRejectedValueOnce(new ApiError('http', 'Запись уже завершена.', 409)); api.booking.mockResolvedValueOnce({ ...booking, status: 2 })
    await list.change('cancel', booking); expect(list.actionError.value).toBe('Запись уже завершена.'); expect(list.rows.value[0]?.status).toBe(2); scope.stop()
  })
  it('мастер не вызывает завершение; отмена отправляется как staff-запрос', async () => {
    const { list, api, scope } = setup(false); list.date.value = booking.date; await settle(); await list.change('complete', booking); expect(api.changeStatus).not.toHaveBeenCalled(); await list.change('cancel', booking); expect(api.changeStatus).toHaveBeenCalledWith(7, 'cancel'); expect(api.bookings).toHaveBeenLastCalledWith(expect.anything(), false); scope.stop()
  })
})

it.each([20, 0])('после отмены последней записи страницы корректирует страницу, осталось %i записей', async remaining => {
  const { list, api, scope } = setup()
  const first = { ...booking, id: 1 }, last = { ...booking, id: 21 }
  api.bookings.mockResolvedValueOnce({ ...page, totalCount: 21, items: [first] })
    .mockResolvedValueOnce({ ...page, page: 2, totalCount: 21, items: [last] })
    .mockResolvedValueOnce({ ...page, page: 2, totalCount: remaining, items: [] })
    .mockResolvedValueOnce({ ...page, totalCount: remaining, items: remaining ? [first] : [] })
  api.booking.mockImplementation(async (id: number) => id === 21 ? last : first)
  list.status.value = '0'; list.masterId.value = '2'; list.date.value = booking.date
  await settle(); list.changePage(2); await settle()
  expect(list.page.value).toBe(2)
  await list.change('cancel', last)
  expect(list.page.value).toBe(1); expect(list.pages.value).toBe(1)
  expect(list.total.value).toBe(remaining)
  expect(list.rows.value.map(b => b.id)).toEqual(remaining ? [1] : [])
  expect(api.bookings).toHaveBeenLastCalledWith({ date: booking.date, status: '0', masterId: '2', page: 1 }, true)
  expect(list.error.value).toBe(''); expect(list.busy.value).toBe(false)
  scope.stop()
})

it('после ухода со страницы поздний список не запрашивает детали записей', async () => {
  const { list, api, scope } = setup()
  let resolve!: (value: BookingPage) => void
  api.bookings.mockReturnValueOnce(new Promise<BookingPage>(r => { resolve = r }))
  list.date.value = booking.date
  scope.stop(); resolve(page); await settle()
  expect(api.booking).not.toHaveBeenCalled(); expect(list.rows.value).toEqual([])
})
