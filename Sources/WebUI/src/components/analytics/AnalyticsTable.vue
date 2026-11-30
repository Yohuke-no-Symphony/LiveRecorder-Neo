<template>
  <div class="analytics-table" :style="{ maxHeight }"
       role="region" :aria-label="label" tabindex="0">
    <v-table :density="density" :fixed-header="fixedHeader" :aria-label="label">
      <slot/>
    </v-table>
  </div>
</template>

<script setup lang="ts">
withDefaults(defineProps<{
  label: string
  density?: 'comfortable' | 'compact'
  maxHeight?: string
  fixedHeader?: boolean
}>(), { density: 'comfortable' })
</script>

<style scoped>
.analytics-table {
  min-width: 0;
  overflow: auto;
}

.analytics-table:focus-visible {
  outline: 2px solid rgb(var(--v-theme-primary));
  outline-offset: -2px;
}

.analytics-table :deep(.v-table__wrapper) {
  overflow: visible;
}

.analytics-table :deep(tbody > tr > :is(th, td)) {
  border-bottom-color: rgba(var(--v-theme-on-surface), .06) !important;
}

.analytics-table :deep(tbody > tr > td) {
  font-variant-numeric: tabular-nums;
}

.analytics-table :deep(tbody .analytics-table-user) {
  color: inherit !important;
  font-size: .875rem !important;
  font-weight: 400;
  padding-block: 12px;
  text-align: start;
}

.analytics-table :deep(.v-table--fixed-header thead) {
  background: rgb(var(--v-theme-surface));
  /* Cover fractional pixels where the fixed header meets the scroll edge. */
  box-shadow: 0 -1px 0 rgb(var(--v-theme-surface));
}
</style>
