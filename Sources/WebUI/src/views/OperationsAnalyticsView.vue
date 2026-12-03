<template>
  <PageHeader v-if="!previewReportId" :class="{ 'operations-history-header': historyVisible }">
    <template #heading>
      <h1 :class="historyVisible ? 'd-sr-only' : 'page-title'">{{ t('shell.nav.operationsReports') }}</h1>
      <v-tabs v-if="historyVisible" :model-value="historyType" color="primary" density="compact"
              :aria-label="t('operationsAnalytics.types.label')" @update:model-value="selectHistoryType">
        <v-tab :id="historyPanelId + '-room'" value="room" :aria-controls="historyPanelId">{{ t('operationsAnalytics.types.room') }}</v-tab>
        <v-tab :id="historyPanelId + '-user'" value="user" :aria-controls="historyPanelId">{{ t('operationsAnalytics.types.user') }}</v-tab>
      </v-tabs>
    </template>
    <v-btn v-if="requestedReport" variant="text" prepend-icon="mdi-history" @click="showHistory">
      {{ t('operationsAnalytics.history.title') }}
    </v-btn>
    <v-btn v-if="auth.canViewLiveArchives && currentScope && !pending" variant="tonal" prepend-icon="mdi-refresh"
           @click="openGeneration($event.currentTarget, reportType, currentScope, true)">
      {{ t('operationsAnalytics.regenerate') }}
    </v-btn>
    <v-btn v-if="auth.canViewLiveArchives" color="primary" class="operations-generate" :aria-label="generateLabel" :title="generateLabel"
           @click="openGeneration($event.currentTarget, reportType)">
      <v-icon icon="mdi-chart-box-outline"/>
      <span class="ms-2" :class="{ 'd-none d-sm-inline': historyVisible }">{{ generateLabel }}</span>
    </v-btn>
  </PageHeader>
  <v-alert v-if="prefillError && !previewReportId" type="error" role="alert">{{ prefillError }}</v-alert>
  <p v-if="prefilled && !previewReportId" class="text-body-2 text-medium-emphasis mb-4">{{ t('archiveData.analysis.prefill') }}</p>
  <div class="operations-layout" :class="{'operations-preview-layout': previewReportId}">
    <OperationsGenerationDialog v-if="!previewReportId && auth.canViewLiveArchives" v-model="generationOpen" :initial-query="generationScope" :catalog="displayCatalog"
                                :report-type="generationType" :regenerating="regenerating"
                                :catalog-loading="catalogLoading" :catalog-error="catalogError" :submitting="submitting"
                                :error="generationError" :room-identity="roomIdentity"
                                @submit="submit" @retry="loadCatalog" @closed="restoreGenerationFocus"/>
    <div v-if="historyVisible" :id="historyPanelId" role="tabpanel" :aria-labelledby="historyPanelId + '-' + historyType">
      <OperationsHistoryList :key="historyType" :report-type="historyType" :initial-state="historyStates[historyType]"
                             :room-identity="roomIdentity" @update:state="(state, type) => historyStates[type] = state" @open="openHistory"/>
    </div>

    <v-alert v-if="error" type="error" role="alert">
      {{ error }}
      <v-btn v-if="id" variant="text" size="small" :disabled="loading" @click="refresh">{{ t('core.errors.retry') }}</v-btn>
    </v-alert>
    <OperationsReportProgressDialog v-if="status" v-model="progressOpen" :status="status" :error="error" :loading="loading"
                                    @closed="restoreProgressFocus" @retry="refresh"/>
    <div v-if="pending && !error" class="operations-loading">
      <v-btn ref="progressTrigger" type="button" icon variant="text" size="large" :aria-label="progressLabel"
             :title="progressLabel" @click="progressOpen = true">
        <v-progress-circular color="primary" indeterminate size="32" width="3" aria-hidden="true"/>
      </v-btn>
    </div>
    <OperationsArchiveCoverage v-else-if="status && !pending" ref="coverage" tabindex="-1" :status="status" :scope="currentScope"
                               :room-identity="roomIdentity"/>
    <v-alert v-if="userError" type="error" role="alert">
      {{ userError }}
      <v-btn variant="text" size="small" :disabled="userLoading" @click="loadUserDetail">{{ t('core.errors.retry') }}</v-btn>
    </v-alert>
    <ContentCard v-else-if="userDetail === null && reportUid" :title="t('operationsAnalytics.types.user')">
      <template #suffix><span class="text-caption text-medium-emphasis">UID {{ reportUid }}</span></template>
      <p class="text-body-2 text-medium-emphasis" role="status">{{ t('operationsAnalytics.noUser') }}</p>
    </ContentCard>
    <div v-else-if="userLoading || (loading && requestedReport && !status)" class="operations-loading">
      <v-progress-circular color="primary" indeterminate :aria-label="t('operationsAnalytics.loadingReport')"/>
    </div>
    <div v-if="report && (!reportUid || userDetail)" :key="report.reportId" class="operations-results" :style="contentsStyle">
      <div v-if="!previewReportId" ref="contentsElement" class="operations-navigation">
        <AnalyticsContents :sections="sections" :scroll-offset="contentsHeight">
          <template v-if="!reportUid" #actions>
            <v-btn ref="lookupToggle" type="button" size="small" color="primary" prepend-icon="mdi-account-search-outline"
                   class="operations-lookup-toggle" :variant="lookupOpen ? 'tonal' : 'text'"
                   :aria-expanded="lookupOpen" :aria-controls="lookupOpen ? lookupPanelId : undefined" @click="toggleLookup">
              {{ t('operationsAnalytics.sections.userLookup') }}
            </v-btn>
          </template>
        </AnalyticsContents>
      </div>
      <OperationsRoomReport v-if="!reportUid" :report="report" :room-identity="roomIdentity" :read-only="Boolean(previewReportId)" @stale="refresh" @user="openLookup"/>
      <OperationsUserReport v-else-if="userDetail" :report="report" :detail="userDetail" :room-identity="roomIdentity"/>
      <section v-if="auth.canViewAnalytics" id="operations-sources" class="operations-section" tabindex="-1" :aria-label="t('archiveData.analysis.sources')">
        <OperationsReportSources :report="report" :room-identity="roomIdentity"/>
      </section>
      <v-footer v-if="!reportUid && lookupOpen" :app="!previewReportId" :order="1" tag="div" color="transparent" class="operations-lookup-dock">
        <div class="page-container operations-lookup-dock-content">
          <OperationsUserLookup :id="lookupPanelId" ref="lookupPanel" v-model:uid="lookupUid" v-model:detail="lookupUser"
                                :report="report" :room-identity="roomIdentity" :read-only="Boolean(previewReportId) || !auth.canViewLiveArchives"
                                @stale="refresh" @close="closeLookup"
                                @generate="generateFromLookup"/>
        </div>
      </v-footer>
    </div>
  </div>
