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
      <div v-else class="staff-records"><article v-for="booking in list.rows" :key="booking.id" class="staff-card">
        <div class="record-heading"><h3>{{ formatTime(booking.startTime) }}–{{ formatTime(booking.endTime) }}</h3><span class="staff-status">{{ labels[booking.status] }}</span></div>
        <p>{{ formatDate(booking.date) }} · {{ masterName(booking.masterId) }}</p><p><strong>{{ serviceName(booking.serviceId) }}</strong></p>
        <p>{{ booking.clientName }} · <a :href="`tel:${booking.clientPhone.replace(/[^+0-9]/g, '')}`">{{ booking.clientPhone }}</a></p>
        <div class="staff-actions"><button class="secondary-button" @click="list.selected = booking">Подробнее · №{{ booking.id }}</button>
          <template v-if="booking.status === 0"><button class="secondary-button" :disabled="list.busy" @click="pending = { action: 'cancel', booking }">Отменить запись</button><button v-if="administrator" class="primary-button" :disabled="list.busy" @click="pending = { action: 'complete', booking }">Завершить</button></template>
        </div>
      </article></div>
      <div class="staff-actions" v-if="!list.loading && !list.error"><button class="secondary-button" :disabled="list.page <= 1 || list.busy" @click="list.changePage(list.page - 1)">Назад</button><span>Страница {{ list.page }} из {{ list.pages }} · всего {{ list.total }}</span><button class="secondary-button" :disabled="list.page >= list.pages || list.busy" @click="list.changePage(list.page + 1)">Далее</button></div>
      <section v-if="list.selected" class="staff-card" aria-label="Подробности записи"><h3>Запись №{{ list.selected.id }}</h3><dl><dt>Клиент</dt><dd>{{ list.selected.clientName }}</dd><dt>Телефон</dt><dd>{{ list.selected.clientPhone }}</dd><dt>Визит</dt><dd>{{ formatDate(list.selected.date) }}, {{ formatTime(list.selected.startTime) }}–{{ formatTime(list.selected.endTime) }} · {{ zone }}</dd><dt>Мастер</dt><dd>{{ masterName(list.selected.masterId) }}</dd><dt>Услуга</dt><dd>{{ serviceName(list.selected.serviceId) }}</dd><dt>Статус</dt><dd>{{ labels[list.selected.status] }}</dd></dl><button class="secondary-button" @click="list.selected = null">Закрыть подробности</button></section>
    </template>
    <ConfirmAction v-if="pending" :title="pending.action === 'cancel' ? 'Отменить запись?' : 'Завершить запись?'" :busy="list.busy" @close="pending = null" @confirm="confirm"><p>№{{ pending.booking.id }} · {{ formatDate(pending.booking.date) }} {{ formatTime(pending.booking.startTime) }} · {{ pending.booking.clientName }} · {{ serviceName(pending.booking.serviceId) }} · {{ masterName(pending.booking.masterId) }}</p></ConfirmAction>
  </section>
</template>
