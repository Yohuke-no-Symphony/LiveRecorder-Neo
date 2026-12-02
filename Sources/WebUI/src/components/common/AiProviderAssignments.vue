<template>
  <ContentCard :title="t(agent ? 'providers.agent' : 'providers.analytics')">
    <div class="form-stack">
      <v-select v-if="agent" v-model="catalog.agentProviderIds" :items="catalog.providers" item-title="name" item-value="id" :disabled="disabled"
                :label="t('providers.allowed')" multiple chips @update:model-value="updateAllowed"/>
      <v-select :model-value="selectedId" :items="available" item-title="name" item-value="id" :label="t('providers.provider')"
                clearable :disabled="disabled" @update:model-value="selectProvider"/>
      <v-select :model-value="selectedModel" :items="provider?.models || []" item-title="id" item-value="id"
                :label="t('providers.defaultModel')" :disabled="disabled || !provider" @update:model-value="selectModel"/>
      <v-select :model-value="selectedEffort" :items="(model?.reasoningEfforts || ['Default']).map(e => ({value:e, title:t('providers.effortLevels.' + e)}))" :disabled="disabled || !model"
                :label="t('aiSettings.reasoningEffort')" @update:model-value="selectEffort"/>
    </div>
  </ContentCard>
</template>

<script setup lang="ts">
import {computed} from 'vue'
import {useI18n} from 'vue-i18n'
import type {AiProviderCatalog} from '@/models/aiProviders'
import ContentCard from './ContentCard.vue'
const props = defineProps<{agent?: boolean; disabled?: boolean}>()
const catalog = defineModel<AiProviderCatalog>({required: true})
const {t} = useI18n()
const available = computed(() => catalog.value.providers.filter(p => !props.agent || catalog.value.agentProviderIds.includes(p.id)))
const selectedId = computed(() => props.agent ? catalog.value.agentDefaultProviderId : catalog.value.analyticsProviderId)
const selectedModel = computed(() => (props.agent ? catalog.value.agentDefaultModel : catalog.value.analyticsModel) || provider.value?.defaultModel || '')
const selectedEffort = computed(() => props.agent ? catalog.value.agentDefaultReasoningEffort : catalog.value.analyticsReasoningEffort)
const provider = computed(() => available.value.find(p => p.id === selectedId.value))
const model = computed(() => provider.value?.models.find(m => m.id === selectedModel.value))
function updateAllowed() { if (!provider.value) selectProvider(available.value[0]?.id ?? '') }
function selectProvider(id: string | null) {
  if (props.agent) catalog.value.agentDefaultProviderId = id || ''
  else catalog.value.analyticsProviderId = id || ''
  selectModel(provider.value?.defaultModel || provider.value?.models[0]?.id || '')
}
function selectModel(id: string) {
  if (props.agent) catalog.value.agentDefaultModel = id
  else catalog.value.analyticsModel = id
  selectEffort(model.value?.reasoningEfforts[0] ?? 'Default')
}
function selectEffort(effort: string) {
  if (props.agent) catalog.value.agentDefaultReasoningEffort = effort
  else catalog.value.analyticsReasoningEffort = effort
}
</script>
