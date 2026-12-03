<template>
  <PageHeader :title="t('views.targets.title')">
    <v-btn v-if="tab === 'targets'" color="primary" prepend-icon="mdi-plus" :disabled="!streamers || !accounts" @click="openCreate">
      {{ t('views.targets.add') }}
      <template v-if="streamers && !accounts && !accountsError" #append>
        <v-progress-circular indeterminate size="16" width="2" :aria-label="t('views.targets.bilibiliAccount')"/>
      </template>
    </v-btn>
  </PageHeader>
  <div class="collection-tabs mb-6">
    <v-tabs v-model="tab" color="primary" show-arrows>
      <v-tab value="targets" :disabled="settingsPanel?.busy">{{ t('views.targets.targetsTab') }}</v-tab>
      <v-tab value="settings" :disabled="settingsPanel?.busy">{{ t('views.targets.settingsTab') }}</v-tab>
    </v-tabs>
    <div v-if="tab === 'settings'" class="collection-tab-actions">
      <v-menu location="bottom end">
        <template #activator="{ props }">
          <v-btn v-bind="props" color="primary" variant="tonal" type="button" append-icon="mdi-menu-down"
                 :aria-label="bulkActionLabel" :title="bulkActionLabel"
                 :loading="settingsPanel?.operation === 'refresh'" :disabled="!settingsPanel?.canSave || settingsPanel.busy">
            <v-icon class="collection-menu-icon" icon="mdi-playlist-play"/>
            <span class="collection-menu-label">{{ bulkActionLabel }}</span>
          </v-btn>
        </template>
        <v-list density="compact" :aria-label="t('views.targets.bulkScope')">
          <v-list-subheader>{{ t('views.targets.bulkScope') }}</v-list-subheader>
          <v-list-item :title="t('views.targets.collectAll')" @click="settingsPanel?.submitRefresh()"/>
          <v-list-item v-for="kind in ARCHIVE_SNAPSHOT_KINDS" :key="kind" :title="t('archiveData.kinds.' + kind)"
                       :disabled="!settingsPanel?.enabledKinds.includes(kind)" @click="settingsPanel?.submitRefresh(kind)"/>
        </v-list>
      </v-menu>
      <v-btn class="collection-save" color="primary" type="submit" :form="settingsFormId" :loading="settingsPanel?.operation === 'save'"
             :aria-label="t('views.common.save')" :title="t('views.common.save')"
             :disabled="!settingsPanel?.canSave || settingsPanel.busy">
        <v-icon class="d-sm-none" icon="mdi-content-save-outline"/>
        <span class="d-none d-sm-inline">{{ t('views.common.save') }}</span>
      </v-btn>
    </div>
  </div>
  <CollectionSettingsPanel v-if="tab === 'settings'" ref="settingsPanel" :form-id="settingsFormId"/>
  <template v-else>
  <v-alert v-if="error" type="error" class="mb-6">{{ error }}</v-alert>
  <ContentLoadError v-if="targetsError" :message="`${t('views.targets.monitored')} · ${targetsError}`" class="mb-6" @retry="loadTargets"/>
  <ContentLoadError v-if="accountsError" :message="`${t('views.targets.bilibiliAccount')} · ${accountsError}`" class="mb-6" @retry="loadAccounts"/>
  <span v-if="initialLoading" class="d-sr-only" role="status" aria-busy="true">{{ t('core.loading') }}</span>
  <div v-if="streamers || initialLoading" class="summary-grid mb-6" :aria-busy="initialLoading">
    <v-card v-for="stat in summary" :key="stat.title" class="card-content">
      <div class="stat-label">{{ t(stat.title) }}</div>
      <div class="stat-value mt-2">
        <SkeletonBlock v-if="initialLoading" width="2ch"/>
        <template v-else>{{ formatNumber(stat.value) }}</template>
      </div>
    </v-card>
  </div>
  <v-card v-if="initialLoading || targets.length" :aria-busy="initialLoading">
    <v-data-table
      class="targets-table"
      :mobile="false"
      :headers="headers"
      :items="tableRows"
      :row-props="initialLoading ? { 'aria-hidden': true } : undefined"
      :items-per-page="25"
      :items-per-page-options="[25, 50, 100]"
      :aria-label="t('views.targets.title')"
      item-value="id"
    >
      <template #item.name="{ item: target }">
        <div class="d-flex align-center ga-3">
          <v-avatar size="40" color="surface-variant">
            <v-img v-if="'roomId' in target" :src="MediaAPI.avatar(target.id)"/>
            <SkeletonBlock v-else width="40px" height="40px" rounded="50%"/>
          </v-avatar>
          <div v-if="'roomId' in target" class="target-description">
            <router-link v-if="auth.canViewRecordings && target.isMonitored" :to="`/streamers/${target.id}`" class="font-weight-medium">
              {{ target.name || target.roomId }}
            </router-link>
            <span v-else class="font-weight-medium">{{ target.name || target.roomId }}</span>
            <div class="text-caption muted mt-1">
              {{ target.roomId }}
            </div>
            <div v-if="target.error" class="text-caption text-error mt-2">{{ target.error }}</div>
          </div>
          <div v-else>
            <SkeletonBlock width="8ch"/>
            <div class="text-caption mt-1"><SkeletonBlock width="7ch"/></div>
          </div>
        </div>
      </template>
      <template #item.state="{ item }">
        <StatusChip v-if="'state' in item && (item.videoEnabled || item.liveDataEnabled)"
                    :status="item.state === 'Recording' && !item.videoEnabled ? 'Live' : item.state"/>
        <span v-else-if="'state' in item">—</span>
        <SkeletonBlock v-else width="4em" height="26px" rounded="8px"/>
      </template>
      <template #item.accountId="{ item, value }">
        <SkeletonBlock v-if="!('roomId' in item) || (item.accountId && !accounts && !accountsError)" width="8ch"/>
        <template v-else>{{ value }}</template>
      </template>
      <template #item.quality="{ item }">
        <template v-if="'roomId' in item">{{ qualityOptions.find(option => option.value === item.quality)?.title || t('views.common.globalSettings') }}</template>
        <SkeletonBlock v-else width="7ch"/>
      </template>
      <template #item.videoEnabled="{ item }">
        <v-switch v-if="'roomId' in item" :model-value="targetSwitchValue(item, 'videoEnabled')" :disabled="busy || saveBusy" density="compact" hide-details
                  :aria-label="t('views.targets.enableVideoTarget', { name: item.name || item.roomId })"
                  @update:model-value="toggleCapture(item, 'videoEnabled', !!$event)"/>
        <SkeletonBlock v-else width="40px" height="20px" rounded="10px"/>
      </template>
      <template #item.liveDataEnabled="{ item }">
        <v-switch v-if="'roomId' in item" :model-value="targetSwitchValue(item, 'liveDataEnabled')" :disabled="busy || saveBusy" density="compact" hide-details
                  :aria-label="t('views.targets.enableLiveDataTarget', { name: item.name || item.roomId })"
                  @update:model-value="toggleCapture(item, 'liveDataEnabled', !!$event)"/>
        <SkeletonBlock v-else width="40px" height="20px" rounded="10px"/>
      </template>
      <template #item.dataCollectionEnabled="{ item }">
        <div v-if="'roomId' in item" class="target-collection">
          <v-switch :model-value="targetSwitchValue(item, 'dataCollectionEnabled')" :disabled="busy || saveBusy" density="compact" hide-details
                    :aria-label="t('views.targets.enablePlatformTarget', { name: item.name || item.roomId })"
                    @update:model-value="togglePlatform(item, !!$event)"/>
          <v-btn icon="mdi-format-list-bulleted" variant="text" size="small" :aria-label="t('views.targets.collectionDetails', { name: item.name || item.roomId })"
                 @click="platformTarget = item"/>
        </div>
        <SkeletonBlock v-else width="40px" height="20px" rounded="10px"/>
      </template>
      <template #item.actions="{ item }">
        <div v-if="'roomId' in item" class="action-buttons">
          <v-btn icon="mdi-pencil-outline" size="small" variant="text" :aria-label="t('views.targets.edit')" :disabled="!accounts || busy || saveBusy"
                 @click="openEdit(item)"/>
          <v-btn v-if="item.isMonitored" icon="mdi-delete-outline" size="small" variant="text" :aria-label="t('views.targets.remove')"
                 @click="deleteTarget = item"/>
        </div>
        <div v-else class="action-buttons">
          <SkeletonBlock v-for="icon in 2" :key="icon" width="40px" height="40px" rounded="50%"/>
        </div>
      </template>
      <template v-if="initialLoading" #bottom>
        <div class="d-flex align-center justify-end ga-6 px-5 py-5" aria-hidden="true"><SkeletonBlock width="12ch"/><SkeletonBlock width="6ch"/></div>
      </template>
    </v-data-table>
  </v-card>
  <EmptyState v-else-if="streamers" :title="t('views.targets.empty')" icon="mdi-record-circle-outline">
    <v-btn color="primary" prepend-icon="mdi-plus" :disabled="!accounts" @click="openCreate">{{ t('views.targets.add') }}</v-btn>
  </EmptyState>
  <TargetAddDialog v-if="createOpen && accounts" v-model="createOpen" :accounts="accounts"
                   :monitored-room-ids="targets.map(target => String(target.roomId))" @added="onTargetAdded"/>
  <v-dialog :model-value="!!platformTarget" max-width="780" scrollable :persistent="platformBusy" :aria-labelledby="platformTitleId"
            @update:model-value="!$event && (platformTarget = undefined)">
    <ArchiveCollectionPanel v-if="platformTarget" :key="platformTarget.id" :streamer-id="platformTarget.id"
                            :title-id="platformTitleId" :title="t('views.targets.collectionDetails', { name: platformTarget.name || platformTarget.roomId })"
                            @busy="platformBusy = $event" @close="platformTarget = undefined"/>
  </v-dialog>
  <v-dialog v-model="editOpen" max-width="620" :persistent="saveBusy" :aria-label="t('views.targets.edit')">
    <ContentCard :title="t('views.targets.edit')">
      <form class="form-stack" @submit.prevent="saveEdit">
        <v-select v-model="form.accountId" :label="t('views.targets.bilibiliAccount')"
                  :disabled="saveBusy" :items="[{ title: t('views.targets.defaultAccount'), value: null }, ...(accounts ?? []).map(account => ({ title: account.userName, value: account.id }))]"/>
        <TargetCollectionFields v-model:video-enabled="form.videoEnabled" v-model:live-data-enabled="form.liveDataEnabled"
                                v-model:data-collection-enabled="form.dataCollectionEnabled" :disabled="saveBusy"/>
        <v-select v-if="form.videoEnabled" v-model="form.quality" :label="t('views.common.quality')" :disabled="saveBusy"
                  :items="[{ title: t('views.common.globalSettings'), value: null }, ...qualityOptions]"/>
        <v-text-field v-if="form.videoEnabled" v-model.number="form.segmentGiB" :label="t('views.targets.segmentSize')" type="number" min="0" :disabled="saveBusy"
                      step="0.5"/>
        <v-alert v-if="saveError" type="error">{{ saveError }}</v-alert>
        <CardActions embedded>
          <v-btn variant="text" :disabled="saveBusy" @click="editOpen = false">{{ t('views.common.cancel') }}</v-btn>
          <v-btn color="primary" type="submit" :loading="saveBusy">{{ t('views.common.save') }}</v-btn>
        </CardActions>
      </form>
    </ContentCard>
  </v-dialog>
  <ConfirmDialog :model-value="!!deleteTarget" :title="t('views.targets.removeConfirm')" :message="deleteTarget?.name"
                 :action-label="t('views.targets.remove')" :busy="busy" :error="error"
                 @update:model-value="!$event && (deleteTarget = undefined)" @confirm="removeTarget"/>
  </template>
