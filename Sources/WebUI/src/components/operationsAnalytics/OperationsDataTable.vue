<template>
  <AnalyticsTable :label="label" density="compact" max-height="25rem" class="operations-data-table">
      <thead>
        <tr>
          <th v-for="(header, column) in headers" :key="column" scope="col"
              :class="{ 'text-end': column > 0 && !textColumns.includes(column) }">{{ header }}</th>
        </tr>
      </thead>
      <tbody>
        <tr v-for="(row, index) in rows" :key="index">
          <component :is="column === 0 ? 'th' : 'td'" v-for="(cell, column) in row" :key="column"
                     :scope="column === 0 ? 'row' : undefined" :class="{ 'text-end': column > 0 && !textColumns.includes(column) }">
            <template v-if="typeof cell === 'string'">{{ cell }}</template>
            <div v-else class="operations-table-room-badges">
              <OperationsRoomBadge v-for="(room, roomIndex) in cell" :key="roomIndex" :room="room"/>
            </div>
          </component>
        </tr>
      </tbody>
  </AnalyticsTable>
</template>

<script setup lang="ts">
import AnalyticsTable from '@/components/analytics/AnalyticsTable.vue'
import type { DataRow } from './reportDisplay'
import OperationsRoomBadge from './OperationsRoomBadge.vue'

withDefaults(defineProps<{ label: string; headers: readonly string[]; rows: readonly DataRow[]; textColumns?: readonly number[] }>(), {
  textColumns: () => [],
})
</script>

<style scoped>
.operations-data-table :deep(th[scope="row"]) {
  text-align: start;
  font-weight: 500;
  min-width: 7rem;
  overflow-wrap: anywhere;
}

.operations-data-table :deep(th[scope="col"]) {
  min-width: 5rem;
}

.operations-table-room-badges {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 4px;
  min-width: 7rem;
  max-width: 28rem;
}
</style>