</template>

<script setup lang="ts">
import { computed, nextTick, onMounted, onScopeDispose, ref, shallowRef, useId, watch, type ComponentPublicInstance } from 'vue'
import { useI18n } from 'vue-i18n'
import { useRoute, useRouter } from 'vue-router'
import { ApiError } from '@/apis/APIBase'
import { OperationsAnalyticsAPI } from '@/apis/OperationsAnalyticsAPI'
import { useOperationsAnalytics } from '@/composables/useOperationsAnalytics'
import type { AnalyticsSection } from '@/models/analyticsSection'
import type { OperationsAnalyticsQuery, OperationsAnalyticsReportType, OperationsAnalyticsRoom, OperationsAnalyticsRooms,
  OperationsAnalyticsUserDetail } from '@/models/operationsAnalytics'
import AnalyticsContents from '@/components/analytics/AnalyticsContents.vue'
import OperationsReportSources from '@/components/operationsAnalytics/OperationsReportSources.vue'
import { useAuthStore } from '@/stores/auth'
import { PERMISSIONS } from '@/models/auth'
import ContentCard from '@/components/common/ContentCard.vue'
import PageHeader from '@/components/common/PageHeader.vue'
import OperationsArchiveCoverage from '@/components/operationsAnalytics/OperationsArchiveCoverage.vue'
import OperationsGenerationDialog from '@/components/operationsAnalytics/OperationsGenerationDialog.vue'
import OperationsHistoryList from '@/components/operationsAnalytics/OperationsHistoryList.vue'
import OperationsReportProgressDialog from '@/components/operationsAnalytics/OperationsReportProgressDialog.vue'
import OperationsRoomReport from '@/components/operationsAnalytics/OperationsRoomReport.vue'
import OperationsUserLookup from '@/components/operationsAnalytics/OperationsUserLookup.vue'
import OperationsUserReport from '@/components/operationsAnalytics/OperationsUserReport.vue'
import { initialHistoryState } from '@/components/operationsAnalytics/operationsHistoryState'
import type { OperationsRoomIdentity } from '@/components/operationsAnalytics/reportDisplay'

