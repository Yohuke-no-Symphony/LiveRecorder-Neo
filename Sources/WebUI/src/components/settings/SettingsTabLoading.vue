<template>
  <div v-if="tab === 'oauth'">
    <div class="d-flex justify-end mb-5"><SkeletonBlock width="8rem" height="36px" rounded="8px"/></div>
    <ContentCard :title="t('shell.settings.provider')">
      <template #header-actions>
        <SkeletonBlock width="40px" height="24px" rounded="12px"/>
        <SkeletonBlock width="32px" height="32px" rounded="50%"/>
      </template>
      <div class="settings-grid">
        <FormLoading :rows="['field', 'field', 'field', 'field', 'field', 'field']" :label="t('shell.settings.oauth')"/>
        <FormLoading :rows="['field', 'field', 'field', 'field', 'field', 'pair', 'switch']" :label="t('shell.settings.oauth')"/>
      </div>
    </ContentCard>
  </div>
  <div v-else :class="{ 'settings-grid': panels.length > 1 }">
    <ContentCard v-for="panel in panels" :key="panel.title" :title="t(panel.title)" :style="{ maxWidth: panel.width }">
      <template v-if="tab === 'transcoding'" #header-actions>
        <SkeletonBlock width="7rem" height="36px" rounded="8px"/>
      </template>
      <FormLoading :rows="panel.rows" :label="t(panel.title)"/>
    </ContentCard>
  </div>
</template>

<script setup lang="ts">
import {computed} from 'vue'
import {useI18n} from 'vue-i18n'
import ContentCard from '@/components/common/ContentCard.vue'
import FormLoading, {type FormLoadingRow} from '@/components/common/FormLoading.vue'
import SkeletonBlock from '@/components/common/SkeletonBlock.vue'

interface SettingsPanelLayout {
  title: string
  rows: FormLoadingRow[]
  width?: string
}

const props = defineProps<{ tab: string }>()
const {t} = useI18n()
const layouts: Record<string, SettingsPanelLayout[]> = {
  recording: [
    {title: 'shell.settings.recordingSettings', rows: ['field', 'switch', 'field', 'field', 'field', 'hinted-field']},
    {title: 'shell.settings.filesAndTools', rows: ['field', 'field', 'field']},
  ],
  media: [
    {title: 'shell.settings.retention', rows: ['hinted-field', 'field', 'hinted-field', 'hinted-field', 'field']},
    {title: 'shell.settings.resourceLimits', rows: ['field', 'field', 'field', 'field']},
  ],
  transcoding: [{title: 'transcoding.qualities', rows: ['switch', 'note', 'pair', 'pair']}],
  bandwidth: [
    {title: 'bandwidthSettings.userLimitTitle', rows: ['hinted-field']},
    {title: 'bandwidthSettings.smartTitle', rows: ['switch', 'field', 'field']},
  ],
  registration: [{title: 'shell.settings.registrationSettings', rows: ['switch', 'switch', 'switch', 'switch', 'note', 'switch', 'action'], width: '660px'}],
  smtp: [{title: 'shell.settings.smtp', rows: ['pair', 'switch', 'switch', 'field', 'field', 'field', 'field'], width: '800px'}],
  ai: [
    {title: 'aiSettings.service', rows: ['switch', 'field', 'field', 'field', 'pair', 'hinted-field', 'field', 'field', 'action']},
    {title: 'aiSettings.tokenBudget', rows: ['field', 'field', 'field', 'field', 'field', 'field', 'field']},
  ],
  operations: [{title: 'operationsAnalytics.parameters.siteDefaults', rows: ['field', 'pair', 'pair', 'note']}],
}
const panels = computed(() => layouts[props.tab] ?? [])
</script>
