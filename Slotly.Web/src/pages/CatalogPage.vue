<script setup lang="ts">
import { computed, onMounted, reactive, ref } from 'vue'
import { staffApi } from '../api/staff'
import { ApiError } from '../api/http'
import type { Master, Service } from '../types/contracts'
import ConfirmAction from '../components/staff/ConfirmAction.vue'
import FieldErrors from '../components/staff/FieldErrors.vue'
import MasterAssignments from '../components/staff/MasterAssignments.vue'
const props = defineProps<{ kind: 'masters' | 'services' }>()
const masters = ref<Master[]>([]), services = ref<Service[]>([]), loading = ref(false), busy = ref(false), error = ref(''), formError = ref(''), success = ref('')
const editing = ref(false), id = ref<number | null>(null), assignedMaster = ref<Master | null>(null), pending = ref<{ action: 'activate' | 'deactivate' | 'permanent'; item: Master | Service } | null>(null)
const form = reactive({ firstName: '', lastName: '', name: '', description: '', durationMinutes: 60, price: 0 })
const fields = ref<Record<string, string>>({})
// Маленькие справочники уже загружены целиком: смена фильтра не делает дополнительных запросов.
const activity = ref<'active' | 'inactive' | 'all'>('active')
const matchesActivity = (active: boolean) => activity.value === 'all' || active === (activity.value === 'active')
const visibleMasters = computed(() => masters.value.filter(m => matchesActivity(m.isActive)))
const visibleServices = computed(() => services.value.filter(s => matchesActivity(s.isActive)))
const confirmationTitle = computed(() => pending.value?.action === 'permanent' ? 'Удалить услугу навсегда?' : pending.value?.action === 'activate' ? 'Активировать?' : 'Деактивировать?')