const { t } = useI18n()
const route = useRoute()
const router = useRouter()
const props = defineProps<{previewReportId?: string}>()
const auth = useAuthStore()
const canViewSnapshots = computed(() => auth.hasPermission(PERMISSIONS.viewLiveArchives))
const prefillError = ref('')
const prefilled = ref(false)
let prefillController: AbortController | undefined
const { id, status, loading, error, createError, pending, report, clear, create, open, refresh } = useOperationsAnalytics(Boolean(props.previewReportId))
const catalog = shallowRef<OperationsAnalyticsRooms>()
const catalogLoading = ref(false)
const catalogError = ref('')
const generationOpen = ref(false)
const generationScope = shallowRef<OperationsAnalyticsQuery>()
const generationType = ref<OperationsAnalyticsReportType>('room')
const regenerating = ref(false)
const generationError = ref('')
const submitting = ref(false)
let generationActivator: HTMLElement | undefined
let generationProgressId: string | undefined
const progressOpen = ref(false)
const progressTrigger = ref<ComponentPublicInstance>()
const coverage = ref<ComponentPublicInstance>()
const progressLabel = computed(() => t('operationsAnalytics.progress.details'))
const submittedScope = shallowRef<OperationsAnalyticsQuery>()
const currentScope = computed(() => status.value?.query ?? report.value?.query ?? submittedScope.value)
const historyPanelId = useId()
const historyStates = { room: initialHistoryState(), user: initialHistoryState() }
const historyType = computed<OperationsAnalyticsReportType>(() => route.query.type === 'user' ? 'user' : 'room')
const reportType = computed<OperationsAnalyticsReportType>(() =>
  currentScope.value ? (currentScope.value.uid ? 'user' : 'room') : historyType.value)
