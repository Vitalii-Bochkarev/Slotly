<script setup lang="ts">
import { computed } from 'vue'
import type { Booking, Master, Service } from '../types/contracts'
import { formatDate, formatTime } from '../utils/format'
const props = defineProps<{ booking: Booking; service: Service | null; master: Master | null; zone: string | undefined }>()
const emit = defineEmits<{ again: [] }>()
const telegramLink = computed(() => {
  const value = props.booking.telegramLink
  return value && /^https:\/\/t\.me\/[a-z][a-z0-9_]{1,28}bot\?start=[a-z0-9_-]{43}$/i.test(value) ? value : undefined
})
</script>
<template>
  <section class="success-panel" aria-labelledby="success-heading" role="status">
    <span class="success-icon" aria-hidden="true">✓</span><span class="eyebrow">ЗАПИСЬ ПОДТВЕРЖДЕНА</span>
    <h1 id="success-heading" tabindex="-1">До встречи, {{ booking.clientName }}!</h1><p>Салон получил вашу запись. Сохраните детали визита.</p>
    <dl class="confirmation-list"><div><dt>Номер записи</dt><dd>№ {{ booking.id }}</dd></div><div><dt>Услуга</dt><dd>{{ service?.name }}</dd></div><div><dt>Мастер</dt><dd>{{ master?.firstName }} {{ master?.lastName }}</dd></div><div><dt>Дата</dt><dd>{{ formatDate(booking.date) }}</dd></div><div><dt>Время салона</dt><dd>{{ formatTime(booking.startTime) }}–{{ formatTime(booking.endTime) }} · {{ zone }}</dd></div></dl>
    <p class="field-note">Данные подтверждены сервером. По номеру записи нельзя публично просматривать или отменять бронирования.</p>
    <div v-if="telegramLink">
      <a class="primary-button telegram-link" :href="telegramLink" target="_blank" rel="noopener noreferrer">
        Получать уведомления в Telegram
      </a>
      <p class="field-note">Подключение добровольное и действует только для этой записи.</p>
    </div>
    <button type="button" class="primary-button" @click="emit('again')">Записаться ещё</button>
  </section>
</template>

<style scoped>
.telegram-link { display: inline-flex; text-decoration: none; }
</style>
