<script setup lang="ts">
import type { Master, Service, Slot } from '../types/contracts'
import { formatDate, formatDuration, formatPrice, formatTime } from '../utils/format'
defineProps<{ service: Service | null; master: Master | null; date: string; slot: Slot | null; duration: number | undefined; zone: string | undefined }>()
</script>
<template>
  <aside class="booking-summary" aria-labelledby="summary-heading">
    <span class="eyebrow">ДЕТАЛИ ВИЗИТА</span><h2 id="summary-heading">Ваша запись</h2>
    <div class="summary-art" aria-hidden="true"><span>✳</span></div>
    <dl class="summary-list">
      <div><dt>Услуга</dt><dd>{{ service?.name ?? 'Выберите услугу' }}</dd></div>
      <div><dt>Мастер</dt><dd>{{ master ? `${master.firstName} ${master.lastName}` : 'Ещё не выбран' }}</dd></div>
      <div><dt>Дата и время</dt><dd>{{ slot ? `${formatDate(date)} · ${formatTime(slot.startTime)}–${formatTime(slot.endTime)}` : 'Выберите свободное время' }}</dd></div>
      <div v-if="service"><dt>Длительность</dt><dd>{{ formatDuration(duration ?? service.durationMinutes) }}</dd></div>
    </dl>
    <div class="summary-total"><span>Цена по каталогу</span><strong>{{ service ? formatPrice(service.price) : '—' }}</strong></div>
    <p class="field-note">{{ zone ? `Часовой пояс: ${zone}.` : 'Загружаем настройки времени салона.' }} Свободный слот закрепляется только после подтверждения сервером.</p>
  </aside>
</template>
