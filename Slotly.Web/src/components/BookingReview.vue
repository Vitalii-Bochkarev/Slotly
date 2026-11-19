<script setup lang="ts">
import type { Master, Service, Slot } from '../types/contracts'
import { formatDate, formatPrice, formatTime } from '../utils/format'
defineProps<{ service: Service; master: Master; date: string; slot: Slot; zone: string; name: string; phone: string; submitting: boolean; disabled: boolean }>()
const emit = defineEmits<{ submit: [] }>()
</script>
<template>
  <section class="review-panel" aria-labelledby="review-heading">
    <span class="eyebrow">ОСТАЛСЯ ОДИН ШАГ</span><h2 id="review-heading" tabindex="-1">Всё верно?</h2>
    <dl class="confirmation-list"><div><dt>Услуга</dt><dd>{{ service.name }}</dd></div><div><dt>Мастер</dt><dd>{{ master.firstName }} {{ master.lastName }}</dd></div><div><dt>Дата</dt><dd>{{ formatDate(date) }}</dd></div><div><dt>Время салона</dt><dd>{{ formatTime(slot.startTime) }}–{{ formatTime(slot.endTime) }} · {{ zone }}</dd></div><div><dt>Цена по каталогу</dt><dd>{{ formatPrice(service.price) }}</dd></div></dl>
    <p class="review-contact">{{ name.trim() }} · {{ phone.trim() }}</p>
    <button class="primary-button" type="button" :disabled="disabled" @click="emit('submit')">{{ submitting ? 'Подтверждаем запись…' : 'Подтвердить запись' }} <span aria-hidden="true">↗</span></button>
    <p class="field-note">До подтверждения сервером выбранное время может занять другой клиент.</p>
  </section>
</template>
