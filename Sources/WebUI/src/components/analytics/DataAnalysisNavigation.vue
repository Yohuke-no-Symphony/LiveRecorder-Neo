<template>
  <nav class="analysis-modes" :aria-label="t('archiveData.analysis.modes')">
    <RouterLink v-if="auth.canViewAnalytics" v-slot="{ isExactActive }" to="/analytics">
      <component :is="isExactActive ? 'h1' : 'span'">{{ t('archiveData.analysis.session') }}</component>
    </RouterLink>
    <RouterLink v-if="auth.canViewOperationsAnalytics" v-slot="{ isExactActive }" to="/operations-analytics">
      <component :is="isExactActive ? 'h1' : 'span'">{{ t('archiveData.analysis.operations') }}</component>
    </RouterLink>
  </nav>
</template>
<script setup lang="ts">
import { useI18n } from 'vue-i18n'
import { useAuthStore } from '@/stores/auth'
const auth = useAuthStore()
const { t } = useI18n()
</script>

<style scoped>
.analysis-modes {
  display: inline-flex;
  align-items: stretch;
  gap: 4px;
  padding: 4px;
  border: 1px solid rgba(var(--v-theme-on-surface), .12);
  border-radius: 12px;
  background: rgb(var(--v-theme-surface));
}

.analysis-modes a {
  display: grid;
  place-items: center;
  min-height: 44px;
  padding: 4px clamp(10px, 1.25vw, 18px);
  border-radius: 8px;
  color: rgba(var(--v-theme-on-surface), .75);
  font-size: clamp(1.125rem, 1rem + .6vw, 1.5rem);
  font-weight: 500;
  line-height: 1.25;
  text-align: center;
}

.analysis-modes h1 {
  margin: 0;
  font: inherit;
}

.analysis-modes a:hover {
  background: rgba(var(--v-theme-on-surface), .07);
}

.analysis-modes a[aria-current="page"] {
  background: rgba(var(--v-theme-primary), .18);
  color: rgb(var(--v-theme-on-surface));
  font-weight: 650;
}

.analysis-modes a:focus-visible {
  outline: 2px solid rgb(var(--v-theme-primary));
}
</style>
