<template>
  <a class="medal-session-link text-caption" :href="`/sessions/${encodeURIComponent(sessionId)}`"
     target="_blank" rel="noopener noreferrer" :title="label">{{ label }}</a>
</template>

<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'

const props = defineProps<{ sessionId: string; sessionTitle?: string | null }>()
const { t } = useI18n()
const label = computed(() => t('audienceMedals.sessionLink', { title: props.sessionTitle?.trim() || props.sessionId }))
</script>

<style scoped>
.medal-session-link {
  display: block;
  width: fit-content;
  max-width: 100%;
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
}
</style>
