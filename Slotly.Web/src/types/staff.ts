import type { Booking } from './contracts'

/** Роль и связь приходят из /auth/me, а не извлекаются из непроверенного JWT. */
export interface StaffUser { id: number; login: string; role: 'Administrator' | 'Master'; isActive: boolean; masterId: number | null; createdAtUtc: string }
export interface LoginResult { accessToken: string; tokenType: 'Bearer'; expiresAtUtc: string; user: StaffUser }
export type BookingStatus = 0 | 1 | 2
export interface BookingItem { id: number; masterId: number; serviceId: number; date: string; startTime: string; endTime: string; status: BookingStatus }
export interface BookingPage { page: number; pageSize: number; totalCount: number; items: BookingItem[] }
/** Параметры ровно одной страницы; masterId используется только администратором. */
export interface BookingFilters { date: string; status: string; masterId: string; page: number }
export interface Shift { isWorkingDay: boolean; startTime: string | null; endTime: string | null; endDayOffset: number | null; breakStartTime: string | null; breakEndTime: string | null }
export interface WeekShift extends Shift { masterId: number; dayOfWeek: number }
export interface DateShift extends Shift { masterId: number; date: string }
export type StaffBooking = Booking & { status: BookingStatus }