</template>

<script setup lang="ts">
import {useI18n} from 'vue-i18n'
import ContentCard from '@/components/common/ContentCard.vue'
import TargetCollectionFields from '@/components/targets/TargetCollectionFields.vue'
import CardActions from '@/components/common/CardActions.vue'
import SkeletonBlock from '@/components/common/SkeletonBlock.vue'
import ContentLoadError from '@/components/common/ContentLoadError.vue'
import {computed, onScopeDispose, reactive, ref, useId, useTemplateRef, watch} from 'vue'
import {useRoute, useRouter} from 'vue-router'
import {formatNumber} from '@/utilities/format'
import {MediaAPI} from '@/apis/MediaAPI'
import {CollectionManagementAPI} from '@/apis/CollectionManagementAPI'
import {ArchiveSnapshotsAPI} from '@/apis/ArchiveSnapshotsAPI'
import {useAction} from '@/composables/useAction'
import {useContentResource} from '@/composables/useContentResource'
import {usePolling} from '@/composables/usePolling'
import type {CollectionCapturePatch, CollectionTarget} from '@/models/dataCollection'
import {ARCHIVE_SNAPSHOT_KINDS} from '@/models/archiveSnapshots'
import {QUALITY_OPTIONS} from '@/models/settings'
import PageHeader from '@/components/common/PageHeader.vue'
import EmptyState from '@/components/common/EmptyState.vue'
import ConfirmDialog from '@/components/common/ConfirmDialog.vue'
import StatusChip from '@/components/common/StatusChip.vue'
import TargetAddDialog from '@/components/targets/TargetAddDialog.vue'
import CollectionSettingsPanel from '@/components/targets/CollectionSettingsPanel.vue'
import ArchiveCollectionPanel from '@/components/archives/ArchiveCollectionPanel.vue'
import {useAuthStore} from '@/stores/auth'

