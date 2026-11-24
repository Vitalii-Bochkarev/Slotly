<script setup lang="ts">
import { onMounted, ref, watch } from 'vue'
import { staffApi } from '../api/staff'
import { salonApi } from '../api/salon'
import { ApiError } from '../api/http'
import type { Master } from '../types/contracts'
import type { DateShift, Shift, WeekShift } from '../types/staff'
import { emptyShift, weekDays } from '../utils/schedule'
import { formatDate, formatTime, isSalonDate } from '../utils/format'
import ShiftEditor from '../components/staff/ShiftEditor.vue'
import ConfirmAction from '../components/staff/ConfirmAction.vue'
const masters = ref<Master[]>([]), masterId = ref(''), week = ref<WeekShift[]>([]), exceptions = ref<DateShift[]>([])
const zone = ref(''), date = ref(''), loading = ref(false), busy = ref(false), error = ref(''), initError = ref(''), success = ref('')
const editing = ref<{ kind: 'schedule' | 'schedule-exceptions'; key: string; value: Shift; title: string } | null>(null)
const removing = ref<{ kind: 'schedule' | 'schedule-exceptions'; key: string; title: string } | null>(null)
let sequence = 0
const active = () => masters.value.find(m => m.id === Number(masterId.value))?.isActive === true
const summary = (shift: Shift | undefined) => !shift ? 'Не задано · нет смены' : !shift.isWorkingDay ? 'Выходной' : `${formatTime(shift.startTime ?? '')}–${formatTime(shift.endTime ?? '')}${shift.endDayOffset === 1 ? ' (+1 день)' : ''}${shift.breakStartTime ? ` · перерыв ${formatTime(shift.breakStartTime)}–${formatTime(shift.breakEndTime ?? '')}` : ''}`
async function initialize() {
  initError.value = ''; loading.value = true
  try { const [people, info] = await Promise.all([staffApi.masters(), salonApi.info(new AbortController().signal)]); masters.value = people; zone.value = info.timeZoneId; date.value = info.today }
  catch (e) { initError.value = e instanceof ApiError ? e.message : 'Не удалось загрузить данные салона.' }
  finally { loading.value = false }
}
async function load() {
  const current = ++sequence, id = Number(masterId.value)
  week.value = []; exceptions.value = []; editing.value = null; error.value = ''
  if (!id) return
  loading.value = true
  try { const [w, e] = await Promise.all([staffApi.week(id), staffApi.exceptions(id)]); if (current === sequence) { week.value = w; exceptions.value = e } }
  catch (e) { if (current === sequence) error.value = e instanceof ApiError ? e.message : 'Не удалось загрузить расписание.' }
  finally { if (current === sequence) loading.value = false }
}
function editDay(id: number, name: string) { editing.value = { kind: 'schedule', key: String(id), value: { ...(week.value.find(s => s.dayOfWeek === id) ?? emptyShift()) }, title: name }; success.value = '' }
function editDate(value: string) {
  if (!isSalonDate(value)) { error.value = 'Выберите корректную дату.'; return }
  editing.value = { kind: 'schedule-exceptions', key: value, value: { ...(exceptions.value.find(s => s.date === value) ?? emptyShift()) }, title: formatDate(value) }; success.value = ''
}
async function save(shift: Shift) {
  if (!editing.value || busy.value) return
  busy.value = true; error.value = ''; success.value = ''
  try { await staffApi.saveShift(Number(masterId.value), editing.value.kind, editing.value.key, shift); await load(); success.value = 'Расписание сохранено. Существующие записи не изменены.' }
  catch (e) { error.value = e instanceof ApiError ? e.message : 'Не удалось сохранить расписание.' }
  finally { busy.value = false }
}
async function remove() {
  if (!removing.value || busy.value) return
  busy.value = true; error.value = ''; success.value = ''
  try { await staffApi.deleteShift(Number(masterId.value), removing.value.kind, removing.value.key); await load(); success.value = 'Удалено. Существующие записи не изменены.' }
  catch (e) { error.value = e instanceof ApiError ? e.message : 'Не удалось удалить расписание.' }
  finally { busy.value = false; removing.value = null }
}
watch(masterId, () => { success.value = ''; void load() })
onMounted(initialize)
</script>
<template><section><h2>Расписания мастеров</h2><p>Календарные даты и часы салона · {{ zone || 'загружаем часовой пояс' }}. Смена относится к дню начала. Исключение заменяет всю смену выбранной даты.</p><p class="notice warning">Изменения используются при расчёте доступности для новых записей. Существующие бронирования сохраняются без отмены и переноса.</p>
  <div v-if="initError" class="notice error" role="alert">{{ initError }} <button @click="initialize">Повторить</button></div>
  <label>Мастер<select v-model="masterId" :disabled="busy || loading"><option value="">Выберите мастера</option><option v-for="m in masters" :key="m.id" :value="String(m.id)">{{ m.firstName }} {{ m.lastName }} {{ m.isActive ? '' : '(неактивен)' }}</option></select></label>
  <p v-if="!loading && !initError && !masters.length" role="status">Мастеров пока нет. Сначала добавьте мастера в справочник.</p><p v-if="loading" role="status">Загружаем расписание…</p>
  <div v-if="error" class="notice error" role="alert">{{ error }} <button :disabled="busy" @click="load">Обновить расписание</button></div><p v-if="success" role="status">{{ success }}</p>
  <template v-if="masterId && !loading && !error"><p v-if="!active()">Расписание неактивного мастера доступно только для просмотра.</p><h3>Недельное расписание</h3><div class="staff-records"><article v-for="day in weekDays" :key="day.id" class="staff-card"><h4>{{ day.name }}</h4><p>{{ summary(week.find(s => s.dayOfWeek === day.id)) }}</p><div v-if="active()" class="staff-actions"><button class="secondary-button" :disabled="busy" @click="editDay(day.id, day.name)">Изменить</button><button v-if="week.some(s => s.dayOfWeek === day.id)" class="secondary-button" :disabled="busy" @click="removing = { kind: 'schedule', key: String(day.id), title: day.name }">Удалить смену</button></div></article></div>
    <h3>Исключения по датам</h3><div v-if="active()" class="staff-filters"><label><span class="staff-field-label">Дата исключения</span><input v-model="date" type="date" :disabled="busy" /></label><div class="staff-filter-action"><button class="secondary-button" :disabled="busy || !date" @click="editDate(date)">Добавить или изменить</button></div></div>
    <p v-if="!exceptions.length" role="status">Исключений пока нет.</p><div class="staff-records"><article v-for="exception in exceptions" :key="exception.date" class="staff-card"><h4>{{ formatDate(exception.date) }}</h4><p>{{ summary(exception) }}</p><div v-if="active()" class="staff-actions"><button class="secondary-button" :disabled="busy" @click="editDate(exception.date)">Изменить</button><button class="secondary-button" :disabled="busy" @click="removing = { kind: 'schedule-exceptions', key: exception.date, title: formatDate(exception.date) }">Удалить исключение</button></div></article></div>
  </template>
  <template v-if="editing"><h3>{{ editing.title }}</h3><ShiftEditor :key="`${masterId}/${editing.kind}/${editing.key}`" :initial="editing.value" :busy="busy" @save="save" @close="editing = null" /></template>
  <ConfirmAction v-if="removing" title="Удалить настройку расписания?" :busy="busy" @close="removing = null" @confirm="remove"><p>{{ removing.title }}. {{ removing.kind === 'schedule' ? 'В этот день недели не будет смены, если её не задаёт исключение.' : 'Снова будет действовать недельное расписание.' }} Существующие записи сохраняются.</p></ConfirmAction>
</section></template>
