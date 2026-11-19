import { computed, onScopeDispose, reactive, ref, watch } from 'vue'
import { salonApi } from '../api/salon'
import { ApiError } from '../api/http'
import type { Availability, Booking, Master, SalonApi, SalonInfo, Service, Slot } from '../types/contracts'
import { isSalonDate, validateContacts } from '../utils/format'

/** Единственный сценарий записи: зависимые выборы, отмена устаревших ответов и безопасная отправка POST. */
export function useBooking(api: SalonApi = salonApi) {
  const services = ref<Service[]>([]), masters = ref<Master[]>([]), info = ref<SalonInfo | null>(null)
  const relations = ref<Record<number, number[]>>({})
  const serviceId = ref<number | null>(null), masterId = ref<number | null>(null), date = ref('')
  const selectedSlot = ref<Slot | null>(null), availability = ref<Availability | null>(null)
  const contacts = reactive({ name: '', phone: '' })
  const loading = ref(false), slotsLoading = ref(false), submitting = ref(false), reviewing = ref(false)
  const loadError = ref(''), slotsError = ref(''), submitError = ref(''), conflict = ref(''), uncertain = ref(false)
  const attempted = ref(false), created = ref<Booking | null>(null)
  let catalogController: AbortController | undefined, slotsController: AbortController | undefined
  let catalogVersion = 0, slotsVersion = 0, disposed = false
  const service = computed(() => services.value.find(item => item.id === serviceId.value) ?? null)
  const master = computed(() => masters.value.find(item => item.id === masterId.value) ?? null)
  const eligibleMasters = computed(() => masters.value.filter(item => serviceId.value !== null && relations.value[item.id]?.includes(serviceId.value)))
  const contactErrors = computed(() => validateContacts(contacts.name, contacts.phone))
  const validDate = computed(() => !!info.value && isSalonDate(date.value) && date.value >= info.value.today && date.value <= '9999-12-30')
  const ready = computed(() => !!service.value && !!master.value && !!selectedSlot.value && validDate.value && !slotsLoading.value)

  function clearConfirmation() { reviewing.value = false; created.value = null; submitError.value = '' }
  watch(serviceId, () => { masterId.value = null; clearConfirmation() }, { flush: 'sync' })
  // flush:sync немедленно инвалидирует старый запрос даже при нескольких изменениях за один Vue tick.
  watch([serviceId, masterId, date], () => { selectedSlot.value = null; clearConfirmation(); conflict.value = ''; void refreshSlots() }, { flush: 'sync' })
  watch([() => contacts.name, () => contacts.phone], () => { reviewing.value = false; submitError.value = '' })

  async function load() {
    if (submitting.value) return
    catalogController?.abort(); catalogController = new AbortController()
    const version = ++catalogVersion, signal = catalogController.signal
    loading.value = true; loadError.value = ''; serviceId.value = null
    services.value = []; masters.value = []; info.value = null
    try {
      const [salon, catalogue, employees] = await Promise.all([api.info(signal), api.services(signal), api.masters(signal)])
      const activeMasters = employees.filter(item => item.isActive)
      // У API пока нет обратного поиска «мастера услуги»: используем существующие публичные связи.
      const assignments = await Promise.all(activeMasters.map(async item => [item.id, (await api.masterServices(item.id, signal)).filter(value => value.isActive).map(value => value.id)] as const))
      if (disposed || version !== catalogVersion) return
      info.value = salon; services.value = catalogue.filter(item => item.isActive); masters.value = activeMasters
      relations.value = Object.fromEntries(assignments)
      if (!date.value || date.value < salon.today) date.value = salon.today
    } catch (error) {
      if (!disposed && version === catalogVersion && !signal.aborted) loadError.value = safeMessage(error)
    } finally { if (!disposed && version === catalogVersion) loading.value = false }
  }

  async function refreshSlots() {
    slotsController?.abort(); slotsController = new AbortController()
    const version = ++slotsVersion, signal = slotsController.signal
    availability.value = null; slotsError.value = ''; selectedSlot.value = null; slotsLoading.value = false
    reviewing.value = false
    if (!service.value || !master.value || !validDate.value) return
    const current = { masterId: master.value.id, serviceId: service.value.id, date: date.value }
    slotsLoading.value = true
    try {
      const result = await api.availability(current.masterId, current.serviceId, current.date, signal)
      if (disposed || version !== slotsVersion) return
      if (result.masterId !== current.masterId || result.serviceId !== current.serviceId || result.date !== current.date)
        throw new ApiError('protocol', 'Не удалось подтвердить выбранные дату и мастера. Обновите время.')
      availability.value = result
    } catch (error) {
      if (!disposed && version === slotsVersion && !signal.aborted) slotsError.value = safeMessage(error)
    } finally { if (!disposed && version === slotsVersion) slotsLoading.value = false }
  }

  function chooseService(id: number) { if (!submitting.value && !uncertain.value) serviceId.value = id }
  function chooseMaster(id: number) { if (!submitting.value && !uncertain.value && eligibleMasters.value.some(item => item.id === id)) masterId.value = id }
  function chooseSlot(slot: Slot) {
    if (!submitting.value && !uncertain.value && availability.value?.slots.some(item => item.startTime === slot.startTime && item.endTime === slot.endTime)) {
      selectedSlot.value = slot; clearConfirmation(); conflict.value = ''
    }
  }
  function review() {
    attempted.value = true
    if (ready.value && !contactErrors.value.name && !contactErrors.value.phone && !submitting.value && !uncertain.value) reviewing.value = true
  }
  async function submit() {
    // Флаг выставляется до await: двойной клик/Enter не может запустить второй POST.
    if (submitting.value || uncertain.value || !reviewing.value || !ready.value || contactErrors.value.name || contactErrors.value.phone) return
    const payload = { masterId: master.value!.id, serviceId: service.value!.id, date: date.value,
      startTime: selectedSlot.value!.startTime, clientName: contacts.name.trim(), clientPhone: contacts.phone.trim() }
    submitting.value = true; submitError.value = ''; conflict.value = ''
    try {
      const result = await api.book(payload)
      if (result.masterId !== payload.masterId || result.serviceId !== payload.serviceId || result.date !== payload.date || result.startTime !== payload.startTime)
        throw new ApiError('protocol', 'Не удалось проверить подтверждение записи.')
      created.value = result; reviewing.value = false
    } catch (error) {
      if (error instanceof ApiError && error.kind === 'http' && error.status === 409) {
        // Конфликт означает подтверждённый отказ: сбрасываем слот и перечитываем backend, оставляя контакты.
        conflict.value = 'Это время уже недоступно или график изменился. Выберите другое время из обновлённого списка.'
        selectedSlot.value = null; reviewing.value = false
        await refreshSlots()
      } else if (!(error instanceof ApiError) || error.kind !== 'http' || error.status >= 500) {
        // При обрыве после COMMIT или неверном успешном ответе исход неизвестен. Повтора POST нет.
        uncertain.value = true; reviewing.value = false
        submitError.value = 'Не удалось получить подтверждение. Запись могла быть создана. Уточните её статус у салона, прежде чем отправлять новую заявку.'
      } else submitError.value = safeMessage(error)
    } finally { submitting.value = false }
  }
  function startAgain() {
    if (submitting.value || uncertain.value) return
    created.value = null; reviewing.value = false; contacts.name = ''; contacts.phone = ''; attempted.value = false
    selectedSlot.value = null; serviceId.value = null; masterId.value = null; conflict.value = ''; submitError.value = ''
  }
  onScopeDispose(() => { disposed = true; ++catalogVersion; ++slotsVersion; catalogController?.abort(); slotsController?.abort() })
  return { services, masters, info, serviceId, masterId, date, service, master, eligibleMasters, selectedSlot, availability,
    contacts, contactErrors, attempted, loading, slotsLoading, submitting, reviewing, loadError, slotsError, submitError,
    conflict, uncertain, created, ready, validDate, load, refreshSlots, chooseService, chooseMaster, chooseSlot, review, submit, startAgain }
}
function safeMessage(error: unknown): string { return error instanceof ApiError ? error.message : 'Не удалось загрузить данные. Попробуйте ещё раз.' }