const {t} = useI18n()
const auth = useAuthStore()
const route = useRoute()
const router = useRouter()
const settingsFormId = useId()
const settingsPanel = useTemplateRef<InstanceType<typeof CollectionSettingsPanel>>('settingsPanel')
const bulkActionLabel = computed(() => t(settingsPanel.value?.dirty ? 'views.targets.saveAndCollect' : 'views.targets.bulkCollect'))
const tab = computed({
  get: () => route.query.tab === 'settings' ? 'settings' : 'targets',
  set: (value: string) => { void router.replace({ query: { ...route.query, tab: value === 'settings' ? value : undefined } }) },
})

const qualityOptions = computed(() => QUALITY_OPTIONS.map(item => ({value: item.value, title: t(item.titleKey)})))
const streamers = ref<CollectionTarget[]>()
const targetsError = ref('')
const targets = computed(() => streamers.value?.filter(target => target.isMonitored || target.videoEnabled || target.liveDataEnabled || target.dataCollectionEnabled) ?? [])
const summary = computed(() => [
  {title: 'views.targets.recording', value: targets.value.filter(item => item.videoEnabled && item.state === 'Recording').length},
  {title: 'views.targets.platformEnabled', value: targets.value.filter(item => item.dataCollectionEnabled).length},
  {title: 'views.targets.monitored', value: targets.value.length},
])
type TargetRow = CollectionTarget | {id: string; placeholder: true}
const placeholderRows: TargetRow[] = [1, 2, 3].map(index => ({id: `loading-${index}`, placeholder: true}))
const initialLoading = computed(() => !streamers.value && !targetsError.value)
const tableRows = computed<TargetRow[]>(() => initialLoading.value ? placeholderRows : targets.value)
const {data: accounts, error: accountsError, load: loadAccounts} = useContentResource(CollectionManagementAPI.accounts)
const accountNames = computed(() => new Map(accounts.value?.map(account => [account.id, account.userName])))
const headers = computed(() => [
  {
    key: 'name',
    title: t('views.common.streamer'),
    width: '20%',
    value: (target: TargetRow) => 'roomId' in target ? target.name || String(target.roomId) : '',
    cellProps: {class: 'py-5'}
  },
  {key: 'state', title: t('views.common.status'), width: '10%'},
  {
    key: 'accountId', title: t('views.targets.account'), width: '14%',
    value: (target: TargetRow) => {
      if (!('roomId' in target) || (target.accountId && !accounts.value)) {
        return '—'
      }
      return accountNames.value.get(target.accountId ?? '') || t('views.targets.default')
    },
    cellProps: {class: 'text-body-2 muted'},
  },
  {key: 'quality', title: t('views.common.quality'), width: '10%', cellProps: {class: 'text-body-2 muted'}},
  {key: 'videoEnabled', title: t('views.targets.videoCollection'), width: '10%', value: (target: TargetRow) => 'roomId' in target ? Number(target.videoEnabled) : undefined},
  {key: 'liveDataEnabled', title: t('views.targets.liveDataCollection'), width: '12%', value: (target: TargetRow) => 'roomId' in target ? Number(target.liveDataEnabled) : undefined},
  {key: 'dataCollectionEnabled', title: t('views.targets.platformCollection'), width: '16%', value: (target: TargetRow) => 'roomId' in target ? Number(target.dataCollectionEnabled === true) : undefined},
  {key: 'actions', title: '', width: '8%', sortable: false},
])
const createOpen = ref(false)
const editOpen = ref(false)
const editing = ref<CollectionTarget>()
const deleteTarget = ref<CollectionTarget>()
const platformTarget = ref<CollectionTarget>()
const platformBusy = ref(false)
const platformTitleId = useId()
const form = reactive({
  accountId: null as string | null,
  videoEnabled: true,
  liveDataEnabled: false,
  dataCollectionEnabled: false,
  quality: null as number | null,
  segmentGiB: null as number | null
})
let captureBaseline: Required<CollectionCapturePatch> | undefined
let platformBaseline = false
type CaptureField = 'videoEnabled' | 'liveDataEnabled' | 'dataCollectionEnabled'
const pendingSwitch = ref<{ id: string; field: CaptureField; value: boolean }>()
const {busy, error, run} = useAction()
const {busy: saveBusy, error: saveError, run: runSave} = useAction()

