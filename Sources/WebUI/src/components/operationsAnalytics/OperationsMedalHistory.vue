<template>
  <ContentCard :title="t('audienceMedals.history')">
    <template #header-actions>
      <v-btn size="small" variant="text" :aria-expanded="opened" :loading="loading" @click="toggle">
        {{ t(opened ? 'audienceMedals.collapse' : 'audienceMedals.openHistory') }}
      </v-btn>
    </template>
    <div v-if="opened" class="form-stack">
      <p class="text-caption text-medium-emphasis">{{ t('audienceMedals.historyHint') }}</p>
      <v-alert v-if="error" type="error" role="alert">
        {{ error }} <v-btn size="small" variant="text" @click="load(requestedPage)">{{ t('core.errors.retry') }}</v-btn>
      </v-alert>
      <v-progress-linear v-if="loading" indeterminate :aria-label="t('audienceMedals.history')"/>
      <p v-else-if="!items.length && !error" class="text-body-2">{{ t('audienceMedals.emptyHistory') }}</p>
      <div v-for="snapshot in items" :key="snapshot.id" class="medal-observation">
        <details>
          <summary>{{ date(snapshot.observedAtUtc) }} · {{ t('audienceMedals.status.' + snapshot.status) }}</summary>
          <p v-if="snapshot.error" class="text-body-2">{{ medalFailureLabel(snapshot.error) }}</p>
          <OperationsDataTable v-if="snapshot.medals.length" :headers="medalHeaders" :rows="medalRows(snapshot)"
                               :label="t('audienceMedals.visibleMedals')" :text-columns="[1,3]"/>
          <p v-else-if="snapshot.status === 'Complete'" class="text-body-2">{{ t('audienceMedals.emptyWall') }}</p>
          <MedalChangesTable v-if="snapshot.changes.length" :changes="snapshot.changes"/>
        </details>
        <div v-if="canCompare(snapshot)" class="d-flex flex-wrap ga-2">
          <v-btn v-for="position in positions" :key="position" size="small" variant="text"
                 :aria-pressed="selected[position]?.id === snapshot.id" :disabled="selected[position]?.id === snapshot.id"
                 @click="choose(position, snapshot)">
            {{ t('audienceMedals.select' + position) }}
          </v-btn>
        </div>
      </div>
      <v-pagination v-if="pages > 1" :model-value="page" :length="pages" :total-visible="5"
                    :disabled="loading" @update:model-value="load"/>
      <div v-if="selected.A || selected.B" class="form-stack">
        <div v-for="position in positions" :key="position" class="text-body-2">
          {{ t('audienceMedals.selected' + position, { time: selected[position] ? date(selected[position].observedAtUtc) : '—' }) }}
        </div>
        <v-alert v-if="comparisonError" type="error" role="alert">
          {{ comparisonError }} <v-btn size="small" variant="text" @click="compare">{{ t('core.errors.retry') }}</v-btn>
        </v-alert>
        <v-progress-linear v-if="comparing" indeterminate :aria-label="t('audienceMedals.changes')"/>
        <template v-if="comparison">
          <h3 class="section-heading">{{ t('audienceMedals.comparisonRange', { from: date(comparison.beforeObservedAtUtc), to: date(comparison.afterObservedAtUtc) }) }}</h3>
          <MedalChangesTable :changes="comparison.changes"/>
        </template>
      </div>
    </div>
  </ContentCard>
</template>
<script setup lang="ts">
import { computed, onScopeDispose, reactive, ref, shallowRef } from 'vue'
import { useI18n } from 'vue-i18n'
import { AudienceMedalsAPI } from '@/apis/AudienceMedalsAPI'
import ContentCard from '@/components/common/ContentCard.vue'
import type { AudienceMedalSnapshot } from '@/models/audienceMedals'
import { formatNumber } from '@/utilities/format'
import OperationsDataTable from './OperationsDataTable.vue'
import MedalChangesTable from './MedalChangesTable.vue'
import { medalFailureLabel, reportingTime } from './reportDisplay'