async function load() {
  loading.value = true; error.value = ''
  try { if (props.kind === 'masters') masters.value = await staffApi.masters(); else services.value = await staffApi.services() }
  catch (e) { error.value = e instanceof ApiError ? e.message : 'Не удалось загрузить справочник.' }
  finally { loading.value = false }
}
function edit(value?: Master | Service) {
  id.value = value?.id ?? null; editing.value = true; formError.value = ''; fields.value = {}; success.value = ''
  Object.assign(form, { firstName: '', lastName: '', name: '', description: '', durationMinutes: 60, price: 0 }, value, { description: value?.description ?? '' })
}
async function save() {
  if (busy.value) return
  fields.value = {}; formError.value = ''; success.value = ''
  if (props.kind === 'masters') {
    if (form.firstName.trim().length < 2) fields.value.FirstName = 'Введите минимум 2 символа.'
    if (form.lastName.trim().length < 2) fields.value.LastName = 'Введите минимум 2 символа.'
  } else {
    if (form.name.trim().length < 2) fields.value.Name = 'Введите минимум 2 символа.'
    if (!Number.isInteger(form.durationMinutes) || form.durationMinutes <= 0) fields.value.DurationMinutes = 'Введите целое число минут больше нуля.'
    if (!Number.isFinite(form.price) || form.price < 0 || form.price > 9999999999.99) fields.value.Price = 'Цена от 0 до 9 999 999 999,99.'
  }
  if (Object.keys(fields.value).length) return
  busy.value = true
  try {
    if (props.kind === 'masters') await staffApi.saveMaster(id.value, { firstName: form.firstName, lastName: form.lastName, description: form.description || null })
    else await staffApi.saveService(id.value, { name: form.name, description: form.description || null, durationMinutes: form.durationMinutes, price: form.price })
    editing.value = false; success.value = 'Сохранено.'; await load()
  } catch (e) { if (e instanceof ApiError) { formError.value = e.message; fields.value = e.fields } else formError.value = 'Не удалось сохранить данные.' }
  finally { busy.value = false }
}
async function changeState() {
  const operation = pending.value
  if (!operation || busy.value) return
  busy.value = true; error.value = ''; success.value = ''
  try {
    if (operation.action === 'activate') await staffApi.activate(props.kind, operation.item.id)
    else if (operation.action === 'permanent') await staffApi.deleteServicePermanently(operation.item.id)
    else await staffApi.deactivate(props.kind, operation.item.id)
    success.value = operation.action === 'activate' ? 'Активировано. Прежние связи сохранены.'
      : operation.action === 'permanent' ? 'Услуга удалена навсегда.' : 'Деактивировано. Существующие записи и связи сохранены.'
    assignedMaster.value = null
    if (operation.action === 'permanent' && id.value === operation.item.id) editing.value = false
    // Фильтр остаётся прежним: изменённый элемент может закономерно исчезнуть из выборки.
    await load()
  } catch (e) { error.value = e instanceof ApiError ? e.message : 'Не удалось выполнить действие.' }
  finally { busy.value = false; pending.value = null }
}
onMounted(load)
</script>
<template><section><div class="record-heading"><h2>{{ kind === 'masters' ? 'Мастера' : 'Услуги' }}</h2><button class="primary-button" :disabled="busy" @click="edit()">{{ kind === 'masters' ? 'Добавить мастера' : 'Добавить услугу' }}</button></div>
  <div class="staff-card staff-filters"><label><span class="staff-field-label">Показывать</span><select v-model="activity" :disabled="busy"><option value="active">Активные</option><option value="inactive">Неактивные</option><option value="all">Все</option></select></label></div>
  <p>Деактивация сохраняет историю и связи. Неактивные элементы можно активировать снова.</p><p v-if="kind === 'services'">Удалить навсегда можно только неактивную услугу без записей и назначений.</p><p v-if="success" role="status">{{ success }}</p>
  <p v-if="loading" role="status">Загружаем справочник…</p><div v-if="error" class="notice error" role="alert">{{ error }} <button :disabled="busy" @click="load">Повторить</button></div>
  <form v-if="editing" class="staff-card staff-form" @submit.prevent="save"><h3>{{ id === null ? 'Создание' : `Редактирование №${id}` }}</h3><fieldset :disabled="busy">
    <template v-if="kind === 'masters'"><label>Имя<input v-model="form.firstName" required minlength="2" :aria-invalid="!!fields.FirstName" /><FieldErrors :errors="fields" field="FirstName" /></label><label>Фамилия<input v-model="form.lastName" required minlength="2" :aria-invalid="!!fields.LastName" /><FieldErrors :errors="fields" field="LastName" /></label></template>
    <template v-else><label>Название<input v-model="form.name" required minlength="2" :aria-invalid="!!fields.Name" /><FieldErrors :errors="fields" field="Name" /></label><label>Длительность, минут<input v-model.number="form.durationMinutes" type="number" min="1" step="1" required :aria-invalid="!!fields.DurationMinutes" /><FieldErrors :errors="fields" field="DurationMinutes" /></label><label>Цена по каталогу<input v-model.number="form.price" type="number" min="0" max="9999999999.99" step="0.01" required :aria-invalid="!!fields.Price" /><FieldErrors :errors="fields" field="Price" /></label></template>
    <label>Описание<textarea v-model="form.description" rows="3" /><FieldErrors :errors="fields" field="Description" /></label></fieldset>
    <p v-if="formError" class="notice error" role="alert">{{ formError }}</p><div class="staff-actions"><button class="primary-button" :disabled="busy">{{ busy ? 'Сохраняем…' : 'Сохранить' }}</button><button type="button" class="secondary-button" :disabled="busy" @click="editing = false">Закрыть форму</button></div>
  </form>
  <div v-if="!loading" class="staff-records">
    <template v-if="kind === 'masters'"><p v-if="!visibleMasters.length" role="status">Нет мастеров с выбранной активностью.</p><article v-for="master in visibleMasters" :key="master.id" class="staff-card"><h3>{{ master.firstName }} {{ master.lastName }}</h3><p v-if="master.description">{{ master.description }}</p><p>{{ master.isActive ? 'Активен' : 'Неактивен' }}</p><div class="staff-actions"><button class="secondary-button" :disabled="busy" @click="edit(master)">Редактировать</button><button class="secondary-button" :disabled="busy" @click="assignedMaster = master">Услуги мастера</button><button v-if="master.isActive" class="secondary-button" :disabled="busy" @click="pending = { action: 'deactivate', item: master }">Деактивировать</button><button v-else class="secondary-button" :disabled="busy" @click="pending = { action: 'activate', item: master }">Активировать</button></div></article></template>
    <template v-else><p v-if="!visibleServices.length" role="status">Нет услуг с выбранной активностью.</p><article v-for="service in visibleServices" :key="service.id" class="staff-card"><h3>{{ service.name }}</h3><p v-if="service.description">{{ service.description }}</p><p>{{ service.durationMinutes }} мин · {{ service.price.toLocaleString('ru-RU', { minimumFractionDigits: 2 }) }} · {{ service.isActive ? 'Активна' : 'Неактивна' }}</p><div class="staff-actions"><button class="secondary-button" :disabled="busy" @click="edit(service)">Редактировать</button><button v-if="service.isActive" class="secondary-button" :disabled="busy" @click="pending = { action: 'deactivate', item: service }">Деактивировать</button><template v-else><button class="secondary-button" :disabled="busy" @click="pending = { action: 'activate', item: service }">Активировать</button><button class="secondary-button" :disabled="busy" @click="pending = { action: 'permanent', item: service }">Удалить навсегда</button></template></div></article></template>
  </div>
  <template v-if="assignedMaster"><h3>{{ assignedMaster.firstName }} {{ assignedMaster.lastName }}</h3><MasterAssignments :key="assignedMaster.id" :master-id="assignedMaster.id" :active="assignedMaster.isActive" /><button class="secondary-button" @click="assignedMaster = null">Закрыть назначения</button></template>
  <ConfirmAction v-if="pending" :title="confirmationTitle" :busy="busy" @close="pending = null" @confirm="changeState">
    <p>{{ 'name' in pending.item ? pending.item.name : `${pending.item.firstName} ${pending.item.lastName}` }}.</p>
    <p v-if="pending.action === 'permanent'">Удаление окончательное: восстановление невозможно. Назначения не снимаются автоматически; услугу с записями или назначениями удалить нельзя.</p>
    <p v-else-if="pending.action === 'activate'">Прежние назначения и расписания сохраняются. Активность связанных элементов и учётных записей не меняется.</p>
    <p v-else>История и связи сохраняются. Позже элемент можно активировать снова.</p>
  </ConfirmAction>
</section></template>