let targetRequest = 0
let disposed = false
let targetController: AbortController | undefined

async function loadTargets(): Promise<void> {
  if (disposed || busy.value || saveBusy.value) {
    return
  }
  const request = ++targetRequest
  targetController?.abort()
  targetController = new AbortController()
  targetsError.value = ''
  try {
    const result = await CollectionManagementAPI.targets(targetController.signal)
    if (!disposed && request === targetRequest) {
      streamers.value = result
    }
  } catch (value) {
    if (request === targetRequest) {
      targetsError.value = value instanceof Error ? value.message : t('components.common.operationFailed')
    }
  }
}

function openCreate(): void {
  createOpen.value = true
}

function onTargetAdded(target: CollectionTarget): void {
  if (!streamers.value) {
    return
  }
  targetRequest++
  targetController?.abort()
  const index = streamers.value.findIndex(item => item.id === target.id)
  if (index < 0) {
    streamers.value.push(target)
  } else {
    streamers.value[index] = target
  }
}

function openEdit(target: CollectionTarget): void {
  if (busy.value || saveBusy.value) { return }
  editing.value = target
  captureBaseline = {
    videoEnabled: target.videoEnabled, liveDataEnabled: target.liveDataEnabled, accountId: target.accountId ?? null,
    quality: target.quality ?? null, segmentBytes: target.segmentBytes && target.segmentBytes > 0 ? target.segmentBytes : null,
  }
  platformBaseline = target.dataCollectionEnabled === true
  Object.assign(form, {
    accountId: target.accountId ?? null,
    videoEnabled: target.videoEnabled,
    liveDataEnabled: target.liveDataEnabled,
    dataCollectionEnabled: platformBaseline,
    quality: target.quality ?? null,
    segmentGiB: target.segmentBytes ? target.segmentBytes / 1024 ** 3 : null
  })
  saveError.value = ''
  editOpen.value = true
}

