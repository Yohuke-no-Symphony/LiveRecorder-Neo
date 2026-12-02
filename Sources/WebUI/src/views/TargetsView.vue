<template>
  <PageHeader :title="t('views.targets.title')">
    <v-btn color="primary" prepend-icon="mdi-plus" :disabled="!streamers || !accounts" @click="openCreate">
      {{ t('views.targets.add') }}
      <template v-if="streamers && !accounts && !accountsError" #append>
        <v-progress-circular indeterminate size="16" width="2" :aria-label="t('views.targets.bilibiliAccount')"/>
      </template>
    </v-btn>
  </PageHeader>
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
            <router-link :to="`/streamers/${target.id}`" class="font-weight-medium">{{ target.name || target.roomId }}
            </router-link>
            <div class="text-caption muted mt-1">{{ target.roomId }}</div>
            <div v-if="target.error" class="text-caption text-error mt-2">{{ target.error }}</div>
          </div>
          <div v-else>
            <SkeletonBlock width="8ch"/>
            <div class="text-caption mt-1"><SkeletonBlock width="7ch"/></div>
          </div>
        </div>
      </template>
      <template #item.state="{ item }">
        <StatusChip v-if="'state' in item" :status="item.state"/>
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
      <template #item.enabled="{ item }">
        <v-switch v-if="'enabled' in item" :model-value="item.enabled" :disabled="busy" density="compact"
                  :aria-label="t('views.targets.enableTarget', { name: item.name })"
                  @update:model-value="toggle(item, !!$event)"/>
        <SkeletonBlock v-else width="40px" height="20px" rounded="10px"/>
      </template>
      <template #item.actions="{ item }">
        <div v-if="'roomId' in item" class="action-buttons">
          <v-btn icon="mdi-pencil-outline" size="small" variant="text" :aria-label="t('views.targets.edit')" :disabled="!accounts"
                 @click="openEdit(item)"/>
          <v-btn icon="mdi-delete-outline" size="small" variant="text" :aria-label="t('views.targets.remove')"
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
  <v-dialog v-model="editOpen" max-width="540" :aria-label="t('views.targets.edit')">
    <ContentCard :title="t('views.targets.edit')">
      <form class="form-stack" @submit.prevent="saveEdit">
        <v-select v-model="form.accountId" :label="t('views.targets.bilibiliAccount')"
                  :items="[{ title: t('views.targets.defaultAccount'), value: null }, ...(accounts ?? []).map(account => ({ title: account.userName, value: account.id }))]"/>
        <v-select v-model="form.quality" :label="t('views.common.quality')"
                  :items="[{ title: t('views.common.globalSettings'), value: null }, ...qualityOptions]"/>
        <v-select v-model="form.recordDanmu" :label="t('views.targets.recordDanmu')"
                  :items="[{ title: t('views.common.globalSettings'), value: null }, { title: t('views.targets.record'), value: true }, { title: t('views.targets.doNotRecord'), value: false }]"/>
        <v-text-field v-model.number="form.segmentGiB" :label="t('views.targets.segmentSize')" type="number" min="0"
                      step="0.5"/>
        <v-switch v-model="form.enabled" :label="t('views.targets.enableRecording')"/>
        <v-alert v-if="saveError" type="error">{{ saveError }}</v-alert>
        <CardActions embedded>
          <v-btn variant="text" @click="editOpen = false">{{ t('views.common.cancel') }}</v-btn>
          <v-btn color="primary" type="submit" :loading="saveBusy">{{ t('views.common.save') }}</v-btn>
        </CardActions>
      </form>
    </ContentCard>
  </v-dialog>
  <ConfirmDialog :model-value="!!deleteTarget" :title="t('views.targets.removeConfirm')" :message="deleteTarget?.name"
                 :action-label="t('views.targets.remove')" :busy="busy" :error="error"
                 @update:model-value="!$event && (deleteTarget = undefined)" @confirm="removeTarget"/>
</template>

<script setup lang="ts">
import {useI18n} from 'vue-i18n'
import ContentCard from '@/components/common/ContentCard.vue'
import CardActions from '@/components/common/CardActions.vue'
import SkeletonBlock from '@/components/common/SkeletonBlock.vue'
import ContentLoadError from '@/components/common/ContentLoadError.vue'
import {computed, onScopeDispose, reactive, ref} from 'vue'
import {formatNumber} from '@/utilities/format'
import {MediaAPI} from '@/apis/MediaAPI'
import {AuthAPI} from '@/apis/AuthAPI'
import {useAction} from '@/composables/useAction'
import {useContentResource} from '@/composables/useContentResource'
import {usePolling} from '@/composables/usePolling'
import type {Streamer} from '@/models/media'
import {QUALITY_OPTIONS} from '@/models/settings'
import PageHeader from '@/components/common/PageHeader.vue'
import EmptyState from '@/components/common/EmptyState.vue'
import ConfirmDialog from '@/components/common/ConfirmDialog.vue'
import StatusChip from '@/components/common/StatusChip.vue'
import TargetAddDialog from '@/components/targets/TargetAddDialog.vue'

const {t} = useI18n()

