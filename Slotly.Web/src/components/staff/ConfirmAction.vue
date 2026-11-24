<script setup lang="ts">
import { onMounted, ref } from 'vue'
defineProps<{ title: string; busy: boolean }>()
const emit = defineEmits<{ confirm: []; close: [] }>()
const dialog = ref<HTMLDialogElement>()
onMounted(() => dialog.value?.showModal())
</script>
<template>
  <dialog ref="dialog" class="staff-dialog" aria-labelledby="confirm-title" @cancel.prevent="!busy && emit('close')">
    <h2 id="confirm-title">{{ title }}</h2><slot />
    <div class="staff-actions"><button class="secondary-button" :disabled="busy" autofocus @click="emit('close')">Назад</button><button class="primary-button" :disabled="busy" @click="emit('confirm')">{{ busy ? 'Выполняем…' : 'Подтвердить' }}</button></div>
  </dialog>
</template>
