<template>
  <PageHeader :title="t('views.storage.title')">
    <v-btn color="primary" prepend-icon="mdi-broom" :disabled="busy || cleaning" @click="cleanupOpen = true">{{
      t('views.storage.cleanup.title') }}
    </v-btn>
    <v-btn variant="outlined" prepend-icon="mdi-refresh" :loading="busy" :disabled="cleaning" @click="load(true)">{{
      t('views.common.refresh') }}
    </v-btn>
  </PageHeader>
  <ContentLoadError v-if="error" :message="error" class="mb-6" @retry="load(lastLoadForced)"/>
  <section v-if="report || !error" class="storage-report" :aria-busy="!report">
    <span v-if="!report" class="d-sr-only" role="status">{{ t('core.loading') }}</span>
    <i18n-t keypath="views.storage.scannedAt" tag="p" class="text-caption muted mb-5" scope="global">
      <template #date>
        <time v-if="report" :datetime="report.scannedAtUtc">{{ formatDate(report.scannedAtUtc) }}</time>
        <SkeletonBlock v-else width="18ch"/>
      </template>
    </i18n-t>
    <v-alert v-if="report?.isPartial" type="warning" class="mb-6">{{ t('views.storage.partial') }}</v-alert>
    <div class="settings-grid mb-4">
      <v-card v-for="card in volumeCards" :key="card.id" class="card-content">
        <StorageBar :volume="card.volume"
                    :title="t(card.id === 'recordings' ? 'components.storage.recordingSpace' : 'components.storage.dataSpace')"
                    detailed/>
        <div class="storage-root text-caption muted mt-4">
          <template v-if="card.volume">{{ card.volume.path }}</template><SkeletonBlock v-else width="22ch"/>
        </div>
      </v-card>
    </div>
    <StorageArchiveDatabase v-if="report?.archiveDatabase?.length" :groups="report.archiveDatabase" class="mb-4"/>
    <v-alert v-if="report?.roomMetadataUnavailable" type="warning" class="mb-4">{{ t('views.storage.metadataUnavailable') }}</v-alert>
    <v-tabs v-model="tab" color="primary" class="mb-5">
      <v-tab value="rooms">{{ t('views.storage.rooms') }}</v-tab>
      <v-tab value="users">{{ t('views.storage.users') }}</v-tab>
      <v-tab value="directories">{{ t('views.storage.directories') }}</v-tab>
    </v-tabs>
    <div class="filter-bar">
      <v-text-field v-model="search" :label="t('views.storage.search')" prepend-inner-icon="mdi-magnify" clearable
                    density="compact" style="max-width: 400px"/>
    </div>
    <StorageUsageTable v-if="!report || visibleRows.length" v-model:page="page" :rows="visibleRows" :loading="!report"/>
    <EmptyState v-else :title="t('views.storage.empty')" icon="mdi-harddisk"/>
  </section>
  <StorageCacheCleanupDialog v-model="cleanupOpen" @busy="cleaning = $event" @cleaned="load(true)"/>
</template>

<script setup lang="ts">
import {computed, ref, watch} from 'vue'
import {useI18n} from 'vue-i18n'
import {MediaAPI} from '@/apis/MediaAPI'
import {useAction} from '@/composables/useAction'
import {usePolling} from '@/composables/usePolling'
import type {StorageUsageReport, StorageUsageRow} from '@/models/storage'
import {formatDate} from '@/utilities/format'
import PageHeader from '@/components/common/PageHeader.vue'
import ContentLoadError from '@/components/common/ContentLoadError.vue'
import EmptyState from '@/components/common/EmptyState.vue'
import StorageBar from '@/components/common/StorageBar.vue'
import StorageArchiveDatabase from '@/components/storage/StorageArchiveDatabase.vue'
import StorageUsageTable from '@/components/storage/StorageUsageTable.vue'
import SkeletonBlock from '@/components/common/SkeletonBlock.vue'
import StorageCacheCleanupDialog from '@/components/storage/StorageCacheCleanupDialog.vue'

const {t} = useI18n()
const report = ref<StorageUsageReport>()
const volumeCards = computed(() => report.value
  ? report.value.volumes.map(volume => ({id: volume.id, volume}))
  : [{id: 'recordings', volume: undefined}, {id: 'data', volume: undefined}])
const tab = ref<'rooms' | 'users' | 'directories'>('rooms')
const search = ref<string | null>('')
const page = ref(1)
const cleanupOpen = ref(false)
const cleaning = ref(false)
const {busy, error, run} = useAction()
let lastLoadForced = false
let pendingLoad: Promise<unknown> | undefined
const visibleRows = computed<StorageUsageRow[]>(() => {
  const current = report.value
  if (!current) {
    return []
  }
  const rows = tab.value === 'directories'
    ? current.directories.map(row => ({...row, name: t(`views.storage.kinds.${row.kind}`)}))
    : tab.value === 'rooms'
      ? current.rooms.map(row => ({
        ...row,
        name: row.roomId ? `${row.name || row.id} · ${t('views.streamer.room', {roomId: row.roomId})}` : row.name
      }))
      : current.users
  const term = (search.value ?? '').trim().toLocaleLowerCase()
  return rows.filter(row => `${row.name} ${row.id} ${row.path}`.toLocaleLowerCase().includes(term))
})
watch([tab, search], () => {
  page.value = 1
})

async function load(refresh = false): Promise<void> {
  while (pendingLoad) {
    if (!refresh) {
      return
    }
    await pendingLoad
  }
  if (cleaning.value) {
    return
  }
  lastLoadForced = refresh
  const operation = run(async () => {
    report.value = await MediaAPI.storageDetails(refresh)
  })
  pendingLoad = operation
  try {
    await operation
  } finally {
    pendingLoad = undefined
  }
}

usePolling(() => load(), 30000)
</script>

<style scoped>
.storage-root {
  overflow-wrap: anywhere;
}
</style>
