<template>
  <PageHeader :title="t('shell.nav.operationsAnalytics')">
    <v-btn v-if="requestedReport" variant="text" prepend-icon="mdi-history" @click="showHistory">
      {{ t('operationsAnalytics.history.title') }}
    </v-btn>
  </PageHeader>
  <div class="operations-layout">
    <OperationsScopeForm v-model:room-ids="roomIds" v-model:start-date="startDate" v-model:end-date="endDate"
                         :catalog="displayCatalog" :catalog-loading="catalogLoading" :catalog-error="catalogError"
                         :loading="loading && !id" :regenerate="status?.status === 'Stale'" :validation="validation"
                         :room-identity="roomIdentity"
                         @submit="submit" @retry="loadCatalog"/>
    <OperationsHistoryList v-if="!requestedReport && !id" :room-identity="roomIdentity" @open="openHistory"/>

    <v-alert v-if="error" type="error" role="alert">
      {{ error }}
      <v-btn v-if="id" variant="text" size="small" :disabled="loading" @click="refresh">{{ t('core.errors.retry') }}</v-btn>
    </v-alert>
    <OperationsArchiveCoverage v-if="status" :status="status" :scope="status.query ?? report?.query ?? submittedScope"
                               :room-identity="roomIdentity" :pending="pending" :error="Boolean(error)"/>
    <v-progress-linear v-else-if="loading && requestedReport" color="primary" indeterminate
                       :aria-label="t('operationsAnalytics.states.Running')"/>

    <div v-if="report" :key="report.reportId" class="operations-results" :style="contentsStyle">
      <div ref="contentsElement" class="operations-navigation">
        <AnalyticsContents ref="contents" :sections="sections" :scroll-offset="contentsHeight">
          <template #actions>
            <v-btn ref="lookupToggle" type="button" size="small" color="primary" prepend-icon="mdi-account-search-outline"
                   class="operations-lookup-toggle" :variant="lookupOpen ? 'tonal' : 'text'"
                   :aria-expanded="lookupOpen" :aria-controls="lookupOpen ? lookupPanelId : undefined" @click="toggleLookup">
              {{ t('operationsAnalytics.sections.userLookup') }}
            </v-btn>
          </template>
        </AnalyticsContents>
      </div>
      <section id="operations-overview" class="operations-section" tabindex="-1"
               :aria-label="t('operationsAnalytics.sections.overview')">
        <OperationsReportOverview :report="report" :room-identity="roomIdentity"/>
      </section>
      <section v-if="multipleRooms" id="operations-audience" class="operations-section" tabindex="-1"
               :aria-label="t('operationsAnalytics.sections.audience')">
        <OperationsAudience :report="report" :room-identity="roomIdentity" @stale="refresh"/>
      </section>
      <section id="operations-value-flow" class="operations-section" tabindex="-1"
               :aria-label="t('operationsAnalytics.sections.valueFlow')">
        <OperationsValueFlow :report="report" :room-identity="roomIdentity" :value-insights="valueInsights"
                             :value-insights-loading="valueInsights === undefined"/>
      </section>
      <section id="operations-users" class="operations-section" tabindex="-1"
               :aria-label="t('operationsAnalytics.sections.users')">
        <OperationsUserRankings :report="report" :room-identity="roomIdentity" @user="openLookup"
                                @value-insights="valueInsights = $event" @unavailable="refresh"/>
      </section>
      <section id="operations-preferences" class="operations-section" tabindex="-1"
               :aria-label="t('operationsPreferences.title')">
        <OperationsPreferencesPanel :report="report" :room-identity="roomIdentity" :uid="lookupUser?.uid"
                                    :user-name="lookupUser?.userName" :job-id="linkedAiJob"
                                    :read-only-snapshot="status?.status === 'Stale'"
                                    @lookup="openLookup(undefined, $event)" @stale="refresh"/>
      </section>
      <v-footer v-if="lookupOpen" app :order="1" tag="div" color="transparent" class="operations-lookup-dock">
        <div class="page-container operations-lookup-dock-content">
          <OperationsUserLookup :id="lookupPanelId" ref="lookupPanel" v-model:uid="lookupUid" v-model:detail="lookupUser"
                                :report="report" :room-identity="roomIdentity" @stale="refresh" @close="closeLookup"/>
        </div>
      </v-footer>
    </div>
  </div>
</template>

<script setup lang="ts">
import { computed, nextTick, onMounted, onScopeDispose, ref, shallowRef, useId, watch, type ComponentPublicInstance } from 'vue'
import { useI18n } from 'vue-i18n'
import { useRoute, useRouter } from 'vue-router'
import { OperationsAnalyticsAPI } from '@/apis/OperationsAnalyticsAPI'
import { useOperationsAnalytics } from '@/composables/useOperationsAnalytics'
import type { AnalyticsSection } from '@/models/analyticsSection'
import type { OperationsAnalyticsQuery, OperationsAnalyticsRoom, OperationsAnalyticsRooms, OperationsAnalyticsUserDetail,
  OperationsAnalyticsValueInsights } from '@/models/operationsAnalytics'
