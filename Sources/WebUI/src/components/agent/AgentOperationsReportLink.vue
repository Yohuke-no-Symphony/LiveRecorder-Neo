<template>
  <a ref="anchor" :class="{'report-badge-link': $slots.default}" :href="path" target="_blank" rel="noopener noreferrer" aria-haspopup="dialog" @click="preview"><slot>{{ label }}</slot></a>
  <v-dialog v-if="activated" v-model="opened" max-width="1440" scrollable :aria-labelledby="titleId" @after-leave="afterLeave">
    <ContentCard class="operations-preview" :title="t('agentChat.operationsPreview')" :title-id="titleId">
      <template #header-actions>
        <v-btn v-if="auth.canViewOperationsAnalytics" :href="path" target="_blank" rel="noopener noreferrer" variant="text"
               size="small" icon="mdi-open-in-new" :title="t('agentChat.openOperationsPage')" :aria-label="t('agentChat.openOperationsPage')"/>
        <v-btn variant="text" size="small" icon="mdi-close" :aria-label="t('agentChat.close')" @click="opened = false"/>
      </template>
      <OperationsAnalyticsView v-if="opened && auth.canViewOperationsAnalytics" :key="auth.user?.id" :preview-report-id="reportId"/>
      <v-alert v-else-if="opened" type="warning" variant="tonal" role="alert">{{ t('agentChat.operationsDenied') }}</v-alert>
    </ContentCard>
  </v-dialog>
</template>

<script setup lang="ts">
import {computed, defineAsyncComponent, ref, useId, watch} from 'vue'
import {useI18n} from 'vue-i18n'
import ContentCard from '@/components/common/ContentCard.vue'
import {operationsReportPath} from '@/utilities/operationsReportLink'
import {useAuthStore} from '@/stores/auth'

const OperationsAnalyticsView = defineAsyncComponent(() => import('@/views/OperationsAnalyticsView.vue'))
const props = defineProps<{reportId: string; label: string}>()
const emit = defineEmits<{preview: []}>()
const auth = useAuthStore()
const {t} = useI18n()
const opened = ref(false)
const activated = ref(false)
const anchor = ref<HTMLAnchorElement>()
const titleId = useId()
const path = computed(() => operationsReportPath(props.reportId))
watch(() => props.reportId, () => { opened.value = false })
function afterLeave(): void
{
  if (!opened.value)
  {
    activated.value = false
    anchor.value?.focus({preventScroll: true})
  }
}
function preview(event: MouseEvent): void
{
  if (event.ctrlKey || event.metaKey || event.shiftKey || event.altKey || event.button !== 0) { return }
  event.preventDefault()
  emit('preview')
  activated.value = opened.value = true
}
</script>

<style scoped>
a { color: rgb(var(--v-theme-primary)); text-decoration: underline; }
a.report-badge-link { color: inherit; }
.operations-preview { max-height: min(92dvh, 100%); }
.operations-preview :deep(.v-card-text) { min-height: 0; }
</style>
