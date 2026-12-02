<template>
  <ContentCard :title="value.name || t('providers.add')">
    <div class="form-stack">
      <v-text-field v-model.trim="value.name" :label="t('providers.name')" maxlength="100" required autofocus/>
      <div class="form-row">
        <v-select :model-value="value.preset" :items="['OpenAI','DeepSeek','Custom']" :label="t('providers.preset')" @update:model-value="setPreset"/>
        <v-text-field v-model.trim="value.baseUrl" :label="t('aiSettings.baseUrl')" type="url" autocomplete="off"/>
      </div>
      <v-text-field v-model="value.apiKey" :label="t('aiSettings.apiKey')" type="password" autocomplete="new-password"
                    :hint="t(value.hasApiKey ? 'aiSettings.keyStored' : 'aiSettings.keyEmpty')" persistent-hint @update:model-value="value.clearApiKey = false"/>
      <v-checkbox v-if="value.hasApiKey" v-model="value.clearApiKey" :label="t('aiSettings.clearKey')" @update:model-value="value.apiKey = ''"/>
      <div class="d-flex align-start ga-2">
        <v-combobox :model-value="names" :items="discovered" :label="t('providers.models')" multiple chips closable-chips
                    spellcheck="false" :delimiters="[',','，']" @update:model-value="setNames"/>
        <v-btn variant="tonal" :loading="fetching" :disabled="!value.baseUrl" @click="discover">{{ t('providers.fetch') }}</v-btn>
      </div>
      <v-alert v-if="error" type="error">{{ error }}</v-alert>
      <v-select v-model="value.defaultModel" :items="names" :label="t('providers.defaultModel')"/>
      <v-select v-for="model in value.models" :key="model.id" v-model="model.reasoningEfforts"
                :items="(reasoningEfforts(value.preset)).map(e => ({value:e, title:t('providers.effortLevels.' + e)}))" :label="t('providers.effortsFor', { model: model.id })" multiple chips/>
    </div>
    <template #actions>
      <v-btn variant="text" @click="$emit('cancel')">{{ t('providers.cancel') }}</v-btn>
      <v-btn color="primary" :disabled="invalid" @click="$emit('save', value)">{{ t('providers.apply') }}</v-btn>
    </template>
  </ContentCard>
</template>

<script setup lang="ts">
import {computed, ref} from 'vue'
import {useI18n} from 'vue-i18n'
import {AiSettingsAPI} from '@/apis/AiSettingsAPI'
import {defaultReasoningEfforts, reasoningEfforts, type AiProviderInstance} from '@/models/aiProviders'
import ContentCard from './ContentCard.vue'
const props = defineProps<{ provider: AiProviderInstance }>()
defineEmits<{save: [provider: AiProviderInstance]; cancel: []}>()
const {t} = useI18n()
const value = ref<AiProviderInstance>(JSON.parse(JSON.stringify(props.provider)))
const fetching = ref(false), error = ref(''), discovered = ref<string[]>([])
const names = computed(() => value.value.models.map(model => model.id))
const invalid = computed(() => !value.value.name.trim() || !value.value.baseUrl.trim() ||
  (names.value.length > 0 && !names.value.includes(value.value.defaultModel)) || value.value.models.some(m => !m.reasoningEfforts.length))
function setPreset(preset: string) {
  value.value.preset = preset
  if (preset === 'OpenAI') value.value.baseUrl = 'https://api.openai.com/v1'
  if (preset === 'DeepSeek') value.value.baseUrl = 'https://api.deepseek.com'
  const levels = reasoningEfforts(preset)
  for (const model of value.value.models) {
    model.reasoningEfforts = model.reasoningEfforts.filter(level => levels.includes(level))
    if (!model.reasoningEfforts.length) model.reasoningEfforts = ['Default']
  }
  discovered.value = []
}
function setNames(items: string[]) {
  value.value.models = [...new Set(items.map(s => s.trim()).filter(Boolean))].map(id =>
    value.value.models.find(m => m.id === id) ?? { id, reasoningEfforts: defaultReasoningEfforts(value.value.preset, id) })
  if (!names.value.includes(value.value.defaultModel)) value.value.defaultModel = names.value[0] ?? ''
}
async function discover() {
  fetching.value = true
  error.value = ''
  try {
    discovered.value = (await AiSettingsAPI.discoverModels(value.value)).models
    if (!discovered.value.length) error.value = t('providers.noModels')
  } catch (e) { error.value = e instanceof Error ? e.message : t('providers.fetchFailed') }
  finally { fetching.value = false }
}
</script>
