<script setup lang="ts">
import { computed } from 'vue'
import { useRouter } from 'vue-router'
import { session } from '../auth/session'
const router = useRouter()
const administrator = computed(() => session.user.value?.role === 'Administrator')
async function logout() { session.logout(); await router.replace('/staff/login') }
</script>
<template>
  <div class="staff-shell">
    <header class="staff-header"><div><p class="eyebrow">SLOTLY</p><h1>Панель сотрудников</h1><p>{{ session.user.value?.login }} · {{ administrator ? 'Администратор' : 'Мастер' }}</p></div>
      <div class="staff-actions"><RouterLink to="/">К публичной записи ↗</RouterLink><button class="secondary-button" @click="logout">Выйти</button></div>
    </header>
    <nav class="staff-nav" aria-label="Разделы панели"><template v-if="administrator"><RouterLink to="/staff/bookings">Записи</RouterLink><RouterLink to="/staff/masters">Мастера</RouterLink><RouterLink to="/staff/services">Услуги</RouterLink><RouterLink to="/staff/schedules">Расписания</RouterLink></template><RouterLink v-else to="/staff/my-bookings">Мои записи</RouterLink></nav>
    <p v-if="session.notice.value" role="status">{{ session.notice.value }}</p>
    <main><RouterView :key="$route.path" /></main>
  </div>
</template>