import AnalyticsContents from '@/components/analytics/AnalyticsContents.vue'
import PageHeader from '@/components/common/PageHeader.vue'
import OperationsArchiveCoverage from '@/components/operationsAnalytics/OperationsArchiveCoverage.vue'
import OperationsAudience from '@/components/operationsAnalytics/OperationsAudience.vue'
import OperationsHistoryList from '@/components/operationsAnalytics/OperationsHistoryList.vue'
import OperationsPreferencesPanel from '@/components/operationsAnalytics/OperationsPreferencesPanel.vue'
import OperationsReportOverview from '@/components/operationsAnalytics/OperationsReportOverview.vue'
import OperationsScopeForm from '@/components/operationsAnalytics/OperationsScopeForm.vue'
import OperationsUserLookup from '@/components/operationsAnalytics/OperationsUserLookup.vue'
import OperationsUserRankings from '@/components/operationsAnalytics/OperationsUserRankings.vue'
import OperationsValueFlow from '@/components/operationsAnalytics/OperationsValueFlow.vue'
import type { OperationsRoomIdentity } from '@/components/operationsAnalytics/reportDisplay'

const { t } = useI18n()
const route = useRoute()
const router = useRouter()
const { id, status, loading, error, pending, report, clear, create, open, refresh } = useOperationsAnalytics()
const catalog = shallowRef<OperationsAnalyticsRooms>()
const catalogLoading = ref(false)
const catalogError = ref('')
const roomIds = ref<string[]>([])
const startDate = ref('')
const endDate = ref('')
const submittedScope = shallowRef<OperationsAnalyticsQuery>()
const valueInsights = shallowRef<OperationsAnalyticsValueInsights | null>()
const lookupUser = shallowRef<OperationsAnalyticsUserDetail>()
const lookupUid = ref('')
const lookupOpen = ref(false)
const lookupPanelId = useId()
const lookupPanel = ref<InstanceType<typeof OperationsUserLookup>>()
const lookupToggle = ref<ComponentPublicInstance>()
let lookupActivator: HTMLElement | undefined
const validation = ref('')
const contents = ref<InstanceType<typeof AnalyticsContents>>()
const contentsElement = ref<HTMLElement>()
const contentsHeight = ref(0)
const contentsStyle = computed(() => ({ '--operations-contents-height': contentsHeight.value + 'px' }))
let catalogController: AbortController | undefined
let restoreQueryFor = ''
const requestedReport = computed(() => typeof route.query.report === 'string' ? route.query.report : '')
const catalogRooms = computed(() => new Map((catalog.value?.rooms ?? []).map(room => [room.id, room])))
const snapshotRooms = computed(() => new Map((status.value?.rooms ?? []).map(room => [room.id, room])))
const displayCatalog = computed(() => catalog.value && {
  ...catalog.value,
  rooms: catalog.value.rooms.map(room => ({ ...room, name: displayRoomName(room, room.id) })),
})
const multipleRooms = computed(() => (report.value?.query.roomIds.length ?? 0) > 1)
const linkedAiJob = computed(() => typeof route.query.aiJob === 'string' && requestedReport.value === report.value?.reportId
  ? route.query.aiJob : undefined)
const sections = computed<AnalyticsSection[]>(() => [
  { id: 'operations-overview', title: t('operationsAnalytics.sections.overview') },
  ...(multipleRooms.value ? [{ id: 'operations-audience', title: t('operationsAnalytics.sections.audience') }] : []),
  { id: 'operations-value-flow', title: t('operationsAnalytics.sections.valueFlow') },
  { id: 'operations-users', title: t('operationsAnalytics.sections.users') },
  { id: 'operations-preferences', title: t('operationsPreferences.title') },
])

watch(requestedReport, value =>
{
  if (!value)
  {
    clear()
    restoreQueryFor = ''
    submittedScope.value = undefined
    return
  }
  if (value !== id.value)
  {
    restoreQueryFor = value
    submittedScope.value = undefined
    void open(value)
  }
}, { immediate: true })
watch([roomIds, startDate, endDate], () => { validation.value = '' })
watch(status, current =>
{
  const scope = current?.query ?? current?.report?.query
  if (current?.id === restoreQueryFor && scope)
  {
    roomIds.value = [...scope.roomIds]
    startDate.value = scope.startDate
    endDate.value = scope.endDate
    restoreQueryFor = ''
  }
})
watch(() => report.value?.reportId, () =>
{
  valueInsights.value = undefined
  lookupUser.value = undefined
  lookupUid.value = ''
  lookupOpen.value = false
  lookupActivator = undefined
})
watch(linkedAiJob, job => { if (job) { void jumpTo('operations-preferences') } }, { flush: 'post' })
watch(contentsElement, (element, _, onCleanup) =>
{
  if (!element) { return }
  const measure = () => { contentsHeight.value = element.getBoundingClientRect().height }
  measure()
  if (typeof ResizeObserver !== 'undefined')
  {
    const observer = new ResizeObserver(measure)
    observer.observe(element)
    onCleanup(() => observer.disconnect())
  }
}, { flush: 'post' })
onMounted(() => void loadCatalog())
onScopeDispose(() => catalogController?.abort())