const props = defineProps<{ uid: string; timeZone: string }>()
const { t, locale } = useI18n()
const positions = ['A','B'] as const
type Position = typeof positions[number]
const opened = ref(false)
const loading = ref(false)
const page = ref(1)
const requestedPage = ref(1)
const pages = ref(0)
const items = shallowRef<AudienceMedalSnapshot[]>([])
const error = ref('')
const selected = reactive<Partial<Record<Position, AudienceMedalSnapshot>>>({})
const comparing = ref(false)
const comparisonError = ref('')
const comparison = shallowRef<Awaited<ReturnType<typeof AudienceMedalsAPI.compare>>>()
let historyController: AbortController | undefined
let comparisonController: AbortController | undefined
onScopeDispose(() => { historyController?.abort(); comparisonController?.abort() })

const date = (time: string) => reportingTime(time, locale.value, props.timeZone)
const medalHeaders = computed(() => ['streamer','medalName','level','wearing'].map(key => t('audienceMedals.' + key)))
const medalRows = (item: AudienceMedalSnapshot) => item.medals.map(medal => [
  medal.targetName ? medal.targetName + ' · ' + medal.targetUid : medal.targetUid,
  medal.name || '—', formatNumber(medal.level), medal.wearing ? t('audienceMedals.worn') : '—',
])
const canCompare = (item: AudienceMedalSnapshot) => ['Complete','Partial','WornOnly'].includes(item.status)

function toggle(): void
{
  opened.value = !opened.value
  if (opened.value && !items.value.length) { void load(1) }
}

async function load(target: number): Promise<void>
{
  historyController?.abort()
  historyController = new AbortController()
  const { signal } = historyController
  requestedPage.value = target
  loading.value = true
  error.value = ''
  try
  {
    const result = await AudienceMedalsAPI.history(props.uid, target, signal)
    if (!signal.aborted) {
      items.value = result.items
      page.value = result.page
      pages.value = Math.ceil(result.total / result.pageSize)
    }
  }
  catch (cause) { if (!signal.aborted) { error.value = cause instanceof Error ? cause.message : t('operationsAnalytics.loadFailed') } }
  finally { if (!signal.aborted) { loading.value = false } }
}

function choose(position: Position, snapshot: AudienceMedalSnapshot): void
{
  const other = position === 'A' ? 'B' : 'A'
  if (selected[other]?.id === snapshot.id) { delete selected[other] }
  selected[position] = snapshot
  void compare()
}

async function compare(): Promise<void>
{
  comparisonController?.abort()
  comparisonController = new AbortController()
  const { signal } = comparisonController
  comparison.value = undefined
  comparisonError.value = ''
  comparing.value = false
  if (!selected.A || !selected.B) { return }
  const [before, after] = Date.parse(selected.A.observedAtUtc) <= Date.parse(selected.B.observedAtUtc)
    ? [selected.A, selected.B] : [selected.B, selected.A]
  comparing.value = true
  try
  {
    const result = await AudienceMedalsAPI.compare(props.uid, before.id, after.id, signal)
    if (!signal.aborted) { comparison.value = result }
  }
  catch (cause) { if (!signal.aborted) { comparisonError.value = cause instanceof Error ? cause.message : t('operationsAnalytics.loadFailed') } }
  finally { if (!signal.aborted) { comparing.value = false } }
}
</script>
<style scoped>
.medal-observation {
  display: flex;
  flex-wrap: wrap;
  align-items: start;
  justify-content: space-between;
  gap: 8px;
  border-block-start: 1px solid rgba(var(--v-border-color), var(--v-border-opacity));
  padding-block-start: 8px;
}
.medal-observation details { flex: 1 1 20rem; min-width: 0; }
.medal-observation summary { cursor: pointer; padding-block: 4px; }
</style>
