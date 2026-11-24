<script setup lang="ts">
defineProps<{ errors: Record<string, string>; field: string }>()
</script>
<template><span v-if="errors[field]" class="field-error" role="alert">{{ errors[field] }}</span></template>
