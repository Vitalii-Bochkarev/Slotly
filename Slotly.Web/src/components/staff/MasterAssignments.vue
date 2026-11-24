<script setup lang="ts">
import { onMounted, ref } from 'vue'
import type { Service } from '../../types/contracts'
import { staffApi } from '../../api/staff'
import { ApiError } from '../../api/http'
import ConfirmAction from './ConfirmAction.vue'
const props = defineProps<{ masterId: number; active: boolean }>()
const assigned = ref<Service[]>([]), services = ref<Service[]>([]), selected = ref(''), loading = ref(false), busy = ref(false), error = ref(''), removing = ref<Service | null>(null)
async function load() {
  loading.value = true; error.value = ''
  try { [assigned.value, services.value] = await Promise.all([staffApi.assignments(props.masterId), staffApi.services()]) }
  catch (e) { error.value = e instanceof ApiError ? e.message : 'Не удалось загрузить назначения.' }
  finally { loading.value = false }
}
async function change(id: number, add: boolean) {
  if (busy.value) return
  busy.value = true; error.value = ''
  try { await staffApi.assign(props.masterId, id, add); selected.value = ''; await load() }
  catch (e) { error.value = e instanceof ApiError ? e.message : 'Не удалось изменить назначение.' }
  finally { busy.value = false; removing.value = null }
}
onMounted(load)
</script>
<template><section class="staff-card"><h3>Услуги мастера</h3><p v-if="loading" role="status">Загружаем назначения…</p><div v-if="error" class="notice error" role="alert">{{ error }} <button :disabled="busy" @click="load">Повторить</button></div>
  <template v-if="!loading"><p v-if="!assigned.length">Услуги пока не назначены.</p><ul class="assignment-list"><li v-for="service in assigned" :key="service.id">{{ service.name }} {{ service.isActive ? '' : '(неактивна)' }} <button class="secondary-button" :disabled="busy" @click="removing = service">Снять услугу</button></li></ul>
    <form v-if="active" class="staff-filters" @submit.prevent="change(Number(selected), true)"><label><span class="staff-field-label">Назначить услугу</span><select v-model="selected" required :disabled="busy"><option value="">Выберите услугу</option><option v-for="service in services.filter(s => s.isActive && !assigned.some(a => a.id === s.id))" :key="service.id" :value="String(service.id)">{{ service.name }}</option></select></label><div class="staff-filter-action"><button class="primary-button" :disabled="busy || !selected">Назначить</button></div></form><p v-else>Чтобы назначить новые услуги, сначала активируйте мастера.</p>
  </template><ConfirmAction v-if="removing" title="Снять услугу?" :busy="busy" @close="removing = null" @confirm="change(removing.id, false)"><p>{{ removing.name }}. Существующие записи сохраняются.</p></ConfirmAction>
</section></template>
