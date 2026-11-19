import { effectScope, nextTick } from 'vue'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { useBooking } from '../src/composables/useBooking'
import { ApiError } from '../src/api/http'
import type { Availability, Booking, BookingRequest, Master, SalonApi, Service } from '../src/types/contracts'

const service: Service = { id: 1, name: 'Уход', description: null, price: 1200.5, durationMinutes: 60, isActive: true }
const secondService: Service = { ...service, id: 2, name: 'Другая услуга' }
const master: Master = { id: 1, firstName: 'Анна', lastName: 'Тестовая', description: null, isActive: true }
const slot = { startTime: '10:00:00', endTime: '11:00:00' }
const free = (date = '2030-01-07', masterId = 1): Availability => ({ date, masterId, serviceId: 1, durationMinutes: 60, slots: [slot] })
const confirmed = (request: BookingRequest): Booking => ({ ...request, id: 23, endTime: slot.endTime, status: 0, createdAtUtc: '2030-01-01T00:00:00Z' })
const scopes: ReturnType<typeof effectScope>[] = []
afterEach(() => { scopes.splice(0).forEach(scope => scope.stop()) })
function deferred<T>() { let resolve!: (value: T) => void; const promise = new Promise<T>(done => { resolve = done }); return { promise, resolve } }
async function setup() {
  const api = {
    info: vi.fn<SalonApi['info']>().mockResolvedValue({ timeZoneId: 'Asia/Barnaul', today: '2030-01-07' }),
    services: vi.fn<SalonApi['services']>().mockResolvedValue([service, secondService, { ...service, id: 99, isActive: false }]),
    masters: vi.fn<SalonApi['masters']>().mockResolvedValue([master, { ...master, id: 2 }, { ...master, id: 99, isActive: false }]),
    masterServices: vi.fn<SalonApi['masterServices']>().mockImplementation(async id => id === 1 ? [service, secondService] : [service]),
    availability: vi.fn<SalonApi['availability']>().mockImplementation(async (id, serviceId, date) => ({ ...free(date, id), serviceId })),
    book: vi.fn<SalonApi['book']>().mockImplementation(async request => confirmed(request)),
  }
  const scope = effectScope(); scopes.push(scope)
  const state = scope.run(() => useBooking(api))!
  await state.load()
  return { state, api, scope }
}
async function ready() {
  const result = await setup(), { state } = result
  state.chooseService(1); state.chooseMaster(1); await nextTick()
  state.chooseSlot(slot); state.contacts.name = 'Тестовый клиент'; state.contacts.phone = '+7 (000) 123-45-67'
  await nextTick(); state.review()
  return result
}

