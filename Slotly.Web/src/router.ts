import { h } from 'vue'
import { RouterLink, createRouter, createWebHistory, type RouterHistory } from 'vue-router'
import { session } from './auth/session'
import { ApiError } from './api/http'
import PublicBooking from './App.vue'
import LoginPage from './pages/LoginPage.vue'
import StaffLayout from './pages/StaffLayout.vue'
import AppointmentsPage from './pages/AppointmentsPage.vue'
import CatalogPage from './pages/CatalogPage.vue'
import SchedulesPage from './pages/SchedulesPage.vue'

const destinations = ['/staff/bookings', '/staff/my-bookings', '/staff/masters', '/staff/services', '/staff/schedules']
/** Возвращаем только заранее известный локальный маршрут, без origin, query или произвольного redirect. */
export function safeReturn(value: unknown, role: string): string {
  const home = role === 'Administrator' ? '/staff/bookings' : '/staff/my-bookings'
  return typeof value === 'string' && destinations.includes(value) && (role === 'Administrator' ? value !== '/staff/my-bookings' : value === home) ? value : home
}
/** Guard защищает прямое открытие URL; конечные полномочия повторно проверяет сервер каждого запроса. */
export function createAppRouter(history: RouterHistory = createWebHistory(), auth = session) {
  const router = createRouter({ history, routes: [
    { path: '/', component: PublicBooking },
    { path: '/staff/login', component: LoginPage },
    { path: '/staff', component: StaffLayout, meta: { staff: true }, children: [
      { path: 'bookings', component: AppointmentsPage, meta: { administrator: true } },
      { path: 'my-bookings', component: AppointmentsPage },
      { path: 'masters', component: CatalogPage, props: { kind: 'masters' }, meta: { administrator: true } },
      { path: 'services', component: CatalogPage, props: { kind: 'services' }, meta: { administrator: true } },
      { path: 'schedules', component: SchedulesPage, meta: { administrator: true } },
      { path: 'forbidden', component: { render: () => h('section', [h('h2', 'Недостаточно прав'), h('p', 'Эта страница доступна администратору. При отсутствии привязки к мастеру обратитесь к администратору.'), h(RouterLink, { to: '/staff/my-bookings' }, () => 'Мои записи')]) } },
    ] },
    { path: '/:pathMatch(.*)*', component: { render: () => h('main', { class: 'site-shell' }, [h('h1', 'Страница не найдена'), h(RouterLink, { to: '/' }, () => 'К онлайн-записи')]) } },
  ] })
  router.beforeEach(async to => {
    if (!to.meta.staff) return true
    try { await auth.restore() }
    catch (error) {
      if (error instanceof ApiError && error.status === 403) return to.path === '/staff/forbidden' ? true : '/staff/forbidden'
      return { path: '/staff/login', query: { return: to.path, reason: 'verify' } }
    }
    if (!auth.user.value) return { path: '/staff/login', query: { return: to.path } }
    // Для прямого /staff сначала восстанавливаем роль через /me, затем выбираем домашний экран.
    if (to.path === '/staff' || to.path === '/staff/') return safeReturn(null, auth.user.value.role)
    if (to.meta.administrator && auth.user.value.role !== 'Administrator') return '/staff/forbidden'
    return true
  })
  auth.setExpiredHandler(() => { if (router.currentRoute.value.meta.staff) void router.replace({ path: '/staff/login', query: { return: router.currentRoute.value.path } }) })
  return router
}
