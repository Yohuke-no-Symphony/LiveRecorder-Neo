<template>
  <ContentCard :title="title">
    <template v-if="$slots.suffix" #suffix><slot name="suffix"/></template>
    <slot name="summary"/>
    <div v-if="$slots.controls" class="operations-chart-controls"><slot name="controls"/></div>
    <p v-if="description" class="text-caption text-medium-emphasis mb-2">{{ description }}</p>
    <EChartSurface v-if="rows.length && option" :option="option" :height="height"
                   :label="t('operationsAnalytics.chartOf', { name: title })" :sankey-focus="sankeyFocus"
                   @width-change="emit('width-change', $event)" @category-zoom="emit('category-zoom', $event)"/>
    <details v-if="rows.length" class="operations-data" @toggle="opened = ($event.target as HTMLDetailsElement).open">
      <summary>{{ t('operationsAnalytics.table') }}</summary>
      <OperationsDataTable v-if="opened" :label="title" :headers="headers" :rows="rows" :text-columns="textColumns"/>
    </details>
    <slot v-else name="empty">
      <p class="text-body-2 text-medium-emphasis">{{ t('operationsAnalytics.noValues') }}</p>
    </slot>
  </ContentCard>
</template>

<script setup lang="ts">
import { ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { use, type EChartsCoreOption } from 'echarts/core'
import { HeatmapChart, SankeyChart } from 'echarts/charts'
import { LegendComponent, VisualMapContinuousComponent } from 'echarts/components'
import ContentCard from '@/components/common/ContentCard.vue'
import EChartSurface from '@/components/analytics/EChartSurface.vue'
import type { SankeyFocusResolver } from '@/components/analytics/sankeyFocus'
import OperationsDataTable from './OperationsDataTable.vue'
import type { DataRow } from './reportDisplay'

use([HeatmapChart, SankeyChart, LegendComponent, VisualMapContinuousComponent])
const { t } = useI18n()
const opened = ref(false)
const emit = defineEmits<{ 'width-change': [width: number]; 'category-zoom': [firstIndex: number] }>()
withDefaults(defineProps<{
  title: string
  description?: string
  option?: EChartsCoreOption
  headers: readonly string[]
  rows: readonly DataRow[]
  height?: number
  textColumns?: readonly number[]
  sankeyFocus?: SankeyFocusResolver
}>(), { height: 280, textColumns: () => [] })
</script>

<style scoped>
.operations-chart-controls {
  display: flex;
  flex-wrap: wrap;
  gap: 8px;
  margin-block-end: 8px;
}

.operations-chart-controls :slotted(*) {
  flex: 1 1 12rem;
  max-width: 24rem;
  min-width: 0;
}

.operations-data {
  min-width: 0;
  margin-block-start: 6px;
}

.operations-data > summary {
  width: fit-content;
  max-width: 100%;
  cursor: pointer;
  padding: 6px 0;
  font-size: .875rem;
  color: rgb(var(--v-theme-primary));
}

.operations-data > summary:focus-visible {
  outline: 2px solid currentColor;
  outline-offset: 2px;
}
</style>