describe('Сценарий онлайн-записи', () => {
  it('исключает неактивные карточки и предлагает только связанных мастеров', async () => {
    const { state, api } = await setup()
    expect(state.services.value.map(item => item.id)).toEqual([1, 2])
    expect(api.masterServices.mock.calls.map(args => args[0])).toEqual([1, 2])
    state.chooseService(2); expect(state.eligibleMasters.value.map(item => item.id)).toEqual([1])
    state.chooseMaster(2); expect(state.masterId.value).toBeNull()
  })
  it('смена услуги сбрасывает мастера, слот и подтверждение, сохраняя контакты', async () => {
    const { state } = await ready()
    expect(state.reviewing.value).toBe(true)
    state.chooseService(2)
    expect(state.masterId.value).toBeNull(); expect(state.selectedSlot.value).toBeNull()
    expect(state.reviewing.value).toBe(false); expect(state.contacts.name).toBe('Тестовый клиент')
  })
  it('смена мастера или даты немедленно сбрасывает слот', async () => {
    const { state } = await ready()
    state.chooseMaster(2); expect(state.selectedSlot.value).toBeNull()
    await nextTick(); state.chooseSlot(slot)
    state.date.value = '2030-01-08'; expect(state.selectedSlot.value).toBeNull()
    expect(state.reviewing.value).toBe(false)
  })
  it('отменяет предыдущую availability и игнорирует её ответ, даже если транспорт проигнорировал abort', async () => {
    const { state, api } = await setup()
    const old = deferred<Availability>(), current = deferred<Availability>()
    api.availability.mockImplementationOnce(() => old.promise).mockImplementationOnce(() => current.promise)
    state.chooseService(1); state.chooseMaster(1)
    const signal = api.availability.mock.calls[0]![3]
    state.date.value = '2030-01-08'; expect(signal.aborted).toBe(true)
    current.resolve({ ...free('2030-01-08'), slots: [{ startTime: '12:00:00', endTime: '13:00:00' }] }); await nextTick()
    old.resolve(free()); await nextTick()
    expect(state.availability.value?.date).toBe('2030-01-08')
    expect(state.availability.value?.slots[0]?.startTime).toBe('12:00:00')
  })
  it('сброс мастера не позволяет позднему ответу вернуть старые слоты', async () => {
    const { state, api } = await setup(), pending = deferred<Availability>()
    api.availability.mockReturnValueOnce(pending.promise)
    state.chooseService(1); state.chooseMaster(1); state.chooseService(2)
    pending.resolve(free()); await nextTick()
    expect(state.availability.value).toBeNull(); expect(state.slotsLoading.value).toBe(false)
  })
  it('не отправляет вторую запись во время первого запроса и показывает успех только после ответа', async () => {
    const { state, api } = await ready(), pending = deferred<Booking>()
    api.book.mockReturnValueOnce(pending.promise)
    const task = state.submit(); await state.submit()
    expect(api.book).toHaveBeenCalledTimes(1); expect(state.created.value).toBeNull(); expect(state.submitting.value).toBe(true)
    pending.resolve(confirmed(api.book.mock.calls[0]![0])); await task
    expect(state.created.value?.id).toBe(23); expect(state.submitting.value).toBe(false)
  })
  it('при конфликте обновляет время, сбрасывает выбор и сохраняет оба контакта', async () => {
    const { state, api } = await ready()
    api.book.mockRejectedValueOnce(new ApiError('http', 'Время занято.', 409))
    api.availability.mockResolvedValueOnce({ ...free(), slots: [] })
    await state.submit()
    expect(api.book).toHaveBeenCalledTimes(1); expect(api.availability).toHaveBeenCalledTimes(2)
    expect(state.selectedSlot.value).toBeNull(); expect(state.availability.value?.slots).toEqual([])
    expect(state.contacts).toEqual({ name: 'Тестовый клиент', phone: '+7 (000) 123-45-67' })
    expect(state.conflict.value).not.toBe(''); expect(state.created.value).toBeNull()
  })
  it('ошибка обновления после конфликта не стирает контакты и причину конфликта', async () => {
    const { state, api } = await ready()
    api.book.mockRejectedValueOnce(new ApiError('http', 'Занято', 409))
    api.availability.mockRejectedValueOnce(new ApiError('network', 'Недоступно'))
    await state.submit()
    expect(state.conflict.value).not.toBe(''); expect(state.slotsError.value).toBe('Недоступно')
    expect(state.contacts.phone).toBe('+7 (000) 123-45-67')
  })
  it.each(['network', 'protocol', 'server'] as const)('не повторяет POST при неопределённом результате: %s', async kind => {
    const { state, api } = await ready()
    api.book.mockRejectedValueOnce(new ApiError(kind === 'server' ? 'http' : kind, 'Неизвестный результат', kind === 'server' ? 500 : 0))
    await state.submit(); await state.submit(); state.review(); await state.submit()
    expect(api.book).toHaveBeenCalledTimes(1); expect(state.uncertain.value).toBe(true)
    expect(state.submitError.value).toContain('могла быть создана'); expect(state.contacts.name).toBe('Тестовый клиент')
  })
  it('дата и полная строка TimeOnly передаются без UTC-преобразования', async () => {
    const { state, api } = await ready(); state.date.value = '2030-01-08'; await nextTick()
    state.chooseSlot(slot); state.review(); await state.submit()
    expect(api.book.mock.calls[0]![0]).toMatchObject({ date: '2030-01-08', startTime: '10:00:00', masterId: 1, serviceId: 1 })
    expect(state.created.value?.date).toBe('2030-01-08')
  })
  it('некорректные контакты не допускают отправку', async () => {
    const { state, api } = await ready(); state.contacts.phone = '123'; await nextTick()
    state.review(); await state.submit()
    expect(state.contactErrors.value.phone).not.toBe(''); expect(api.book).not.toHaveBeenCalled()
  })
  it('сохраняет исправимые серверные ошибки без ложного успеха', async () => {
    const { state, api } = await ready(); api.book.mockRejectedValueOnce(new ApiError('http', 'Проверьте телефон.', 400))
    await state.submit()
    expect(state.uncertain.value).toBe(false); expect(state.submitError.value).toBe('Проверьте телефон.')
    expect(state.created.value).toBeNull(); expect(state.contacts.phone).toBe('+7 (000) 123-45-67')
  })
  it('показывает пустые слоты и не принимает произвольный интервал', async () => {
    const { state, api } = await setup(); api.availability.mockResolvedValueOnce({ ...free(), slots: [] })
    state.chooseService(1); state.chooseMaster(1); await nextTick(); state.chooseSlot(slot)
    expect(state.availability.value?.slots).toEqual([]); expect(state.selectedSlot.value).toBeNull()
  })
  it('ошибка загрузки каталога имеет безопасное сообщение и повторяемую загрузку', async () => {
    const { state, api } = await setup(); api.services.mockRejectedValueOnce(new Error('internal details'))
    await state.load(); expect(state.loadError.value).not.toContain('internal details'); expect(state.services.value).toEqual([])
    await state.load(); expect(state.loadError.value).toBe(''); expect(state.services.value.length).toBe(2)
  })
  it('поздний ответ после уничтожения scope не меняет данные', async () => {
    const { state, api, scope } = await setup(), pending = deferred<Availability>()
    api.availability.mockReturnValueOnce(pending.promise); state.chooseService(1); state.chooseMaster(1); scope.stop()
    pending.resolve(free()); await nextTick(); expect(state.availability.value).toBeNull()
  })
})
