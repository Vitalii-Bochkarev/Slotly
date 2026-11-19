<script setup lang="ts">
defineProps<{ name: string; phone: string; errors: { name: string; phone: string }; attempted: boolean; disabled: boolean }>()
const emit = defineEmits<{ 'update:name': [value: string]; 'update:phone': [value: string]; review: [] }>()
function value(event: Event): string { return (event.target as HTMLInputElement).value }
</script>
<template>
  <form novalidate @submit.prevent="emit('review')">
    <fieldset :disabled="disabled" class="contact-fields">
      <legend class="sr-only">Контактные данные</legend>
      <div><label for="client-name">Ваше имя</label><input id="client-name" :value="name" autocomplete="given-name" required :aria-invalid="attempted && !!errors.name" :aria-describedby="attempted && errors.name ? 'name-error' : undefined" placeholder="Как к вам обращаться" @input="emit('update:name', value($event))" /><p v-if="attempted && errors.name" id="name-error" class="field-error">{{ errors.name }}</p></div>
      <div><label for="client-phone">Телефон</label><input id="client-phone" :value="phone" type="tel" autocomplete="tel" required :aria-invalid="attempted && !!errors.phone" aria-describedby="phone-hint phone-error" placeholder="Ваш контактный номер" @input="emit('update:phone', value($event))" /><p id="phone-hint" class="field-note">От 7 до 15 цифр, без обязательной маски.</p><p id="phone-error" class="field-error">{{ attempted ? errors.phone : '' }}</p></div>
      <p class="privacy-note">Имя и телефон будут переданы салону вместе с выбранным временем визита.</p>
      <button type="submit" class="primary-button">Проверить запись <span aria-hidden="true">↗</span></button>
    </fieldset>
  </form>
</template>