const qualityOptions = computed(() => QUALITY_OPTIONS.map(item => ({value: item.value, title: t(item.titleKey)})))
const streamers = ref<Streamer[]>()
const targetsError = ref('')
const targets = computed(() => streamers.value?.filter(streamer => streamer.isMonitored !== false) ?? [])
const summary = computed(() => [
  {title: 'views.targets.recording', value: targets.value.filter(item => item.state === 'Recording').length},
  {title: 'views.targets.enabled', value: targets.value.filter(item => item.enabled).length},
  {title: 'views.targets.monitored', value: targets.value.length},
])
type TargetRow = Streamer | {id: string; placeholder: true}
const placeholderRows: TargetRow[] = [1, 2, 3].map(index => ({id: `loading-${index}`, placeholder: true}))
const initialLoading = computed(() => !streamers.value && !targetsError.value)
const tableRows = computed<TargetRow[]>(() => initialLoading.value ? placeholderRows : targets.value)
const {data: accounts, error: accountsError, load: loadAccounts} = useContentResource(AuthAPI.bilibiliAccounts)
const accountNames = computed(() => new Map(accounts.value?.map(account => [account.id, account.userName])))
const headers = computed(() => [
  {
    key: 'name',
    title: t('views.common.streamer'),
    width: '25%',
    value: (target: TargetRow) => 'roomId' in target ? target.name || String(target.roomId) : '',
    cellProps: {class: 'py-5'}
  },
  {key: 'state', title: t('views.common.status'), width: '14%'},
  {
    key: 'accountId', title: t('views.targets.account'), width: '19%',
    value: (target: TargetRow) => {
      if (!('roomId' in target) || (target.accountId && !accounts.value)) {
        return '—'
      }
      return accountNames.value.get(target.accountId ?? '') || t('views.targets.default')
    },
    cellProps: {class: 'text-body-2 muted'},
  },
  {key: 'quality', title: t('views.common.quality'), width: '16%', cellProps: {class: 'text-body-2 muted'}},
  {key: 'enabled', title: t('views.common.enabled'), width: '11%', value: (target: TargetRow) => 'enabled' in target ? Number(target.enabled) : undefined},
  {key: 'actions', title: '', width: '15%', sortable: false},
])
const createOpen = ref(false)
const editOpen = ref(false)
const editing = ref<Streamer>()
const deleteTarget = ref<Streamer>()
const form = reactive({
  accountId: null as string | null,
  enabled: true,
  quality: null as number | null,
  recordDanmu: null as boolean | null,
  segmentGiB: null as number | null
})
const {busy, error, run} = useAction()
const {busy: saveBusy, error: saveError, run: runSave} = useAction()

let targetRequest = 0
let disposed = false

async function loadTargets(): Promise<void> {
  if (disposed) {
    return
  }
  const request = ++targetRequest
  targetsError.value = ''
  try {
    const result = await MediaAPI.streamers()
    if (request === targetRequest) {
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

function onTargetAdded(target: Streamer): void {
  if (!streamers.value) {
    return
  }
  targetRequest++
  const index = streamers.value.findIndex(item => item.id === target.id)
  if (index < 0) {
    streamers.value.push(target)
  } else {
    streamers.value[index] = target
  }
}

function openEdit(target: Streamer): void {
  editing.value = target
  Object.assign(form, {
    accountId: target.accountId ?? null,
    enabled: target.enabled,
    quality: target.quality ?? null,
    recordDanmu: target.recordDanmu ?? null,
    segmentGiB: target.segmentBytes ? target.segmentBytes / 1024 ** 3 : null
  })
  saveError.value = ''
  editOpen.value = true
}

async function saveEdit(): Promise<void> {
  const target = editing.value
  if (!target) {
    return
  }
  await runSave(async () => {
    await MediaAPI.updateStreamer(target.id, {
      enabled: form.enabled,
      accountId: form.accountId,
      quality: form.quality,
      recordDanmu: form.recordDanmu,
      segmentBytes: form.segmentGiB && form.segmentGiB > 0 ? Math.round(form.segmentGiB * 1024 ** 3) : null
    })
    editOpen.value = false
    await loadTargets()
  })
}

async function toggle(target: Streamer, enabled: boolean): Promise<void> {
  await run(async () => {
    await MediaAPI.updateStreamer(target.id, {
      enabled,
      accountId: target.accountId,
      quality: target.quality,
      recordDanmu: target.recordDanmu,
      segmentBytes: target.segmentBytes
    })
    await loadTargets()
  })
}

async function removeTarget(): Promise<void> {
  if (!deleteTarget.value) {
    return
  }
  await run(async () => {
    await MediaAPI.deleteStreamer(deleteTarget.value!.id);
    deleteTarget.value = undefined;
    await loadTargets()
  })
}

usePolling(loadTargets, 10000)
usePolling(loadAccounts, 10000)
onScopeDispose(() => {
  disposed = true
  targetRequest++
})
</script>

<style scoped>
.targets-table :deep(.v-table__wrapper > table) {
  min-width: 50rem;
  table-layout: fixed;
}

.target-description {
  min-width: 0;
  overflow-wrap: anywhere;
}
</style>