const generateLabel = computed(() => t(reportType.value === 'user' ? 'operationsAnalytics.generateUserReport' : 'operationsAnalytics.generate'))
const reportUid = computed(() => report.value?.query.uid)
const userDetail = shallowRef<OperationsAnalyticsUserDetail | null>()
const userLoading = ref(false)
const userError = ref('')
const lookupUser = shallowRef<OperationsAnalyticsUserDetail>()
const lookupUid = ref('')
const lookupOpen = ref(false)
const lookupPanelId = useId()
const lookupPanel = ref<InstanceType<typeof OperationsUserLookup>>()
const lookupToggle = ref<ComponentPublicInstance>()
let lookupActivator: HTMLElement | undefined
const contentsElement = ref<HTMLElement>()
const contentsHeight = ref(0)
const contentsStyle = computed(() => ({ '--operations-contents-height': contentsHeight.value + 'px' }))
let catalogController: AbortController | undefined
let userController: AbortController | undefined
const requestedReport = computed(() => props.previewReportId ?? (typeof route.query.report === 'string' ? route.query.report : ''))
const historyVisible = computed(() => !requestedReport.value && !id.value)
const catalogRooms = computed(() => new Map((catalog.value?.rooms ?? []).map(room => [room.id, room])))
const snapshotRooms = computed(() => new Map((status.value?.rooms ?? []).map(room => [room.id, room])))
const displayCatalog = computed(() => catalog.value && {
  ...catalog.value,
  rooms: catalog.value.rooms.map(room => ({ ...room, name: displayRoomName(room, room.id) })),
})
const sections = computed<AnalyticsSection[]>(() => [
  { id: 'operations-overview', title: t('operationsAnalytics.sections.overview') },
  ...(!reportUid.value && (report.value?.query.roomIds.length ?? 0) > 1
    ? [{ id: 'operations-audience', title: t('operationsAnalytics.sections.audience') }] : []),
  ...(!reportUid.value && report.value?.activityInsights
    ? [{ id: 'operations-activity', title: t('operationsAnalytics.activity.title') }] : []),
  ...(!reportUid.value && canViewSnapshots.value ? [{ id: 'operations-medals', title: t('audienceMedals.title') }] : []),
  ...(!reportUid.value && canViewSnapshots.value ? [{ id: 'operations-guards', title: t('operationsAnalytics.guards.title') }] : []),
  { id: 'operations-value-flow', title: t('operationsAnalytics.sections.valueFlow') },
  ...(!reportUid.value ? [{ id: 'operations-users', title: t('operationsAnalytics.sections.users') }] : []),
  ...(auth.canViewAnalytics ? [{ id: 'operations-sources', title: t('archiveData.analysis.sources') }] : []),
])

watch(requestedReport, value =>
{
  if (value !== id.value) { progressOpen.value = false }
  if (!value)
  {
    clear()
    submittedScope.value = undefined
    return
  }
  if (value !== id.value)
  {
    submittedScope.value = undefined
    void open(value)
  }
}, { immediate: true })
watch(() => report.value?.reportId, () =>
{
  lookupUser.value = undefined
  lookupUid.value = ''
  lookupOpen.value = false
  lookupActivator = undefined
})
watch(pending, value => { if (!value) { progressOpen.value = false } })
watch([() => report.value?.reportId, () => report.value?.fingerprint, reportUid],
  () => void loadUserDetail(), { flush: 'sync' })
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
onMounted(() => { if (!props.previewReportId) { void loadCatalog() } })
watch(() => route.query.sessionId, async value =>
{
  prefillController?.abort()
  prefilled.value = false
  prefillError.value = ''
  if (props.previewReportId || requestedReport.value || typeof value !== 'string' || !value || !auth.canViewAnalytics) { return }
  prefillController = new AbortController()
  const { signal } = prefillController
  try
  {
    const scope = await OperationsAnalyticsAPI.sessionScope(value, signal)
    if (!signal.aborted)
    {
      prefilled.value = true
      openGeneration(null, 'room', scope)
    }
  }
  catch (cause)
  {
    if (!signal.aborted) { prefillError.value = cause instanceof Error ? cause.message : t('archiveData.analysis.sessionScopeFailed') }
  }
}, { immediate: true })
onScopeDispose(() =>
{
  prefillController?.abort()
  catalogController?.abort()
  userController?.abort()
})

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

async function loadUserDetail(): Promise<void>
{
  userController?.abort()
  userDetail.value = undefined
  userError.value = ''
  const reportId = report.value?.reportId
  const uid = reportUid.value
  userLoading.value = Boolean(reportId && uid)
  if (!reportId || !uid) { return }

  userController = new AbortController()
  const { signal } = userController
  try
  {
    const detail = await OperationsAnalyticsAPI.lookup(reportId, uid, signal)
    if (!signal.aborted) { userDetail.value = detail ?? null }
  }
  catch (value)
  {
    if (!signal.aborted)
    {
      userError.value = value instanceof Error ? value.message : t('operationsAnalytics.loadFailed')
      if (value instanceof ApiError && [401, 403, 404, 409].includes(value.status)) { void refresh() }
    }
  }
  finally
  {
    if (!signal.aborted) { userLoading.value = false }
  }
}

