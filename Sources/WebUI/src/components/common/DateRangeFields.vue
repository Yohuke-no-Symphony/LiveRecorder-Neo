<template>
  <div class="form-row">
    <v-date-input v-model="start" :label="startLabel ?? t('operationsAnalytics.startDate')" :max="end ?? undefined"
                  :disabled="disabled" :clearable="clearable" variant="outlined" density="compact"
                  prepend-icon="" prepend-inner-icon="mdi-calendar" hide-details/>
    <v-date-input v-model="end" :label="endLabel ?? t('operationsAnalytics.endDate')" :min="start ?? undefined"
                  :disabled="disabled" :clearable="clearable" variant="outlined" density="compact"
                  prepend-icon="" prepend-inner-icon="mdi-calendar" hide-details/>
  </div>
</template>

<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'

defineProps<{ startLabel?: string; endLabel?: string; disabled?: boolean; clearable?: boolean }>()
const startDate = defineModel<string>('startDate', { required: true })
const endDate = defineModel<string>('endDate', { required: true })
const { t } = useI18n()
const start = computed({ get: () => calendarDate(startDate.value), set: value => { startDate.value = dateOnly(value) } })
const end = computed({ get: () => calendarDate(endDate.value), set: value => { endDate.value = dateOnly(value) } })

function calendarDate(value: string): Date | null
{
  const date = new Date(value + 'T00:00:00')
  return Number.isNaN(date.getTime()) ? null : date
}

function dateOnly(date: Date | null): string
{
  if (!(date instanceof Date) || Number.isNaN(date.getTime())) { return '' }
  const year = String(date.getFullYear()).padStart(4, '0')
  const month = String(date.getMonth() + 1).padStart(2, '0')
  const day = String(date.getDate()).padStart(2, '0')
  return [year, month, day].join('-')
}
</script>
