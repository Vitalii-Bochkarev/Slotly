<script setup lang="ts">
import { reactive, ref } from 'vue'
import type { Shift } from '../../types/staff'
import { validateShift } from '../../utils/schedule'
const props = defineProps<{ initial: Shift; busy: boolean }>()
const emit = defineEmits<{ save: [value: Shift]; close: [] }>()
const form = reactive({ ...props.initial }), error = ref('')
function submit() {
  // Выходной не должен отправлять сохранённые в форме часы; сервер требует null во всех полях.
  const payload: Shift = form.isWorkingDay ? { ...form } : { isWorkingDay: false, startTime: null, endTime: null, endDayOffset: null, breakStartTime: null, breakEndTime: null }
  error.value = validateShift(payload)
  if (!error.value) emit('save', payload)
}
</script>
<template><form class="staff-card staff-form" @submit.prevent="submit"><fieldset :disabled="busy"><label class="checkbox-label"><input v-model="form.isWorkingDay" type="checkbox" @change="form.endDayOffset ??= 0" /> Рабочий день</label>
  <div v-if="form.isWorkingDay" class="staff-filters"><label><span class="staff-field-label">Начало</span><input v-model="form.startTime" type="time" step="any" required /></label><label><span class="staff-field-label">Окончание</span><input v-model="form.endTime" type="time" step="any" required /></label><label><span class="staff-field-label">День окончания</span><select v-model="form.endDayOffset" required><option :value="0">Тот же день</option><option :value="1">Следующий день</option></select></label><label><span class="staff-field-label">Начало перерыва</span><input :value="form.breakStartTime ?? ''" type="time" step="any" @input="form.breakStartTime = ($event.target as HTMLInputElement).value || null" /></label><label><span class="staff-field-label">Конец перерыва</span><input :value="form.breakEndTime ?? ''" type="time" step="any" @input="form.breakEndTime = ($event.target as HTMLInputElement).value || null" /></label></div>
  </fieldset><p v-if="error" class="notice error" role="alert">{{ error }}</p><div class="staff-actions"><button class="primary-button" :disabled="busy">{{ busy ? 'Сохраняем…' : 'Сохранить смену' }}</button><button type="button" class="secondary-button" :disabled="busy" @click="emit('close')">Закрыть форму</button></div></form></template>
