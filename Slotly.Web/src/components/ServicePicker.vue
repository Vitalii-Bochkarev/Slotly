<script setup lang="ts">
import type { Service } from '../types/contracts'
import { formatDuration, formatPrice } from '../utils/format'
defineProps<{ services: Service[]; selected: number | null; disabled: boolean }>()
const emit = defineEmits<{ choose: [id: number] }>()
</script>
<template>
  <div class="choice-grid" role="group" aria-label="Выбор услуги">
    <button v-for="(service, index) in services" :key="service.id" class="choice-card service-card"
      :class="{ selected: selected === service.id }" :aria-pressed="selected === service.id" :disabled="disabled" @click="emit('choose', service.id)">
      <span class="card-top"><span class="service-mark" aria-hidden="true">{{ ['✦', '◌', '❋'][index % 3] }}</span><span class="choice-dot" aria-hidden="true" /></span>
      <strong>{{ service.name }}</strong>
      <span v-if="service.description && service.description.trim() !== service.name.trim()" class="card-description">{{ service.description }}</span>
      <span class="card-bottom"><span>{{ formatDuration(service.durationMinutes) }}</span><span class="price">{{ formatPrice(service.price) }}</span></span>
    </button>
  </div>
</template>