async function saveEdit(): Promise<void> {
  const target = editing.value
  if (!target || !captureBaseline || saveBusy.value || busy.value) {
    return
  }
  await runSave(async () => {
    targetRequest++
    targetController?.abort()
    const patch: CollectionCapturePatch = {}
    const baseline = captureBaseline!
    const segmentBytes = form.segmentGiB && form.segmentGiB > 0 ? Math.round(form.segmentGiB * 1024 ** 3) : null
    if (form.videoEnabled !== baseline.videoEnabled) { patch.videoEnabled = form.videoEnabled }
    if (form.liveDataEnabled !== baseline.liveDataEnabled) { patch.liveDataEnabled = form.liveDataEnabled }
    if (form.accountId !== baseline.accountId) { patch.accountId = form.accountId }
    if (form.quality !== baseline.quality) { patch.quality = form.quality }
    if (segmentBytes !== baseline.segmentBytes) { patch.segmentBytes = segmentBytes }
    if (Object.keys(patch).length) {
      const updated = await CollectionManagementAPI.updateCapture(target.id, patch)
      if (disposed) { return }
      onTargetAdded(updated)
      captureBaseline = {...baseline, ...patch}
    }
    if (form.dataCollectionEnabled !== platformBaseline) {
      const result = await ArchiveSnapshotsAPI.setCollection(target.id, form.dataCollectionEnabled)
      if (disposed) { return }
      updatePlatformState(target.id, result.enabled)
      platformBaseline = result.enabled
    }
    editOpen.value = false
  })
}

