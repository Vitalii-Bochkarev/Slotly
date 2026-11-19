<script setup lang="ts">
import type { Slot } from '../types/contracts'
import { formatTime } from '../utils/format'
defineProps<{ date: string; minDate: string; zone: string; slots: Slot[] | null; selected: Slot | null; loading: boolean; error: string; disabled: boolean }>()
const emit = defineEmits<{ 'update:date': [value: string]; choose: [slot: Slot]; retry: [] }>()
function changeDate(event: Event) { emit('update:date', (event.target as HTMLInputElement).value) }
</script>
<template>
  <div class="appointment-picker">
    <div class="date-row"><div><label for="appointment-date">Дата визита</label><input id="appointment-date" type="date" :value="date" :min="minDate" max="9999-12-30" :disabled="disabled" required @input="changeDate" /></div><p class="field-note">Все часы указаны по времени салона.<br /><strong>{{ zone }}</strong></p></div>
    <div class="slot-header"><h3>Свободное время</h3><button class="text-button" type="button" :disabled="disabled || loading" @click="emit('retry')">Обновить</button></div>
    <p v-if="loading" class="inline-state" role="status">Проверяем свободное время…</p>
    <div v-else-if="error" class="notice error" role="alert">{{ error }} <button type="button" class="text-button" :disabled="disabled" @click="emit('retry')">Попробовать снова</button></div>
    <p v-else-if="slots?.length === 0" class="inline-state" role="status">На эту дату свободного времени нет. Выберите другой день.</p>
    <div v-else-if="slots" class="slots" role="group" aria-label="Свободные интервалы">
      <button v-for="slot in slots" :key="slot.startTime" type="button" class="slot" :class="{ selected: selected?.startTime === slot.startTime }"
        :aria-pressed="selected?.startTime === slot.startTime" :disabled="disabled" @click="emit('choose', slot)">
        {{ formatTime(slot.startTime) }}<span class="sr-only"> — {{ formatTime(slot.endTime) }}</span>
      </button>
    </div>
    <p v-else class="field-note">Выберите существующую дату не раньше сегодняшнего дня салона.</p>
  </div>
</template>
