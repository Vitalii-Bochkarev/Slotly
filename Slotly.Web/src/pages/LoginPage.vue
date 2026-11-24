<script setup lang="ts">
import { ref } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { session } from '../auth/session'
import { ApiError } from '../api/http'
import { safeReturn } from '../router'
const login = ref(''), password = ref(''), busy = ref(false), error = ref('')
const route = useRoute(), router = useRouter()
async function submit() {
  if (busy.value) return
  error.value = ''
  if (!login.value.trim() || !password.value) { error.value = 'Введите логин и пароль.'; return }
  busy.value = true
  try { await session.login(login.value, password.value); await router.replace(safeReturn(route.query.return, session.user.value?.role ?? '')) }
  catch (e) { error.value = e instanceof ApiError && e.status === 401 ? 'Неверный логин или пароль.' : e instanceof ApiError ? e.message : 'Не удалось войти. Попробуйте снова.' }
  finally { password.value = ''; busy.value = false }
}
</script>
<template>
  <main class="staff-shell login-shell"><RouterLink to="/">← К онлайн-записи</RouterLink><p class="eyebrow">SLOTLY · ДЛЯ СОТРУДНИКОВ</p><h1>Вход в панель</h1>
    <p v-if="session.notice.value" class="notice warning" role="status">{{ session.notice.value }}</p>
    <p v-if="route.query.reason === 'verify'" class="notice warning">Не удалось проверить сессию. Повторите вход или попробуйте позже.</p>
    <form class="staff-card staff-form" @submit.prevent="submit">
      <label>Логин<input v-model="login" name="username" autocomplete="username" required :disabled="busy" /></label>
      <label>Пароль<input v-model="password" name="password" type="password" autocomplete="current-password" required :disabled="busy" /></label>
      <p v-if="error" role="alert" class="notice error">{{ error }}</p>
      <button class="primary-button" :disabled="busy">{{ busy ? 'Входим…' : 'Войти' }}</button>
    </form>
  </main>
</template>