function openGeneration(activator: EventTarget | null, type: OperationsAnalyticsReportType,
  scope?: OperationsAnalyticsQuery, regenerate = false): void
{
  if (!auth.canViewLiveArchives) { return }
  generationActivator = activator instanceof HTMLElement ? activator : undefined
  generationProgressId = undefined
  generationScope.value = scope
  generationType.value = type
  regenerating.value = regenerate
  generationError.value = ''
  generationOpen.value = true
}

function restoreGenerationFocus(): void
{
  if (generationOpen.value) { return }
  const progressId = generationProgressId
  generationProgressId = undefined
  if (progressId && progressId === requestedReport.value && pending.value)
  {
    progressOpen.value = true
    return
  }
  if (generationActivator?.isConnected)
  {
    generationActivator.focus({ preventScroll: true })
  }
  else
  {
    restoreProgressFocus()
  }
}

function restoreProgressFocus(): void
{
  if (progressOpen.value) { return }
  const target = progressTrigger.value?.$el ?? coverage.value?.$el
  if (target instanceof HTMLElement) { target.focus({ preventScroll: true }) }
}

async function submit(query: OperationsAnalyticsQuery): Promise<void>
{
  if (submitting.value || !auth.canViewLiveArchives) { return }
  submitting.value = true
  generationError.value = ''
  try
  {
    if (!await create(query))
    {
      generationError.value = createError.value
      return
    }
    submittedScope.value = query
    if (id.value && route.path === '/operations-analytics' && requestedReport.value !== id.value)
    {
      await openHistory(id.value, query.uid ? 'user' : 'room')
    }
    generationProgressId = pending.value ? id.value : undefined
    generationOpen.value = false
  }
  finally
  {
    submitting.value = false
  }
}

function selectHistoryType(type: unknown): void
{
  if ((type === 'room' || type === 'user') && type !== historyType.value)
  {
    void router.push({ query: { ...route.query, type: type === 'user' ? type : undefined } })
  }
}

function openHistory(reportId: string, type = reportType.value)
{
  return router.push({ query: { ...route.query, type: type === 'user' ? type : undefined, report: reportId,
    aiJob: undefined, aiTurn: undefined, sessionId: undefined } })
}

function showHistory()
{
  return router.push({ query: { ...route.query, type: reportType.value === 'user' ? 'user' : undefined, report: undefined,
    aiJob: undefined, aiTurn: undefined, sessionId: undefined } })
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

function generateFromLookup(uid: string, trigger: EventTarget | null): void
{
  if (currentScope.value) { openGeneration(trigger, 'user', { ...currentScope.value, uid }) }
}
</script>

<style scoped>
.operations-history-header {
  flex-wrap: nowrap;
  gap: 8px;
  margin-bottom: var(--ui-layout-gap);
}

.operations-history-header :deep(.page-actions) {
  flex: none;
  width: auto;
}

@media (max-width: 600px) {
  .operations-history-header .operations-generate {
    min-width: 36px;
    padding-inline: 0;
  }
}

.operations-layout, .operations-results {
  display: grid;
  gap: var(--ui-layout-gap);
  min-width: 0;
}

.operations-loading {
  display: grid;
  min-height: 8rem;
  place-items: center;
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

.operations-results > :deep(.operations-section) {
  min-width: 0;
  scroll-margin-top: calc(var(--v-layout-top, 0px) + var(--operations-scroll-offset) + 16px);
}

.operations-results > :deep(.operations-section:focus) { outline: none; }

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
.operations-preview-layout .operations-results { margin-inline-start: 0; }
.operations-preview-layout .operations-lookup-dock { grid-row: 1; }
</style>
