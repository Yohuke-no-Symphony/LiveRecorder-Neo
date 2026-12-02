<template>
  <v-skeleton-loader type="ossein" color="transparent" aria-hidden="true"
                     :style="{ width, height, borderRadius: rounded }" class="skeleton-block"/>
</template>

<script setup lang="ts">
withDefaults(defineProps<{ width?: string; height?: string; rounded?: string }>(), {
  width: '100%', height: '.75em', rounded: '4px',
})
</script>

<style scoped>
.skeleton-block {
  display: inline-flex;
  max-width: 100%;
  vertical-align: middle;
}
@media (prefers-reduced-motion: reduce) {
  .skeleton-block :deep(.v-skeleton-loader__bone::after) { animation: none; }
}
</style>
