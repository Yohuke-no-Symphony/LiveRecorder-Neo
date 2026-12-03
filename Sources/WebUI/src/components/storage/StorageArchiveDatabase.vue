<template>
  <ContentCard :title="t('views.storage.database.title')">
    <p class="text-caption muted mb-3">{{ t('views.storage.database.note') }}</p>
    <div class="archive-database-scroll">
      <table class="archive-database">
        <thead>
          <tr>
            <th scope="col">{{ t('views.storage.database.category') }}</th>
            <th scope="col">{{ t('views.storage.database.storage') }}</th>
            <th scope="col">{{ t('views.storage.database.indexes') }}</th>
          </tr>
        </thead>
        <tbody v-for="section in sections" :key="section.key">
          <tr><th scope="rowgroup" colspan="3" class="text-caption muted">{{ t('views.storage.database.' + section.key) }}</th></tr>
          <tr v-for="row in section.rows" :key="row.category">
            <th scope="row">{{ t('views.storage.database.categories.' + row.category) }}</th>
            <td v-if="row.unavailableReason" colspan="2" class="muted">{{ t('views.storage.database.reasons.' + row.unavailableReason) }}</td>
            <template v-else>
              <td>{{ formatBytes(row.storageBytes ?? 0) }}</td>
              <td>{{ formatBytes(row.indexBytes ?? 0) }}</td>
            </template>
          </tr>
        </tbody>
      </table>
    </div>
  </ContentCard>
</template>

<script setup lang="ts">
import {computed} from 'vue'
import {useI18n} from 'vue-i18n'
import ContentCard from '@/components/common/ContentCard.vue'
import type {ArchiveDatabaseUsage} from '@/models/storage'
import {formatBytes} from '@/utilities/format'

const props = defineProps<{groups: ArchiveDatabaseUsage[]}>()
const {t} = useI18n()
const sections = computed(() => [
  {key: 'dedicated', rows: props.groups.filter(row => !row.shared)},
  {key: 'shared', rows: props.groups.filter(row => row.shared)},
].filter(section => section.rows.length))
</script>

<style scoped>
.archive-database-scroll {
  overflow-x: auto;
}
.archive-database {
  width: 100%;
  border-collapse: collapse;
  font-size: .875rem;
}
.archive-database th, .archive-database td {
  padding: 6px 8px;
  text-align: end;
  border-bottom: 1px solid rgba(var(--v-theme-on-surface), .12);
}
.archive-database th:first-child {
  text-align: start;
}
.archive-database [scope="row"] {
  font-weight: 400;
}
.archive-database td {
  font-variant-numeric: tabular-nums;
}
</style>
