import { computed, onScopeDispose, ref, watch } from 'vue'
import { staffApi, type StaffApi } from '../api/staff'
import { ApiError } from '../api/http'
import type { StaffBooking } from '../types/staff'
import { isSalonDate } from '../utils/format'

/** Одна страница записей. Счётчик защищает от поздних ответов даже без поддержки abort транспортом. */
export function useAppointments(administrator: boolean, api: StaffApi = staffApi) {
  const date = ref(''), today = ref(''), status = ref(''), masterId = ref(''), page = ref(1)
  const rows = ref<StaffBooking[]>([]), total = ref(0), loading = ref(false), error = ref(''), actionError = ref(''), busy = ref(false)
  const selected = ref<StaffBooking | null>(null)
  let sequence = 0, disposed = false
  onScopeDispose(() => { disposed = true; sequence++ })
  async function load() {
    const request = ++sequence
    rows.value = []; selected.value = null; total.value = 0; error.value = ''
    if (!isSalonDate(date.value)) { error.value = 'Выберите корректную дату салона.'; loading.value = false; return }
    loading.value = true
    try {
      const filters = { date: date.value, status: status.value, masterId: masterId.value, page: page.value }
      const result = await api.bookings(filters, administrator)
      // Старый ответ не должен запускать ещё и запросы контактов после смены фильтра или ухода со страницы.
      if (request !== sequence || disposed) return
      const lastPage = Math.max(1, Math.ceil(result.totalCount / result.pageSize))
      if (filters.page > lastPage) {
        // После отмены последней записи страницы (или чужого изменения) сохраняем фильтры,
        // но возвращаемся на существующую страницу вместо ложного «записей нет / 2 из 1».
        page.value = lastPage
        await load()
        return
      }
      // В списке API намеренно нет контактов: читаем только защищённые детали максимум 20 записей.
      const details = await Promise.all(result.items.map(item => api.booking(item.id)))
      if (request !== sequence || disposed) return
      rows.value = details.sort((a, b) => a.startTime.localeCompare(b.startTime) || a.id - b.id); total.value = result.totalCount
    } catch (e) { if (request === sequence) error.value = e instanceof ApiError ? e.message : 'Не удалось загрузить записи.' }
    finally { if (request === sequence) loading.value = false }
  }
  watch([date, status, masterId], () => { page.value = 1; void load() }, { flush: 'sync' })
  function changePage(value: number) { page.value = value; void load() }
  function reset() { status.value = ''; masterId.value = ''; date.value = today.value; page.value = 1; void load() }
  async function change(action: 'cancel' | 'complete', booking: StaffBooking) {
    if (busy.value || (!administrator && action === 'complete') || booking.status !== 0) return
    busy.value = true; actionError.value = ''
    try { await api.changeStatus(booking.id, action) }
    catch (e) { actionError.value = e instanceof ApiError ? e.message : 'Не удалось изменить запись. Проверьте актуальное состояние.' }
    finally { await load(); busy.value = false }
  }
  return { date, today, status, masterId, page, rows, total, loading, error, actionError, busy, selected,
    pages: computed(() => Math.max(1, Math.ceil(total.value / 20))), load, reset, changePage, change }
}
