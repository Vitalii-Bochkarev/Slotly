// @vitest-environment jsdom
import { beforeEach, afterEach, describe, expect, it, vi } from 'vitest'
import { mount, flushPromises } from '@vue/test-utils'
import CatalogPage from '../src/pages/CatalogPage.vue'
import { staffApi } from '../src/api/staff'
import { ApiError } from '../src/api/http'
import type { Master, Service } from '../src/types/contracts'

vi.mock('../src/api/staff', () => ({ staffApi: { masters: vi.fn(), services: vi.fn(), activate: vi.fn(), deactivate: vi.fn(), deleteServicePermanently: vi.fn(), saveMaster: vi.fn(), saveService: vi.fn() } }))
const active: Service = { id: 1, name: 'Активная услуга', description: null, durationMinutes: 60, price: 100, isActive: true }
const inactive: Service = { ...active, id: 2, name: 'Неактивная услуга', isActive: false }
const master: Master = { id: 1, firstName: 'Активный', lastName: 'Мастер', description: null, isActive: true }
const originalModal = Object.getOwnPropertyDescriptor(HTMLDialogElement.prototype, 'showModal')
let wrappers: { unmount(): void }[] = []
beforeEach(() => {
  vi.resetAllMocks()
  // jsdom не рассчитывает layout и не реализует native showModal; настоящий диалог проверяется браузером.
  Object.defineProperty(HTMLDialogElement.prototype, 'showModal', { configurable: true, value(this: HTMLDialogElement) { this.open = true } })
  vi.mocked(staffApi.services).mockResolvedValue([active, inactive]); vi.mocked(staffApi.masters).mockResolvedValue([master, { ...master, id: 2, firstName: 'Неактивный', isActive: false }])
})
afterEach(() => { wrappers.forEach(w => w.unmount()); wrappers = []; vi.restoreAllMocks(); if (originalModal) Object.defineProperty(HTMLDialogElement.prototype, 'showModal', originalModal); else Reflect.deleteProperty(HTMLDialogElement.prototype, 'showModal') })
function setup(kind: 'services' | 'masters' = 'services') { const w = mount(CatalogPage, { props: { kind } }); wrappers.push(w); return w }
describe('Управление справочниками', () => {
  it.each(['services', 'masters'] as const)('фильтры %s по умолчанию активные и не запрашивают каталог снова', async kind => {
    const w = setup(kind); await flushPromises(); expect(w.findAll('article')).toHaveLength(1); expect(w.text()).not.toContain(kind === 'services' ? inactive.name : 'Неактивный Мастер')
    await w.find('select').setValue('inactive'); expect(w.findAll('article')).toHaveLength(1); expect(w.find('article').text()).toContain('Активировать'); expect(w.find('article').text()).not.toContain('Деактивировать')
    await w.find('select').setValue('all'); expect(w.findAll('article')).toHaveLength(2); expect(kind === 'services' ? staffApi.services : staffApi.masters).toHaveBeenCalledTimes(1)
  })
  it('показывает пустое состояние выбранного фильтра', async () => {
    vi.mocked(staffApi.services).mockResolvedValue([active]); const w = setup(); await flushPromises(); await w.find('select').setValue('inactive'); expect(w.text()).toContain('Нет услуг с выбранной активностью.'); expect(w.findAll('article')).toHaveLength(0)
  })
  it.each(['services', 'masters'] as const)('активация %s сохраняет фильтр и перечитывает данные', async kind => {
    const w = setup(kind); await flushPromises(); await w.find('select').setValue('inactive'); await w.findAll('button').find(b => b.text() === 'Активировать')!.trigger('click')
    vi.mocked(staffApi.activate).mockResolvedValue(null)
    if (kind === 'services') vi.mocked(staffApi.services).mockResolvedValue([active, { ...inactive, isActive: true }]); else vi.mocked(staffApi.masters).mockResolvedValue([master])
    await w.find('dialog').findAll('button').find(b => b.text() === 'Подтвердить')!.trigger('click'); await flushPromises(); expect(staffApi.activate).toHaveBeenCalledWith(kind, 2); expect((w.find('select').element as HTMLSelectElement).value).toBe('inactive'); expect(w.findAll('article')).toHaveLength(0); expect(w.text()).toContain('Активировано.')
  })
  it('деактивация сохраняет фильтр и скрывает элемент после обновления', async () => {
    const w = setup(); await flushPromises(); await w.findAll('button').find(b => b.text() === 'Деактивировать')!.trigger('click'); vi.mocked(staffApi.deactivate).mockResolvedValue(null); vi.mocked(staffApi.services).mockResolvedValue([{ ...active, isActive: false }, inactive]); await w.find('dialog').findAll('button').find(b => b.text() === 'Подтвердить')!.trigger('click'); await flushPromises(); expect(staffApi.deactivate).toHaveBeenCalledWith('services', 1); expect(w.findAll('article')).toHaveLength(0); expect((w.find('select').element as HTMLSelectElement).value).toBe('active')
  })
  it('создание при фильтре Неактивные не сбрасывает его', async () => {
    const w = setup(); await flushPromises(); await w.find('select').setValue('inactive'); await w.findAll('button').find(b => b.text() === 'Добавить услугу')!.trigger('click'); await w.find('input').setValue('Новая услуга'); vi.mocked(staffApi.saveService).mockResolvedValue(active); await w.find('form').trigger('submit'); await flushPromises(); expect((w.find('select').element as HTMLSelectElement).value).toBe('inactive'); expect(w.findAll('article')).toHaveLength(1); expect(w.find('article').text()).toContain(inactive.name)
  })
  it('окончательное удаление только у неактивной услуги, подтверждение описывает необратимость', async () => {
    const w = setup(); await flushPromises(); expect(w.findAll('button').some(b => b.text() === 'Удалить навсегда')).toBe(false); await w.find('select').setValue('inactive'); await w.findAll('button').find(b => b.text() === 'Удалить навсегда')!.trigger('click'); expect(w.find('dialog').text()).toContain(inactive.name); expect(w.find('dialog').text()).toContain('восстановление невозможно'); expect(w.find('dialog button').attributes()).toHaveProperty('autofocus'); vi.mocked(staffApi.deleteServicePermanently).mockResolvedValue(null); vi.mocked(staffApi.services).mockResolvedValue([active]); await w.find('dialog').findAll('button').find(b => b.text() === 'Подтвердить')!.trigger('click'); await flushPromises(); expect(staffApi.deleteServicePermanently).toHaveBeenCalledWith(2); expect(w.text()).toContain('Услуга удалена навсегда.'); expect(w.findAll('article')).toHaveLength(0)
  })
  it('отказ удаления показывает причину, оставляет карточку и не сообщает успех', async () => {
    const w = setup(); await flushPromises(); await w.find('select').setValue('inactive'); await w.findAll('button').find(b => b.text() === 'Удалить навсегда')!.trigger('click'); vi.mocked(staffApi.deleteServicePermanently).mockRejectedValue(new ApiError('http', 'Услуга используется в записях.', 409)); await w.find('dialog').findAll('button').find(b => b.text() === 'Подтвердить')!.trigger('click'); await flushPromises(); expect(w.text()).toContain('Услуга используется в записях.'); expect(w.text()).not.toContain('Услуга удалена навсегда.'); expect(w.findAll('article')).toHaveLength(1)
  })
  it('повторное подтверждение блокируется во время запроса', async () => {
    const w = setup(); await flushPromises(); await w.find('select').setValue('inactive'); await w.findAll('button').find(b => b.text() === 'Удалить навсегда')!.trigger('click'); let resolve!: (value: null) => void; vi.mocked(staffApi.deleteServicePermanently).mockReturnValue(new Promise<null>(r => { resolve = r })); const confirm = w.find('dialog').findAll('button').find(b => b.text() === 'Подтвердить')!; await confirm.trigger('click'); await confirm.trigger('click'); expect(staffApi.deleteServicePermanently).toHaveBeenCalledOnce(); expect(w.findAll('dialog button').every(b => b.attributes('disabled') !== undefined)).toBe(true); resolve(null); await flushPromises()
  })
  it('окончательное удаление мастера отсутствует', async () => { const w = setup('masters'); await flushPromises(); await w.find('select').setValue('inactive'); expect(w.text()).not.toContain('Удалить навсегда') })
})
