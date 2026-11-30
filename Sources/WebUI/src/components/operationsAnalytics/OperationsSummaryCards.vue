<template>
  <div class="summary-grid" :class="{ 'operations-summary-compact': compact }">
    <v-card v-for="card in cards" :key="card.label" class="card-content">
      <div class="operations-stat-heading text-body-2 text-medium-emphasis">
        <span>{{ card.label }}</span>
        <v-tooltip v-if="card.description" :text="card.description" location="top">
          <template #activator="{ props: tooltipProps }">
            <v-btn v-bind="tooltipProps" icon="mdi-information-outline" size="x-small" variant="text"
                   :aria-label="card.description"/>
          </template>
        </v-tooltip>
      </div>
      <div class="stat-value operations-stat">{{ card.value }}</div>
      <div v-if="card.detail" class="text-caption text-medium-emphasis">{{ card.detail }}</div>
    </v-card>
  </div>
</template>

<script setup lang="ts">
defineProps<{ cards: { label: string; value: string; detail?: string; description?: string }[]; compact?: boolean }>()
</script>

<style scoped>
.operations-stat-heading {
  display: flex;
  align-items: center;
  gap: 4px;
  min-block-size: 28px;
}

.operations-stat {
  overflow-wrap: anywhere;
  line-height: 1.3;
  margin-block: 4px;
}

.operations-summary-compact {
  grid-template-columns: repeat(auto-fit, minmax(min(100%, 8.25rem), 1fr));
  gap: 8px;
}

.operations-summary-compact > .card-content {
  padding: 10px 12px;
}

.operations-summary-compact .operations-stat {
  margin-block-end: 0;
  font-size: 1rem;
  letter-spacing: normal;
}

.operations-summary-compact .operations-stat-heading {
  min-block-size: 0;
}
</style>
