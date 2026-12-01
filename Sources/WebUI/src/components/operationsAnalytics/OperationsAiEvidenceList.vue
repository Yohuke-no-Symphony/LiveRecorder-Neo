<template>
  <details v-if="evidence.length" class="operations-ai-evidence mt-2">
    <summary>{{ t('operationsPreferences.evidence', { count: formatNumber(evidence.length) }) }}</summary>
    <ul>
      <li v-for="source in evidence" :key="source.id" class="mt-2">
        <strong class="text-body-2">
          {{ formatText(source.label) }}<template v-if="source.kind === 'SuperChat' && source.amount != null"> · {{ t('views.common.superChat') }} {{ formatMoney(source.amount) }}</template>
        </strong>
        <p class="operations-evidence-text text-body-2">{{ source.kind === 'Metrics' ? operationsAiJsonText(source.text, formatText) : source.text }}</p>
      </li>
    </ul>
  </details>
</template>

<script setup lang="ts">
import { useI18n } from 'vue-i18n'
import type { OperationsAiEvidence } from '@/models/operationsAi'
import { formatMoney, formatNumber } from '@/utilities/format'
import { operationsAiJsonText, type OperationsRoomText } from './operationsRoomText'

defineProps<{ evidence: OperationsAiEvidence[]; formatText: OperationsRoomText }>()
const { t } = useI18n()
</script>

<style scoped>
.operations-ai-evidence > summary {
  cursor: pointer;
  color: rgb(var(--v-theme-primary));
}

.operations-ai-evidence ul {
  list-style: none;
  padding-inline-start: 12px;
  border-inline-start: 2px solid rgba(var(--v-theme-on-surface), .35);
}

.operations-evidence-text {
  overflow-wrap: anywhere;
  white-space: pre-wrap;
}
</style>
