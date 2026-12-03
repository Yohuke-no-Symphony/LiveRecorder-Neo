<template>
  <div class="form-stack">
    <v-select v-model="visual.days" :items="days" :label="t('archiveData.schedule.fields.weekday')" multiple chips closable-chips/>
    <v-select v-model="visual.mode" :items="modes" :label="t('archiveData.schedule.timePattern')"/>
    <div v-if="visual.mode === 'fixed'" class="form-row">
      <v-select v-model="visual.hours" :items="hours" :label="t('archiveData.schedule.fields.hour')" multiple chips closable-chips/>
      <v-text-field v-model.number="visual.minute" type="number" min="0" max="59" step="1" required :label="t('archiveData.schedule.fields.minute')"/>
    </div>
    <template v-else>
      <div class="form-row">
        <v-select v-model="visual.fromHour" :items="hours" :label="t('archiveData.schedule.startHour')"/>
        <v-select v-model="visual.toHour" :items="hours" :label="t('archiveData.schedule.endHour')"/>
      </div>
      <v-text-field v-if="visual.mode === 'hourly'" v-model.number="visual.minute" type="number" min="0" max="59" step="1"
                    required :label="t('archiveData.schedule.fields.minute')"/>
      <v-text-field v-else v-model.number="visual.step" type="number" min="1" max="59" step="1" required :label="t('archiveData.schedule.stepMinutes')"/>
    </template>
  </div>
</template>

<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import { collectionCronWeekday, type CollectionCronVisual } from '@/models/collectionCron'

const visual = defineModel<CollectionCronVisual>({ required: true })
const { t, locale } = useI18n()
const days = computed(() => [1, 2, 3, 4, 5, 6, 0].map(value => ({ title: collectionCronWeekday(value, locale.value), value })))
const hours = Array.from({ length: 24 }, (_, value) => ({ title: String(value).padStart(2, '0'), value }))
const modes = computed(() => [
  { title: t('archiveData.schedule.fixedTime'), value: 'fixed' },
  { title: t('archiveData.schedule.hourly'), value: 'hourly' },
  { title: t('archiveData.schedule.hourWindow'), value: 'window' },
])
</script>
