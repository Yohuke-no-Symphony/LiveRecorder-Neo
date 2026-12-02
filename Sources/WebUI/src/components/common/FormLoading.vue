<template>
  <ContentLoading :label="label">
    <div class="form-stack" aria-hidden="true">
      <template v-for="(row, index) in rows" :key="index">
        <div v-if="row === 'field' || row === 'hinted-field' || row === 'pair'" :class="{ 'form-row': row === 'pair' }">
          <div v-for="field in row === 'pair' ? 2 : 1" :key="field" class="field-outline">
            <SkeletonBlock width="min(9rem, 50%)"/>
          </div>
          <SkeletonBlock v-if="row === 'hinted-field'" class="ms-3 mt-2" width="65%" height=".6rem"/>
        </div>
        <div v-else-if="row === 'switch'" class="d-flex align-center ga-3 switch-row">
          <SkeletonBlock width="40px" height="24px" rounded="12px"/>
          <SkeletonBlock width="min(12rem, 50%)"/>
        </div>
        <SkeletonBlock v-else-if="row === 'note'" width="80%"/>
        <SkeletonBlock v-else :width="row === 'action' ? '7rem' : '100%'" height="40px" rounded="8px"/>
      </template>
    </div>
  </ContentLoading>
</template>

<script lang="ts">
export type FormLoadingRow = 'field' | 'hinted-field' | 'pair' | 'switch' | 'note' | 'action' | 'submit'
</script>

<script setup lang="ts">
import ContentLoading from './ContentLoading.vue'
import SkeletonBlock from './SkeletonBlock.vue'

defineProps<{ rows: readonly FormLoadingRow[]; label?: string }>()
</script>

<style scoped>
.field-outline {
  display: flex;
  min-width: 0;
  min-height: 48px;
  align-items: center;
  padding-inline: 16px;
  border: 1px solid rgba(var(--v-theme-on-surface), .18);
  border-radius: 4px;
}

.switch-row { min-height: 48px; }
</style>
