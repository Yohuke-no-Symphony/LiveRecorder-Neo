<template>
  <v-alert type="error" role="alert">
    {{ message }}
    <template #append>
      <v-btn variant="text" size="small" @click="emit('retry')">{{ t('core.errors.retry') }}</v-btn>
    </template>
  </v-alert>
</template>

<script setup lang="ts">
import {useI18n} from 'vue-i18n'

defineProps<{ message: string }>()
const emit = defineEmits<{ retry: [] }>()
const {t} = useI18n()
</script>
