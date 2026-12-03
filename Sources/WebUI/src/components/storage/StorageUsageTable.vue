<template>
  <v-card>
    <v-data-table
      v-model:page="page"
      v-model:sort-by="sortBy"
      :headers="headers"
      :items="tableRows"
      :row-props="loading ? { 'aria-hidden': true } : undefined"
      :items-per-page="25"
      :items-per-page-options="[25, 50, 100]"
      :aria-label="t('views.storage.title')"
      item-value="id"
      must-sort
    >
      <template #item.name="{ item: row }">
        <template v-if="'name' in row">
          <div class="d-flex align-center ga-2 flex-wrap">
            <span>{{ row.name || row.id }}</span>
            <v-chip v-if="'retainedInPlace' in row && row.retainedInPlace" size="x-small" color="warning">{{
              t('views.storage.retainedInPlace') }}
            </v-chip>
          </div>
          <div v-if="row.id !== row.name" class="text-caption muted">{{ row.id }}</div>
          <div v-if="row.path" class="storage-path text-caption muted mt-1">{{ row.path }}</div>
        </template>
        <template v-else>
          <div><SkeletonBlock width="12ch"/></div>
          <div class="text-caption muted"><SkeletonBlock width="9ch"/></div>
          <div class="storage-path text-caption muted mt-1"><SkeletonBlock width="18ch"/></div>
        </template>
      </template>
      <template v-for="column in byteColumns" :key="column" #[`item.${column}`]="{ value }">
        <SkeletonBlock v-if="loading" width="6ch"/><template v-else>{{ formatBytes(value) }}</template>
      </template>
      <template v-if="loading" #bottom>
        <div class="d-flex align-center justify-end ga-6 px-5 storage-footer-loading" aria-hidden="true">
          <SkeletonBlock width="12ch"/><SkeletonBlock width="5ch"/><SkeletonBlock width="8ch"/>
        </div>
      </template>
    </v-data-table>
  </v-card>
</template>

<script setup lang="ts">
import {computed, ref} from 'vue'
import {useI18n} from 'vue-i18n'
import type {StorageUsageRow} from '@/models/storage'
import {formatBytes} from '@/utilities/format'
import SkeletonBlock from '@/components/common/SkeletonBlock.vue'

const props = defineProps<{ rows: StorageUsageRow[]; loading?: boolean }>()
const page = defineModel<number>('page', {required: true})
const {t} = useI18n()
const sortBy = ref<readonly { key: string; order?: 'asc' | 'desc' | boolean }[]>([{key: 'totalBytes', order: 'desc'}])
type TableRow = StorageUsageRow | {id: string; placeholder: true}
const placeholderRows: TableRow[] = [1, 2, 3].map(index => ({id: `loading-${index}`, placeholder: true}))
const tableRows = computed<TableRow[]>(() => props.loading ? placeholderRows : props.rows)
const byteColumns = ['recordingBytes', 'archiveBytes', 'derivedBytes', 'clipBytes', 'trashBytes', 'otherBytes', 'totalBytes'] as const
const headers = computed(() => [
  {
    key: 'name',
    title: t('views.storage.name'),
    value: (row: TableRow) => 'name' in row ? row.name || row.id : '',
    cellProps: {class: 'py-5'}
  },
  ...byteColumns.map(key => ({
    key,
    title: t(key === 'totalBytes' ? 'views.storage.total' : `views.storage.columns.${key}`),
    value: (row: TableRow) => 'name' in row ? row[key] ?? 0 : undefined,
    align: 'end' as const,
    nowrap: true,
    cellProps: {class: key === 'totalBytes' ? 'text-body-2 mono' : 'text-caption mono'},
  })),
])
</script>

<style scoped>
.storage-path {
  overflow-wrap: anywhere;
  min-width: 180px;
  max-width: 460px;
}

.storage-footer-loading {
  min-height: 60px;
}
</style>
