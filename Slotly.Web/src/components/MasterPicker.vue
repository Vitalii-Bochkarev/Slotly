<script setup lang="ts">
import type { Master } from '../types/contracts'
defineProps<{ masters: Master[]; selected: number | null; disabled: boolean }>()
const emit = defineEmits<{ choose: [id: number] }>()
</script>
<template>
  <div class="choice-grid master-grid" role="group" aria-label="Выбор мастера">
    <button v-for="master in masters" :key="master.id" class="choice-card master-card" :class="{ selected: selected === master.id }"
      :aria-pressed="selected === master.id" :disabled="disabled" @click="emit('choose', master.id)">
      <span class="avatar" aria-hidden="true">{{ master.firstName.slice(0, 1) }}{{ master.lastName.slice(0, 1) }}</span>
      <span class="master-info"><strong>{{ master.firstName }} {{ master.lastName }}</strong><span v-if="master.description" class="card-description">{{ master.description }}</span></span>
      <span class="choice-dot" aria-hidden="true" />
    </button>
  </div>
</template>
