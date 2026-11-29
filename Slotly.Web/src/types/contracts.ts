/** Услуга публичного API: цена и длительность не переопределяются связью с мастером. */
export interface Service { id: number; name: string; description: string | null; durationMinutes: number; price: number; isActive: boolean }
/** Карточка сотрудника, без данных учётной записи. */
export interface Master { id: number; firstName: string; lastName: string; description: string | null; isActive: boolean }
/** Метаданные единственного салона; today — календарная дата именно в его часовом поясе. */
export interface SalonInfo { timeZoneId: string; today: string }
/** TimeOnly сохраняется строкой целиком; в API у него нет смещения UTC. */
export interface Slot { startTime: string; endTime: string }
/** Готовые интервалы рассчитывает исключительно backend. */
export interface Availability { date: string; masterId: number; serviceId: number; durationMinutes: number; slots: Slot[] }
/** Только поля существующего BookingRequest; JWT публичной записи не нужен. */
export interface BookingRequest { masterId: number; serviceId: number; clientName: string; clientPhone: string; date: string; startTime: string }
/** Ответ созданной записи используется напрямую, без перехода на защищённый Location. */
export interface Booking extends BookingRequest { id: number; endTime: string; status: number; createdAtUtc: string; telegramLink?: string }
/** Зависимость сценария позволяет тестировать реальные переходы без записи в пользовательскую БД. */
export interface SalonApi {
  info(signal: AbortSignal): Promise<SalonInfo>
  services(signal: AbortSignal): Promise<Service[]>
  masters(signal: AbortSignal): Promise<Master[]>
  masterServices(id: number, signal: AbortSignal): Promise<Service[]>
  availability(masterId: number, serviceId: number, date: string, signal: AbortSignal): Promise<Availability>
  book(request: BookingRequest): Promise<Booking>
}
