<script setup lang="ts">
import { computed, onMounted, reactive, ref } from 'vue'
import { session } from '../auth/session'
import { salonApi } from '../api/salon'
import { staffApi } from '../api/staff'
import { ApiError } from '../api/http'
import { useAppointments } from '../composables/useAppointments'
import { formatDate, formatTime } from '../utils/format'
import type { Master, Service } from '../types/contracts'
import type { StaffBooking } from '../types/staff'
import ConfirmAction from '../components/staff/ConfirmAction.vue'
const administrator = session.user.value?.role === 'Administrator'
const list = reactive(useAppointments(administrator))
const masters = ref<Master[]>([]), services = ref<Service[]>([]), zone = ref(''), initError = ref(''), initializing = ref(false)
const pending = ref<{ action: 'cancel' | 'complete'; booking: StaffBooking } | null>(null)
const labels = ['Подтверждена', 'Отменена', 'Завершена']
const brokenLink = computed(() => !administrator && session.user.value?.masterId == null)
const masterName = (id: number) => { const m = masters.value.find(m => m.id === id); return m ? `${m.firstName} ${m.lastName}` : `Мастер №${id}` }
const serviceName = (id: number) => services.value.find(s => s.id === id)?.name ?? `Услуга №${id}`
type BookingCardData = StaffBooking & { comment?: string | null; createdAtUtc?: string | null }
const bookingComment = (booking: BookingCardData) => booking.comment?.trim()
const creationDateFormatter = computed(() => new Intl.DateTimeFormat('ru-RU', {
  dateStyle: 'medium', timeStyle: 'short', timeZone: zone.value,
}))
function bookingCreationLabel(booking: BookingCardData) {
  if (!booking.createdAtUtc) return ''
  const timestamp = new Date(booking.createdAtUtc)
  return Number.isNaN(timestamp.getTime()) ? '' : creationDateFormatter.value.format(timestamp)
}
async function initialize() {
  if (initializing.value || brokenLink.value) return
  initializing.value = true; initError.value = ''
  try {
    const [info, people, catalog] = await Promise.all([salonApi.info(new AbortController().signal), staffApi.masters(), staffApi.services()])
    masters.value = people; services.value = catalog; zone.value = info.timeZoneId; list.today = info.today
    if (list.date) await list.load(); else list.date = info.today
  } catch (e) { initError.value = e instanceof ApiError ? e.message : 'Не удалось загрузить данные салона.' }
  finally { initializing.value = false }
}
async function confirm() { if (!pending.value) return; await list.change(pending.value.action, pending.value.booking); pending.value = null }
onMounted(initialize)
</script>
<template>
  <section><h2>{{ administrator ? 'Записи' : 'Мои записи' }}</h2>
    <p v-if="brokenLink" class="notice error" role="alert">У учётной записи нет корректной привязки к мастеру. Обратитесь к администратору.</p>
    <p v-else-if="initializing" role="status">Загружаем данные салона…</p>
    <div v-else-if="initError" class="notice error" role="alert">{{ initError }} <button @click="initialize">Повторить</button></div>
    <template v-else-if="zone">
      <p>Дата и время салона · {{ zone }}</p>
      <div class="staff-card staff-filters"><label><span class="staff-field-label">Дата</span><input v-model="list.date" type="date" required :disabled="list.busy" /></label>
        <label v-if="administrator"><span class="staff-field-label">Мастер</span><select v-model="list.masterId" :disabled="list.busy"><option value="">Все мастера</option><option v-for="m in masters" :key="m.id" :value="String(m.id)">{{ m.firstName }} {{ m.lastName }}</option></select></label>
        <label><span class="staff-field-label">Статус</span><select v-model="list.status" :disabled="list.busy"><option value="">Все статусы</option><option v-for="(label, index) in labels" :key="index" :value="String(index)">{{ label }}</option></select></label>
        <div class="staff-filter-action"><button class="secondary-button" :disabled="list.busy" @click="list.reset">Сбросить</button></div><div class="staff-filter-action"><button class="secondary-button" :disabled="list.loading || list.busy" @click="list.load">Обновить</button></div>
      </div>
      <p v-if="list.actionError" class="notice error" role="alert">{{ list.actionError }}</p>
      <p v-if="list.loading" role="status">Загружаем записи…</p>
      <div v-else-if="list.error" class="notice error" role="alert">{{ list.error }} <button @click="list.load">Повторить</button></div>
      <p v-else-if="!list.rows.length" class="staff-card" role="status">На выбранную дату с этими фильтрами записей нет.</p>
      <div v-else class="staff-records">
        <article v-for="booking in list.rows" :key="booking.id" class="staff-card booking-card">
          <div class="record-heading booking-card-heading">
            <h3>{{ formatDate(booking.date) }}, <span class="booking-card-hours">{{ formatTime(booking.startTime) }}–{{ formatTime(booking.endTime) }}</span></h3>
            <span class="staff-status">{{ labels[booking.status] }}</span>
          </div>
          <div class="booking-card-service">
            <p><strong>{{ serviceName(booking.serviceId) }}</strong></p>
            <p>{{ masterName(booking.masterId) }}</p>
          </div>
          <dl class="booking-card-contact">
            <dt>Клиент</dt>
            <dd>{{ booking.clientName }} · <a :href="`tel:${booking.clientPhone.replace(/[^+0-9]/g, '')}`">{{ booking.clientPhone }}</a></dd>
            <template v-if="bookingComment(booking)">
              <dt>Комментарий</dt>
              <dd class="booking-card-comment">{{ bookingComment(booking) }}</dd>
            </template>
          </dl>
          <p class="booking-card-meta">
            <span>Запись №{{ booking.id }}</span>
            <span v-if="bookingCreationLabel(booking)">Создана {{ bookingCreationLabel(booking) }}</span>
          </p>
          <div v-if="booking.status === 0" class="staff-actions">
            <button type="button" class="secondary-button" :disabled="list.busy" @click="pending = { action: 'cancel', booking }">Отменить запись</button>
            <button v-if="administrator" type="button" class="primary-button" :disabled="list.busy" @click="pending = { action: 'complete', booking }">Завершить</button>
          </div>
        </article>
      </div>
      <div class="staff-actions" v-if="!list.loading && !list.error"><button class="secondary-button" :disabled="list.page <= 1 || list.busy" @click="list.changePage(list.page - 1)">Назад</button><span>Страница {{ list.page }} из {{ list.pages }} · всего {{ list.total }}</span><button class="secondary-button" :disabled="list.page >= list.pages || list.busy" @click="list.changePage(list.page + 1)">Далее</button></div>
    </template>
    <ConfirmAction v-if="pending" :title="pending.action === 'cancel' ? 'Отменить запись?' : 'Завершить запись?'" :busy="list.busy" @close="pending = null" @confirm="confirm"><p>№{{ pending.booking.id }} · {{ formatDate(pending.booking.date) }} {{ formatTime(pending.booking.startTime) }} · {{ pending.booking.clientName }} · {{ serviceName(pending.booking.serviceId) }} · {{ masterName(pending.booking.masterId) }}</p></ConfirmAction>
  </section>
</template>

<style scoped>
.staff-card.booking-card {
  display: flex;
  flex-direction: column;
  gap: .625rem;
  padding: clamp(.875rem, 3vw, 1.25rem);
  min-width: 0;
  overflow-wrap: anywhere;
}
.booking-card-heading { flex-wrap: wrap; gap: .5rem 1rem; }
.booking-card-heading h3 { margin: 0; }
.booking-card-hours { white-space: nowrap; }
.booking-card-service { display: grid; gap: .125rem; }
.booking-card .booking-card-service p { margin: 0; }
.booking-card > .booking-card-contact,
.booking-card > .booking-card-meta,
.booking-card > .staff-actions { margin: 0; }
.booking-card-contact dt { font-size: .875rem; }
.booking-card-contact dt:not(:first-child) { margin-top: .5rem; }
.booking-card-contact dd { margin: .125rem 0 0; }
.booking-card-comment { white-space: pre-wrap; }
.booking-card-meta { display: flex; flex-wrap: wrap; gap: .25rem .75rem; font-size: .875rem; }
</style>
