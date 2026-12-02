<template>
  <v-card class="video-card" :class="{ 'video-card-linkable': to }">
    <component :is="to ? RouterLink : 'div'" :to="to" :aria-label="to ? title : undefined" class="video-card-content">
      <div class="video-card-cover"><slot name="cover"/></div>
      <div class="video-card-info"><slot/></div>
    </component>
    <div v-if="$slots.actions" class="video-card-actions"><slot name="actions"/></div>
  </v-card>
</template>

<script setup lang="ts">
import {RouterLink, type RouteLocationRaw} from 'vue-router'
defineProps<{ title?: string; to?: RouteLocationRaw }>()
</script>

<style scoped>
.video-card {
  display: flex;
  flex-direction: column;
  min-width: 0;
  overflow: hidden;
  transition: transform .18s ease, border-color .18s ease;
}

.video-card-linkable:hover {
  transform: translateY(-3px);
  border-color: rgba(var(--v-theme-primary), .4);
}

.video-card-content {
  display: flex;
  flex: 1;
  flex-direction: column;
  min-width: 0;
}

a.video-card-content:focus-visible {
  outline: 2px solid rgb(var(--v-theme-primary));
  outline-offset: -3px;
}

.video-card-cover {
  position: relative;
  aspect-ratio: 4 / 3;
  background: rgba(var(--v-theme-on-surface), .035);
}

.video-card-info {
  display: flex;
  flex-direction: column;
  gap: 4px;
  min-width: 0;
  padding: 12px var(--ui-card-padding) 14px;
}

.video-card-actions {
  display: flex;
  align-items: center;
  flex-wrap: wrap;
  gap: 4px;
  padding: 0 var(--ui-card-padding) 14px;
}

a.video-card-content:hover :deep(.video-card-overlay),
a.video-card-content:focus-visible :deep(.video-card-overlay) {
  opacity: 1;
}
</style>