function targetSwitchValue(target: CollectionTarget, field: CaptureField): boolean {
  const draft = pendingSwitch.value
  return draft?.id === target.id && draft.field === field ? draft.value : target[field] === true
}

async function toggleCapture(target: CollectionTarget, field: 'videoEnabled' | 'liveDataEnabled', enabled: boolean): Promise<void> {
  if (busy.value || saveBusy.value || enabled === target[field]) { return }
  targetRequest++
  targetController?.abort()
  pendingSwitch.value = {id: target.id, field, value: enabled}
  await run(async () => {
    const updated = await CollectionManagementAPI.updateCapture(target.id, {[field]: enabled})
    if (!disposed) { onTargetAdded(updated) }
  })
  pendingSwitch.value = undefined
}

function updatePlatformState(id: string, enabled: boolean): void {
  const target = streamers.value?.find(item => item.id === id)
  if (target) { onTargetAdded({...target, dataCollectionEnabled: enabled}) }
}

async function togglePlatform(target: CollectionTarget, enabled: boolean): Promise<void> {
  if (busy.value || saveBusy.value || enabled === (target.dataCollectionEnabled === true)) { return }
  targetRequest++
  targetController?.abort()
  pendingSwitch.value = {id: target.id, field: 'dataCollectionEnabled', value: enabled}
  await run(async () => {
    const result = await ArchiveSnapshotsAPI.setCollection(target.id, enabled)
    if (!disposed) { updatePlatformState(target.id, result.enabled) }
  })
  pendingSwitch.value = undefined
}

async function removeTarget(): Promise<void> {
  if (!deleteTarget.value) {
    return
  }
  const removed = await run(async () => {
    await MediaAPI.deleteStreamer(deleteTarget.value!.id);
    deleteTarget.value = undefined;
    return true
  })
  if (removed) { await loadTargets() }
}

async function loadTargetPage(): Promise<void> {
  if (tab.value === 'targets' && !busy.value && !saveBusy.value) { await Promise.all([loadTargets(), loadAccounts()]) }
}
watch(tab, loadTargetPage)
usePolling(loadTargetPage, 10000)
onScopeDispose(() => {
  disposed = true
  targetRequest++
  targetController?.abort()
})
</script>

<style scoped>
.collection-tabs {
  display: flex;
  align-items: center;
  gap: 12px;
}

.collection-tabs :deep(.v-tabs) {
  flex: 1;
  min-width: 0;
}

.collection-tab-actions {
  display: flex;
  gap: 8px;
  flex: none;
}

.collection-menu-icon {
  display: none;
}

@media (max-width: 599.98px) {
  .collection-tabs,
  .collection-tab-actions {
    gap: 4px;
  }

  .collection-tabs :deep(.v-tab) {
    min-width: 0;
    padding-inline: 6px;
  }

  .collection-tab-actions .v-btn {
    padding-inline: 8px;
  }

  .collection-save {
    min-width: 36px;
  }
}

@media (max-width: 374px) {
  .collection-menu-icon {
    display: inline-flex;
  }

  .collection-menu-label {
    display: none;
  }
}

.targets-table :deep(.v-table__wrapper > table) {
  min-width: 58rem;
  table-layout: fixed;
}

.target-collection {
  display: flex;
  align-items: center;
  gap: 4px;
}

.target-description {
  min-width: 0;
  overflow-wrap: anywhere;
}
</style>
