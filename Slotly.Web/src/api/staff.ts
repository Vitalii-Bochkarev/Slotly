import { session } from '../auth/session'
import { record } from './http'
import type { Master, Service } from '../types/contracts'
import type { BookingFilters, BookingItem, BookingPage, DateShift, Shift, StaffBooking, WeekShift } from '../types/staff'
import { isSalonDate } from '../utils/format'

const id = (v: unknown) => typeof v === 'number' && Number.isInteger(v) && v > 0
const time = (v: unknown) => typeof v === 'string' && /^(?:[01]\d|2[0-3]):[0-5]\d(?::[0-5]\d(?:\.\d{1,7})?)?$/.test(v)
const nullableText = (v: unknown) => v === null || typeof v === 'string'
const master = (v: unknown): v is Master => record(v) && id(v.id) && typeof v.firstName === 'string' && typeof v.lastName === 'string' && nullableText(v.description) && typeof v.isActive === 'boolean'
const service = (v: unknown): v is Service => record(v) && id(v.id) && typeof v.name === 'string' && nullableText(v.description) && id(v.durationMinutes) && typeof v.price === 'number' && Number.isFinite(v.price) && v.price >= 0 && typeof v.isActive === 'boolean'
const item = (v: unknown): v is BookingItem => record(v) && id(v.id) && id(v.masterId) && id(v.serviceId) && isSalonDate(v.date) && time(v.startTime) && time(v.endTime) && [0, 1, 2].includes(Number(v.status)) && typeof v.status === 'number'
const booking = (v: unknown): v is StaffBooking => item(v) && record(v) && typeof v.clientName === 'string' && typeof v.clientPhone === 'string' && typeof v.createdAtUtc === 'string'
const page = (v: unknown): v is BookingPage => record(v) && id(v.page) && id(v.pageSize) && typeof v.totalCount === 'number' && Number.isInteger(v.totalCount) && v.totalCount >= 0 && Array.isArray(v.items) && v.items.every(item)
const shift = (v: unknown): v is Shift => record(v) && typeof v.isWorkingDay === 'boolean'
  && [v.startTime, v.endTime, v.breakStartTime, v.breakEndTime].every(t => t === null || time(t)) && (v.endDayOffset === null || v.endDayOffset === 0 || v.endDayOffset === 1)
const week = (v: unknown): v is WeekShift => shift(v) && record(v) && id(v.masterId) && typeof v.dayOfWeek === 'number' && Number.isInteger(v.dayOfWeek) && v.dayOfWeek >= 0 && v.dayOfWeek <= 6
const dated = (v: unknown): v is DateShift => shift(v) && record(v) && id(v.masterId) && isSalonDate(v.date)
const array = <T>(validate: (v: unknown) => v is T) => (v: unknown): v is T[] => Array.isArray(v) && v.every(validate)
const empty = (v: unknown): v is null => v === null
const json = (method: string, payload: unknown): RequestInit => ({ method, headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(payload) })

/** Существующий staff API: ограниченные страницы, проверка runtime JSON и только явные записи изменений. */
export const staffApi = {
  masters: () => session.authorized('/masters', array(master)),
  services: () => session.authorized('/services', array(service)),
  bookings: (filters: BookingFilters, administrator: boolean) => {
    const params = new URLSearchParams({ date: filters.date, page: String(filters.page), pageSize: '20' })
    if (filters.status !== '') params.set('status', filters.status)
    if (administrator && filters.masterId) params.set('masterId', filters.masterId)
    return session.authorized(`/bookings?${params}`, page)
  },
  booking: (id: number) => session.authorized(`/bookings/${id}`, booking),
  changeStatus: (id: number, action: 'cancel' | 'complete') => session.authorized(`/bookings/${id}/${action}`, booking, { method: 'PATCH' }),
  saveMaster: (id: number | null, data: { firstName: string; lastName: string; description: string | null }) => session.authorized(`/masters${id === null ? '' : `/${id}`}`, master, json(id === null ? 'POST' : 'PUT', data)),
  saveService: (id: number | null, data: { name: string; description: string | null; durationMinutes: number; price: number }) => session.authorized(`/services${id === null ? '' : `/${id}`}`, service, json(id === null ? 'POST' : 'PUT', data)),
  deactivate: (kind: 'masters' | 'services', id: number) => session.authorized(`/${kind}/${id}`, empty, { method: 'DELETE' }),
  /** Активация меняет только активность выбранного элемента, сохраняя существующие связи. */
  activate: (kind: 'masters' | 'services', id: number) => session.authorized(`/${kind}/${id}/activate`, empty, { method: 'PATCH' }),
  /** Окончательное удаление услуги допускает только сервер; связи и история не удаляются автоматически. */
  deleteServicePermanently: (id: number) => session.authorized(`/services/${id}/permanent`, empty, { method: 'DELETE' }),
  assignments: (id: number) => session.authorized(`/masters/${id}/services`, array(service)),
  assign: (masterId: number, serviceId: number, assigned: boolean) => session.authorized(`/masters/${masterId}/services/${serviceId}`, empty, { method: assigned ? 'POST' : 'DELETE' }),
  week: (id: number) => session.authorized(`/masters/${id}/schedule`, array(week)),
  exceptions: (id: number) => session.authorized(`/masters/${id}/schedule-exceptions`, array(dated)),
  saveShift: (id: number, kind: 'schedule' | 'schedule-exceptions', key: string, data: Shift) => session.authorized(`/masters/${id}/${kind}/${encodeURIComponent(key)}`, empty, json('PUT', data)),
  deleteShift: (id: number, kind: 'schedule' | 'schedule-exceptions', key: string) => session.authorized(`/masters/${id}/${kind}/${encodeURIComponent(key)}`, empty, { method: 'DELETE' }),
}
export type StaffApi = typeof staffApi