function displayRoomName(room: OperationsAnalyticsRoom | undefined, id: string): string
{
  const name = room?.name.trim()
  return name && name !== id ? name : t('operationsAnalytics.unnamedRoom')
}

function roomIdentity(id: string, stored?: OperationsAnalyticsRoom): OperationsRoomIdentity
{
  const room = stored ?? snapshotRooms.value.get(id)
  const current = catalogRooms.value.get(id)
  return {
    name: displayRoomName(room?.name.trim() && room.name !== id ? room : current, id),
    avatarUrl: room?.avatarUrl || current?.avatarUrl,
  }
}

async function loadCatalog(): Promise<void>
{
  catalogController?.abort()
  catalogController = new AbortController()
  const { signal } = catalogController
  catalogLoading.value = true
  catalogError.value = ''
  try
  {
    const result = await OperationsAnalyticsAPI.rooms(signal)
    if (!signal.aborted)
    {
      catalog.value = result
      startDate.value ||= result.defaultStartDate
      endDate.value ||= result.defaultEndDate
    }
  }
  catch (value)
  {
    if (!signal.aborted)
    {
      catalogError.value = value instanceof Error ? value.message : t('operationsAnalytics.loadFailed')
    }
  }
  finally
  {
    if (!signal.aborted) { catalogLoading.value = false }
  }
}

async function submit(): Promise<void>
{
  if (!roomIds.value.length || !startDate.value || !endDate.value || startDate.value > endDate.value)
  {
    validation.value = t('operationsAnalytics.invalidRange')
    return
  }
  restoreQueryFor = ''
  const query = { roomIds: [...roomIds.value], startDate: startDate.value, endDate: endDate.value }
  submittedScope.value = query
  await create(query)
  if (id.value && route.path === '/operations-analytics' && requestedReport.value !== id.value)
  {
    await openHistory(id.value)
  }
}

function openHistory(reportId: string)
{
  return router.push({ query: { ...route.query, report: reportId, aiJob: undefined } })
}

function showHistory()
{
  return router.push({ query: { ...route.query, report: undefined, aiJob: undefined } })
}

async function jumpTo(sectionId: string): Promise<void>
{
  await nextTick()
  contents.value?.navigate(sectionId)
}

async function openLookup(uid?: string, trigger: EventTarget | null = document.activeElement): Promise<void>
{
  if (!lookupOpen.value)
  {
    lookupActivator = trigger instanceof HTMLElement && trigger !== document.body ? trigger : undefined
    lookupOpen.value = true
  }
  await nextTick()
  lookupPanel.value?.focusInput()
  if (uid) { lookupPanel.value?.lookupUid(uid) }
}

async function closeLookup(): Promise<void>
{
  lookupOpen.value = false
  const activator = lookupActivator
  lookupActivator = undefined
  await nextTick()
  if (!lookupOpen.value)
  {
    const target = activator?.isConnected ? activator : lookupToggle.value?.$el
    target?.focus({ preventScroll: true })
  }
}

function toggleLookup(event: MouseEvent): void
{
  if (lookupOpen.value) { void closeLookup() }
  else { void openLookup(undefined, event.currentTarget) }
}
</script>

<style scoped>
.operations-layout, .operations-results {
  display: grid;
  gap: var(--ui-layout-gap);
  min-width: 0;
}

.operations-results {
  position: relative;
  --operations-scroll-offset: calc(var(--operations-contents-height) + 12px);
}

.operations-navigation {
  position: sticky;
  top: calc(var(--v-layout-top, 0px) + 12px);
  z-index: 11;
  min-width: 0;
}

.operations-section {
  min-width: 0;
  scroll-margin-top: calc(var(--v-layout-top, 0px) + var(--operations-scroll-offset) + 16px);
}

.operations-section:focus { outline: none; }

.operations-lookup-dock {
  padding: 0;
  pointer-events: none;
}

.operations-lookup-dock-content {
  padding-block: 0 calc(12px + env(safe-area-inset-bottom));
}

.operations-lookup-dock-content > * {
  pointer-events: auto;
}

@media (min-width: 1280px) {
  .operations-results {
    margin-inline-start: 212px;
    --operations-scroll-offset: 0px;
  }

  .operations-navigation {
    position: absolute;
    inset-inline-end: calc(100% + 24px);
    inset-block: 0;
    width: 188px;
  }

  .operations-navigation > .analytics-contents {
    position: sticky;
    top: calc(var(--v-layout-top, 0px) + 12px);
  }

  .operations-lookup-toggle {
    width: 100%;
    justify-content: start;
  }
}
</style>
