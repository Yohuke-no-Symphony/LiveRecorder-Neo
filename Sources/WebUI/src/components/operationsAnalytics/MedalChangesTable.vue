<template>
  <OperationsDataTable v-if="changes.length" :label="t('audienceMedals.changes')" :headers="headers" :rows="rows" :text-columns="[1,2,3]"/>
  <p v-else class="text-body-2 text-medium-emphasis">{{ t('audienceMedals.noChanges') }}</p>
</template>
<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import type { AudienceMedalChange } from '@/models/audienceMedals'
import OperationsDataTable from './OperationsDataTable.vue'

const props = defineProps<{ changes: AudienceMedalChange[] }>()
const { t } = useI18n()
const headers = computed(() => [t('audienceMedals.streamerUid'), t('audienceMedals.change'), t('audienceMedals.before'), t('audienceMedals.after')])
const rows = computed(() => props.changes.map(change => [change.targetUid, t('audienceMedals.changeKinds.' + change.kind),
  change.kind === 'Renamed' ? change.previousName || '—' : String(change.previousLevel ?? '—'),
  change.kind === 'Renamed' ? change.name || '—' : String(change.level ?? '—'),
]))
</script>
