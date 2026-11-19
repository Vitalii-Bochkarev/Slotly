import type { Availability, Booking, Master, SalonApi, SalonInfo, Service, Slot } from '../types/contracts'
import { record, request } from './http'
import { isSalonDate } from '../utils/format'

const integer = (v: unknown): v is number => Number.isInteger(v) && typeof v === 'number' && v > 0
const text = (v: unknown): v is string => typeof v === 'string'
const optionalText = (v: unknown) => v === null || text(v)
const date = isSalonDate
const time = (v: unknown): v is string => text(v) && /^(?:[01]\d|2[0-3]):[0-5]\d(?::[0-5]\d(?:\.\d{1,7})?)?$/.test(v)
const service = (v: unknown): v is Service => record(v) && integer(v.id) && text(v.name) && optionalText(v.description)
  && integer(v.durationMinutes) && typeof v.price === 'number' && Number.isFinite(v.price) && v.price >= 0 && typeof v.isActive === 'boolean'
const master = (v: unknown): v is Master => record(v) && integer(v.id) && text(v.firstName) && text(v.lastName)
  && optionalText(v.description) && typeof v.isActive === 'boolean'
const slot = (v: unknown): v is Slot => record(v) && time(v.startTime) && time(v.endTime) && v.startTime < v.endTime
const availability = (v: unknown): v is Availability => record(v) && date(v.date) && integer(v.masterId) && integer(v.serviceId)
  && integer(v.durationMinutes) && Array.isArray(v.slots) && v.slots.every(slot)
const booking = (v: unknown): v is Booking => record(v) && integer(v.id) && integer(v.masterId) && integer(v.serviceId)
  && text(v.clientName) && text(v.clientPhone) && date(v.date) && time(v.startTime) && time(v.endTime)
  && v.status === 0 && text(v.createdAtUtc) && Number.isFinite(Date.parse(v.createdAtUtc))
const info = (v: unknown): v is SalonInfo => {
  if (!record(v) || !text(v.timeZoneId) || !date(v.today)) return false
  try { new Intl.DateTimeFormat('ru-RU', { timeZone: v.timeZoneId }).format(); return true } catch { return false }
}

/** Публичные операции текущего API. Каталоги непагинированные; связь не содержит своей цены/длительности. */
export const salonApi: SalonApi = {
  info: signal => request('/salon/info', info, { signal }),
  services: signal => request('/services', (v): v is Service[] => Array.isArray(v) && v.every(service), { signal }),
  masters: signal => request('/masters', (v): v is Master[] => Array.isArray(v) && v.every(master), { signal }),
  masterServices: (id, signal) => request(`/masters/${id}/services`, (v): v is Service[] => Array.isArray(v) && v.every(service), { signal }),
  availability: (masterId, serviceId, value, signal) => request(`/availability?${new URLSearchParams({ masterId: String(masterId), serviceId: String(serviceId), date: value })}`, availability, { signal }),
  book: payload => request('/bookings', booking, { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(payload) }),
}
