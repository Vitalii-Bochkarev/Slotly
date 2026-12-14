// @vitest-environment jsdom
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { flushPromises, mount } from '@vue/test-utils'
import { shallowRef } from 'vue'
import { createMemoryHistory, createRouter } from 'vue-router'
import type { StaffUser, StaffBooking } from '../src/types/staff'
import { ApiError } from '../src/api/http'
import { staffApi } from '../src/api/staff'
import { session } from '../src/auth/session'
import { salonApi } from '../src/api/salon'
import AppointmentsPage from '../src/pages/AppointmentsPage.vue'
import CatalogPage from '../src/pages/CatalogPage.vue'
import StaffLayout from '../src/pages/StaffLayout.vue'
import ShiftEditor from '../src/components/staff/ShiftEditor.vue'
import LoginPage from '../src/pages/LoginPage.vue'
import { emptyShift } from '../src/utils/schedule'

vi.mock('../src/api/staff', () => ({ staffApi: { masters: vi.fn(), services: vi.fn(), bookings: vi.fn(), booking: vi.fn(), changeStatus: vi.fn(), saveMaster: vi.fn(), saveService: vi.fn(), deactivate: vi.fn() } }))
vi.mock('../src/api/salon', () => ({ salonApi: { info: vi.fn() } }))
vi.mock('../src/auth/session', () => ({ session: { user: shallowRef<StaffUser | null>(null), notice: shallowRef(''), login: vi.fn(), logout: vi.fn() } }))
const user: StaffUser = { id: 1, login: 'test', role: 'Administrator', isActive: true, masterId: null, createdAtUtc: '2030-01-01T00:00:00Z' }
const booking: StaffBooking = { id: 1, masterId: 2, serviceId: 3, date: '2030-01-07', startTime: '10:00:00', endTime: '11:00:00', status: 0, clientName: 'Синтетический клиент', clientPhone: '1234567', createdAtUtc: '2030-01-01T00:00:00Z' }
let wrappers: { unmount(): void }[] = []
beforeEach(() => {
  vi.resetAllMocks(); Object.assign(session.user, { value: user });
  vi.mocked(staffApi.masters).mockResolvedValue([{ id: 2, firstName: 'Тест', lastName: 'Мастер', description: null, isActive: true }]); vi.mocked(staffApi.services).mockResolvedValue([{ id: 3, name: 'Стрижка', description: null, durationMinutes: 60, price: 100, isActive: true }])
  vi.mocked(salonApi.info).mockResolvedValue({ today: booking.date, timeZoneId: 'Asia/Barnaul' }); vi.mocked(staffApi.bookings).mockResolvedValue({ page: 1, pageSize: 20, totalCount: 1, items: [booking] }); vi.mocked(staffApi.booking).mockResolvedValue(booking)
})
afterEach(() => { wrappers.forEach(w => w.unmount()); wrappers = [] })
const track = <T extends { unmount(): void }>(wrapper: T): T => { wrappers.push(wrapper); return wrapper }
describe('Компоненты панели', () => {
  it('мастер видит контакты своих записей и отмену, без завершения и фильтра мастера', async () => {
    Object.assign(session.user, { value: { ...user, role: 'Master', masterId: 2 } }); const w = track(mount(AppointmentsPage)); await flushPromises(); expect(w.text()).toContain('Мои записи'); expect(w.text()).toContain(booking.clientName); expect(w.text()).toContain('Отменить запись'); expect(w.text()).not.toContain('Завершить'); expect(w.findAll('select')).toHaveLength(1)
  })
  it('администратор видит данные записи и действия прямо в карточке и оба фильтра', async () => {
    const wrapper = track(mount(AppointmentsPage))
    await flushPromises()
    expect(wrapper.findAll('select')).toHaveLength(2)
    const card = wrapper.get('article')
    expect(card.text()).toContain('Завершить')
    expect(card.text()).toContain('Запись №1')
    expect(card.text()).toContain('07.01.2030, 10:00–11:00')
    expect(card.text()).toContain(booking.clientName)
    expect(card.get('a').attributes('href')).toBe('tel:1234567')
  })
  it('у мастера без привязки понятная ошибка и нет загрузки записей', async () => {
    Object.assign(session.user, { value: { ...user, role: 'Master', masterId: null } }); const w = track(mount(AppointmentsPage)); await flushPromises(); expect(w.text()).toContain('нет корректной привязки'); expect(staffApi.bookings).not.toHaveBeenCalled()
  })
  it('показывает пустое состояние и повтор после ошибки', async () => {
    vi.mocked(staffApi.bookings).mockRejectedValueOnce(new ApiError('network', 'Нет соединения.')); const w = track(mount(AppointmentsPage)); await flushPromises(); expect(w.text()).toContain('Нет соединения.'); vi.mocked(staffApi.bookings).mockResolvedValue({ page: 1, pageSize: 20, totalCount: 0, items: [] }); await w.findAll('button').find(b => b.text() === 'Повторить')!.trigger('click'); await flushPromises(); expect(w.text()).toContain('записей нет')
  })
  it('форма услуги отправляет существующие поля и показывает серверную ошибку возле поля', async () => {
    const w = track(mount(CatalogPage, { props: { kind: 'services' } })); await flushPromises(); await w.findAll('button').find(b => b.text() === 'Добавить услугу')!.trigger('click'); const inputs = w.findAll('input'); await inputs[0]!.setValue('Новая услуга'); await inputs[1]!.setValue('90'); await inputs[2]!.setValue('250'); vi.mocked(staffApi.saveService).mockRejectedValueOnce(new ApiError('http', 'Проверьте данные.', 400, { Name: 'Название уже занято.' })); await w.find('form').trigger('submit'); await flushPromises(); expect(staffApi.saveService).toHaveBeenCalledWith(null, { name: 'Новая услуга', description: null, durationMinutes: 90, price: 250 }); expect(w.findAll('label').find(label => label.text().startsWith('Название'))!.text()).toContain('Название уже занято.')
  })
  it('форма мастера сохраняет имя, фамилию, описание без флага активации', async () => {
    const w = track(mount(CatalogPage, { props: { kind: 'masters' } })); await flushPromises(); await w.findAll('button').find(b => b.text() === 'Добавить мастера')!.trigger('click'); const inputs = w.findAll('input'); await inputs[0]!.setValue('Анна'); await inputs[1]!.setValue('Тестовая'); await w.find('textarea').setValue('Описание'); vi.mocked(staffApi.saveMaster).mockResolvedValue({ id: 4, firstName: 'Анна', lastName: 'Тестовая', description: 'Описание', isActive: true }); await w.find('form').trigger('submit'); await flushPromises(); expect(staffApi.saveMaster).toHaveBeenCalledWith(null, { firstName: 'Анна', lastName: 'Тестовая', description: 'Описание' }); expect(w.text()).toContain('Сохранено.')
  })
  it('выходной отправляет все часы как null', async () => {
    const w = track(mount(ShiftEditor, { props: { initial: { isWorkingDay: true, startTime: '09:00', endTime: '18:00', endDayOffset: 0, breakStartTime: '12:00', breakEndTime: '13:00' }, busy: false } })); await w.find('input[type=checkbox]').setValue(false); await w.find('form').trigger('submit'); expect(w.emitted('save')?.[0]).toEqual([emptyShift()])
  })
  it('навигация мастера не содержит справочники и расписания', async () => {
    Object.assign(session.user, { value: { ...user, role: 'Master', masterId: 2 } }); const router = createRouter({ history: createMemoryHistory(), routes: [{ path: '/', component: { render: () => null } }] }); await router.push('/'); const w = track(mount(StaffLayout, { global: { plugins: [router] } })); expect(w.find('nav').text()).toBe('Мои записи'); expect(w.text()).toContain('К публичной записи'); await w.find('button').trigger('click'); expect(session.logout).toHaveBeenCalledOnce()
  })
  it('вход блокирует повторную отправку и очищает пароль после неверных реквизитов', async () => {
    const router = createRouter({ history: createMemoryHistory(), routes: [{ path: '/', component: { render: () => null } }] }); await router.push('/'); let reject!: (reason: Error) => void; vi.mocked(session.login).mockReturnValueOnce(new Promise((_, r) => { reject = r })); const w = track(mount(LoginPage, { global: { plugins: [router] } })); await w.find('input[name=username]').setValue('test'); await w.find('input[name=password]').setValue('synthetic'); await w.find('form').trigger('submit'); await w.find('form').trigger('submit'); expect(session.login).toHaveBeenCalledOnce(); expect(w.find('button').attributes('disabled')).toBeDefined(); reject(new ApiError('http', 'Ошибка', 401)); await flushPromises(); expect(w.text()).toContain('Неверный логин или пароль.'); expect((w.find('input[name=password]').element as HTMLInputElement).value).toBe('')
  })
})
