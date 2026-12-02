<template>
  <div class="form-stack">
    <ContentCard :title="t('providers.title')">
      <template #header-actions><v-btn prepend-icon="mdi-plus" variant="tonal" :disabled="disabled" @click="add">{{ t('providers.add') }}</v-btn></template>
      <v-list v-if="catalog.providers.length" lines="two" density="compact">
        <v-list-item v-for="provider in catalog.providers" :key="provider.id" :title="provider.name" :subtitle="[provider.preset, provider.defaultModel].filter(Boolean).join(' · ')">
          <template #append>
            <v-btn icon="mdi-pencil-outline" variant="text" :aria-label="t('providers.edit')" :disabled="disabled" @click="editor = provider"/>
            <v-btn icon="mdi-delete-outline" variant="text" color="error" :aria-label="t('providers.delete')" :disabled="disabled" @click="remove(provider.id)"/>
          </template>
        </v-list-item>
      </v-list>
    </ContentCard>
    <v-dialog :model-value="!!editor" max-width="700" scrollable :aria-label="t('providers.edit')" @update:model-value="!$event && (editor = null)">
      <AiProviderEditor v-if="editor" :key="editor.id" :provider="editor" @cancel="editor = null" @save="apply"/>
    </v-dialog>
  </div>
</template>

<script setup lang="ts">
import {ref} from 'vue'
import {useI18n} from 'vue-i18n'
import type {AiProviderCatalog, AiProviderInstance} from '@/models/aiProviders'
import ContentCard from './ContentCard.vue'
import AiProviderEditor from './AiProviderEditor.vue'
defineProps<{disabled: boolean}>()
const catalog = defineModel<AiProviderCatalog>({required:true})
const {t} = useI18n()
const editor = ref<AiProviderInstance | null>(null)
function add() {
  editor.value = { id: Array.from(crypto.getRandomValues(new Uint8Array(16)), b => b.toString(16).padStart(2, '0')).join(''), name:'', preset:'OpenAI', baseUrl:'https://api.openai.com/v1', apiKey:'',hasApiKey:false,clearApiKey:false,defaultModel:'',models:[] }
}
function apply(p: AiProviderInstance) {
  const index = catalog.value.providers.findIndex(x => x.id === p.id)
  if (index < 0) catalog.value.providers.push(p)
  else catalog.value.providers.splice(index, 1, p)
  repairAssignments()
  editor.value = null
}
function remove(id: string) {
  catalog.value.providers = catalog.value.providers.filter(p => p.id !== id)
  catalog.value.agentProviderIds = catalog.value.agentProviderIds.filter(value => value !== id)
  repairAssignments()
}
function repairAssignments() {
  const c = catalog.value
  for (const agent of [false,true]) {
    const candidates = c.providers.filter(p => !agent || c.agentProviderIds.includes(p.id))
    const idKey = agent ? 'agentDefaultProviderId' : 'analyticsProviderId'
    const modelKey = agent ? 'agentDefaultModel' : 'analyticsModel'
    const effortKey = agent ? 'agentDefaultReasoningEffort' : 'analyticsReasoningEffort'
    const p = candidates.find(p => p.id === c[idKey]) ?? candidates[0]
    c[idKey] = p?.id ?? ''
    const model = p?.models.find(m => m.id === c[modelKey]) ?? p?.models.find(m => m.id === p.defaultModel) ?? p?.models[0]
    c[modelKey] = model?.id ?? ''
    if (!model?.reasoningEfforts.includes(c[effortKey])) c[effortKey] = model?.reasoningEfforts[0] ?? 'Default'
  }
}
</script>
