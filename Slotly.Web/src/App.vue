<script setup lang="ts">
import { computed, nextTick, onMounted, reactive, watch } from 'vue'
import { formatDate, formatPrice, formatTime } from './utils/format'
import { useBooking } from './composables/useBooking'
import ServicePicker from './components/ServicePicker.vue'
import MasterPicker from './components/MasterPicker.vue'
import AppointmentPicker from './components/AppointmentPicker.vue'
import ClientForm from './components/ClientForm.vue'
import BookingSummary from './components/BookingSummary.vue'
import BookingReview from './components/BookingReview.vue'
import BookingSuccess from './components/BookingSuccess.vue'
const booking = reactive(useBooking())
const locked = computed(() => booking.submitting || booking.uncertain)
const step = computed(() => booking.created || booking.reviewing ? 4 : booking.ready ? 3 : booking.service ? 2 : 1)
function selectService(id: number) {
  booking.chooseService(id)
  const [onlyMaster] = booking.eligibleMasters
  if (onlyMaster && booking.eligibleMasters.length === 1 && window.matchMedia?.('(max-width: 760px)').matches) {
    booking.chooseMaster(onlyMaster.id)
  }
}

// Переводим клавиатурный фокус на новый этап, чтобы он не оставался в удалённой кнопке.
watch(() => booking.reviewing, async value => { if (value) { await nextTick(); document.getElementById('review-heading')?.focus() } })
watch(() => booking.created, async value => { if (value) { await nextTick(); document.getElementById('success-heading')?.focus() } })
onMounted(() => { void booking.load() })
</script>
<template>
  <div class="site-shell">
    <header class="site-header"><a class="wordmark" href="#main-content" aria-label="Slotly — к записи"><span class="brand-symbol" aria-hidden="true">✳</span> slotly<span class="brand-period">.</span></a><span class="header-caption">Онлайн-запись в салон</span><a v-if="!booking.created" class="header-link" href="#booking">
        <span class="desktop-copy">Выбрать время ↗</span>
        <span class="mobile-copy">Выбрать услугу ↓</span>
      </a></header>
    <main id="main-content">
      <BookingSuccess v-if="booking.created" :booking="booking.created" :service="booking.service" :master="booking.master" :zone="booking.info?.timeZoneId" @again="booking.startAgain" />
      <template v-else>
        <section class="hero">
          <div>
            <p class="eyebrow desktop-copy">ВАШ ВИЗИТ НАЧИНАЕТСЯ ЗДЕСЬ</p>
            <h1>Время для себя.<span class="desktop-copy"><br /><em>Выберите свой визит.</em></span></h1>
            <p class="hero-description desktop-copy">Найдите услугу, мастера и удобное время.<br />Всё необходимое для записи — на одном экране.</p>
            <p class="hero-description mobile-copy">Выберите услугу, мастера и удобное время.</p>
          </div>
          <div class="hero-art" aria-hidden="true"><span class="art-orbit" /><span class="art-flower">✳</span><span class="art-caption">a moment for you</span></div></section>
        <nav class="progress" aria-label="Этапы записи"><ol><li v-for="(label, index) in ['Услуга', 'Мастер и время', 'Контакты', 'Подтверждение']" :key="label" :class="{ active: step === index + 1, done: step > index + 1 }" :aria-current="step === index + 1 ? 'step' : undefined"><span>{{ step > index + 1 ? '✓' : `0${index + 1}` }}</span>{{ label }}</li></ol></nav>
        <div id="booking" class="booking-layout">
          <div class="booking-content">
            <div v-if="booking.loading" class="empty-state" role="status"><span class="loading-ring" aria-hidden="true" /><h2>Знакомимся с салоном</h2><p>Загружаем услуги и мастеров…</p></div>
            <div v-else-if="booking.loadError" class="notice error" role="alert"><h2>Пока не удалось загрузить салон</h2><p>{{ booking.loadError }}</p><button class="secondary-button" type="button" @click="booking.load">Попробовать снова</button></div>
            <template v-else>
              <section class="booking-section" aria-labelledby="services-heading"><div class="section-heading"><span class="section-number">01</span><div><h2 id="services-heading"><span class="desktop-copy">С чего начнём?</span><span class="mobile-copy">Выберите услугу</span></h2><p>Выберите услугу для вашего визита</p></div></div><button type="button" class="text-button catalog-refresh" :disabled="locked" @click="booking.load">Обновить каталог</button>
                <p v-if="!booking.services.length" class="empty-state" role="status">Сейчас нет доступных услуг для онлайн-записи. Попробуйте зайти позже.</p>
                <ServicePicker :services="booking.services" :selected="booking.serviceId" :disabled="locked" @choose="selectService" />
              </section>
              <section class="booking-section" :class="{ 'desktop-copy': !booking.service }" aria-labelledby="master-heading"><div class="section-heading"><span class="section-number">02</span><div><h2 id="master-heading"><span class="desktop-copy">Мастер и удобное время</span><span class="mobile-copy">Мастер и время</span></h2><p>Показываем тех, кто оказывает выбранную услугу</p></div></div>
                <p v-if="!booking.service" class="inline-state">Сначала выберите услугу выше.</p><p v-else-if="!booking.eligibleMasters.length" class="inline-state" role="status">Для этой услуги пока нет доступных мастеров. Попробуйте выбрать другую услугу.</p>
                <MasterPicker v-else :masters="booking.eligibleMasters" :selected="booking.masterId" :disabled="locked" @choose="booking.chooseMaster" />
                <AppointmentPicker v-if="booking.master && booking.info" v-model:date="booking.date" :min-date="booking.info.today" :zone="booking.info.timeZoneId" :slots="booking.availability?.slots ?? null" :selected="booking.selectedSlot" :loading="booking.slotsLoading" :error="booking.slotsError" :disabled="locked" @choose="booking.chooseSlot" @retry="booking.refreshSlots" />
                <p v-if="booking.conflict" class="notice warning" role="alert">{{ booking.conflict }}</p>
              </section>
              <section class="booking-section" :class="{ 'desktop-copy': !booking.selectedSlot }" aria-labelledby="contact-heading"><div class="section-heading"><span class="section-number">03</span><div><h2 id="contact-heading"><span class="desktop-copy">Как с вами связаться?</span><span class="mobile-copy">Ваши контакты</span></h2><p>Оставьте имя и контактный номер</p></div></div>
                <p v-if="booking.service && booking.selectedSlot" class="mobile-copy mobile-visit" aria-live="polite">
                  {{ booking.service.name }} · {{ formatDate(booking.date) }}, {{ formatTime(booking.selectedSlot.startTime) }} · {{ formatPrice(booking.service.price) }}
                </p>
                <p v-if="!booking.selectedSlot" class="inline-state">Выберите свободное время, чтобы продолжить.</p>
                <ClientForm v-else v-model:name="booking.contacts.name" v-model:phone="booking.contacts.phone" :errors="booking.contactErrors" :attempted="booking.attempted" :disabled="locked" @review="booking.review" />
              </section>
              <BookingReview v-if="booking.reviewing && booking.service && booking.master && booking.selectedSlot && booking.info" :service="booking.service" :master="booking.master" :date="booking.date" :slot="booking.selectedSlot" :zone="booking.info.timeZoneId" :name="booking.contacts.name" :phone="booking.contacts.phone" :submitting="booking.submitting" :disabled="locked" @submit="booking.submit" />
              <p v-if="booking.submitting" role="status" class="inline-state">Отправляем запись. Пожалуйста, дождитесь ответа.</p>
              <p v-if="booking.submitError" class="notice error" role="alert">{{ booking.submitError }}</p>
            </template>
          </div>
          <BookingSummary :service="booking.service" :master="booking.master" :date="booking.date" :slot="booking.selectedSlot" :duration="booking.availability?.durationMinutes" :zone="booking.info?.timeZoneId" />
        </div>
      </template>
    </main>
    <footer class="site-footer"><RouterLink to="/staff/login">Вход для сотрудников</RouterLink><a href="#main-content" class="footer-brand">slotly.</a><span>Онлайн-запись доступна круглосуточно.<br />Время визита определяется графиком салона.</span><span>Выбирайте время для себя <span aria-hidden="true">✦</span></span></footer>
  </div>
</template>
